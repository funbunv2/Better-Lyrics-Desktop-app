using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Composer.Desktop;

// Runs model graphs using native ONNX Runtime and DirectML, independent of the WebView's GPU process.
// Every session is bounded and released explicitly or by idle cleanup after a cancelled worker.
internal sealed class NativeModelInference : IDisposable
{
    internal const int MaxModelBytes = 512 * 1024 * 1024;
    private const int MaxTensorBytes = 256 * 1024 * 1024;
    private const int MaxHeader = 65536;
    private const int MaxSessions = 20;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record TensorMeta(string Name, int[] Dims, string Type, int Bytes);
    private sealed record Entry(InferenceSession Session, long ModelBytes, string Provider, RoformerPartition? Partition = null)
    {
        public DateTime LastUse = DateTime.UtcNow;
        public IReadOnlyList<string> OutputNames => Partition?.OutputNames ?? Session.OutputNames;
    }
    private readonly int adapterIndex = PreferredGpu.Select();
    private static readonly string ProfilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Better Lyrics Composer", "native-model-profile.log");
    private readonly Func<bool> enabled;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, Entry> sessions = new();
    private readonly System.Threading.Timer cleanup;
    private bool disposed;
    // A removed/hung D3D device is not safe to submit more work to in this process.
    private bool gpuFailed;

    public NativeModelInference(Func<bool> enabled)
    {
        this.enabled = enabled;
        cleanup = new System.Threading.Timer(_ =>
        {
            if (!gate.Wait(0)) return;
            try
            {
                foreach (var id in sessions.Where(x => !enabled() || DateTime.UtcNow - x.Value.LastUse > TimeSpan.FromMinutes(5)).Select(x => x.Key).ToArray())
                    Release(id);
            }
            finally { gate.Release(); }
        }, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    public async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        context.Response.Headers.CacheControl = "no-store";
        if (request.Headers["Sec-Fetch-Site"] != "same-origin" || request.Headers["X-Composer-Native"] != "1"
            || (request.Headers.TryGetValue("Origin", out var origin) && origin != LocalWebContent.EditorUri.GetLeftPart(UriPartial.Authority)))
        {
            context.Response.StatusCode = 403;
            return;
        }
        var route = request.Path.Value!.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (route.Length == 3 && route[2] == "enabled" && HttpMethods.IsGet(request.Method))
        {
            context.Response.StatusCode = enabled() && !disposed ? 204 : 404;
            return;
        }
        if (!HttpMethods.IsPost(request.Method) || route.Length < 3 || route.Length > 4)
        {
            context.Response.StatusCode = 404;
            return;
        }
        await gate.WaitAsync(context.RequestAborted);
        string? opened = null;
        string stage = route[2];
        try
        {
            if (disposed) { context.Response.StatusCode = 503; return; }
            if (route.Length == 4 && route[2] == "close")
            {
                Release(route[3]);
                context.Response.StatusCode = 204;
                return;
            }
            if (!enabled()) { context.Response.StatusCode = 404; return; }
            if (route.Length == 3 && route[2] == "open")
            {
                if (sessions.Count >= MaxSessions || sessions.Values.Sum(x => x.ModelBytes) >= 1024L * 1024 * 1024)
                { context.Response.StatusCode = 409; return; }
                stage = "reading model";
                var model = await ReadBody(request, MaxModelBytes, context.RequestAborted);
                stage = "opening model (" + model.LongLength + " bytes)";
                if (sessions.Values.Sum(x => x.ModelBytes) + model.LongLength > 1024L * 1024 * 1024)
                { context.Response.StatusCode = 409; return; }
                bool roformer = request.Query["roformer"] == "1";
                InferenceSession session;
                RoformerPartition? partition = null;
                string provider;
                if (request.Query["cpu"] == "1" || gpuFailed)
                {
                    using var options = CreateOptions(false, roformer);
                    session = new InferenceSession(model, options);
                    provider = "CPU";
                }
                else
                {
                    try
                    {
                        var plan = roformer ? RoformerPartition.Find(model) : null;
                        if (plan is not null)
                        {
                            partition = new RoformerPartition(plan, () => CreateOptions(true, true));
                            session = partition.First;
                        }
                        else
                        {
                            // Without verified partitions, keep fusion on everywhere except the exact
                            // pinned transformer that previously hung the GPU. Never disable it for
                            // the entire model or change the model's audio quality.
                            bool knownHang = roformer && Convert.ToHexString(SHA256.HashData(model))
                                .Equals("f29c39cafce1ca5d618233dc37e1b1e9f9eed23c0cb78f0548bd51f708a75fb1", StringComparison.OrdinalIgnoreCase);
                            using var options = CreateOptions(true, roformer, !knownHang);
                            session = new InferenceSession(model, options);
                        }
                        provider = "DirectML";
                    }
                    catch (Exception error) when (error is OnnxRuntimeException or InvalidOperationException or DllNotFoundException)
                    {
                        partition?.Dispose();
                        partition = null;
                        if (IsDeviceLost(error)) throw;
                        Trace.TraceWarning("DirectML unavailable; using native CPU: {0}", error.Message);
                        using var options = CreateOptions(false, roformer);
                        session = new InferenceSession(model, options);
                        provider = "CPU";
                    }
                }
                opened = Guid.NewGuid().ToString("N");
                sessions.Add(opened, new Entry(session, model.LongLength, provider, partition));
                context.RequestAborted.ThrowIfCancellationRequested();
                await context.Response.WriteAsJsonAsync(new { id = opened, inputNames = session.InputNames, outputNames = sessions[opened].OutputNames, provider }, cancellationToken: context.RequestAborted);
                opened = null;
                return;
            }
            if (route.Length == 4 && route[2] == "run" && sessions.TryGetValue(route[3], out var entry))
            {
                var bytes = await ReadBody(request, MaxTensorBytes, context.RequestAborted);
                var input = ReadTensors(bytes, entry.Session);
                stage = "running model (" + entry.Provider + ")";
                using var outputs = entry.Session.Run(input);
                entry.LastUse = DateTime.UtcNow;
                await WriteOutputs(context, outputs);
                return;
            }
            if (route.Length == 3 && route[2] == "chain")
            {
                var ids = request.Query["ids"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries);
                if (ids.Length < 1 || ids.Length > MaxSessions || ids.Distinct().Count() != ids.Length ||
                    ids.Any(id => !sessions.ContainsKey(id)))
                    throw new InvalidDataException("Invalid native model chain");
                var graphs = ids.Select(id => sessions[id]).ToArray();
                var bytes = await ReadBody(request, MaxTensorBytes, context.RequestAborted);
                var input = ReadTensors(bytes, graphs[0].Session);
                IDisposableReadOnlyCollection<DisposableNamedOnnxValue>? outputs = null;
                try
                {
                    for (int index = 0; index < graphs.Length; index++)
                    {
                        var graph = graphs[index];
                        stage = $"RoFormer graph {index + 1}/{graphs.Length} ({graph.Provider})";
                        context.RequestAborted.ThrowIfCancellationRequested();
                        if (graph.Provider == "DirectML")
                            TrimUnderPressure(graph, index > 0 ? graphs[index - 1] : null);
                        var watch = Stopwatch.StartNew();
                        var next = graph.Partition is { } split
                            ? split.Run(input, context.RequestAborted, (part, count, ms) =>
                            {
                                stage = $"RoFormer graph {index + 1}/{graphs.Length}, partition {part}/{count} (DirectML)";
                                if (ms >= 0) Profile(stage, ms);
                            })
                            : graph.Session.Run(input);
                        outputs?.Dispose();
                        outputs = next;
                        Profile($"RoFormer graph {index + 1}/{graphs.Length} ({graph.Provider})", watch.Elapsed.TotalMilliseconds);
                        if (graph.Provider == "DirectML") TrimUnderPressure(graph, null);
                        graph.LastUse = DateTime.UtcNow;
                        if (index + 1 < graphs.Length)
                        {
                            var following = graphs[index + 1].Session;
                            var output = outputs.Single();
                            var name = following.InputNames.Single();
                            // The original export preserves float32 at the outer boundaries only.
                            // Internal split graphs can exchange float16 tensors. Preserve their exact
                            // native element type and shape, and keep the owning output alive until
                            // the following graph's synchronous Run has completed.
                            stage += " → graph " + (index + 2);
                            input = new List<NamedOnnxValue> { ForwardTensor(output, name, following.InputMetadata[name]) };
                        }
                    }
                    stage = "RoFormer final output";
                    await WriteOutputs(context, outputs!);
                    foreach (var graph in graphs) graph.LastUse = DateTime.UtcNow;
                }
                finally { outputs?.Dispose(); }
                return;
            }
            context.Response.StatusCode = 404;
        }
        catch (Exception error)
        {
            if (opened is not null) Release(opened);
            if (route.Length == 4 && route[2] == "run") Release(route[3]);
            bool deviceLost = IsDeviceLost(error);
            if (deviceLost)
            {
                gpuFailed = true;
                // Drop every session that can reference the failed device before a native CPU retry.
                foreach (var id in sessions.Where(x => x.Value.Provider == "DirectML").Select(x => x.Key).ToArray())
                    Release(id);
            }
            System.Diagnostics.Trace.TraceWarning("Native model inference failed at {0}: {1}", stage, error);
            if (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
            {
                context.Response.StatusCode = 503;
                // Only the trusted local editor can access this endpoint. Return useful context
                // without publishing tensor contents or writing any remote diagnostic events.
                var message = error.Message;
                if (message.Length > 1200) message = message[..1200];
                await context.Response.WriteAsJsonAsync(new { stage, message, code = deviceLost ? "device-lost" : "native-error" }, cancellationToken: context.RequestAborted);
            }
            else context.Abort();
        }
        finally { gate.Release(); }
    }

    private SessionOptions CreateOptions(bool gpu, bool roformer, bool fusion = true)
    {
        var options = new SessionOptions
        {
            EnableMemoryPattern = false,
            EnableCpuMemArena = false,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = roformer ? GraphOptimizationLevel.ORT_ENABLE_BASIC : GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Max(1, Math.Min(4, Environment.ProcessorCount)),
            InterOpNumThreads = 1,
        };
        try
        {
            if (gpu)
            {
                // Keep fusion on within the smaller partitions. Avoid accumulating
                // separate DML allocation arenas for every transformer session.
                if (roformer)
                {
                    options.AddSessionConfigEntry("ep.dml.disable_graph_fusion", fusion ? "0" : "1");
                    options.AddSessionConfigEntry("ep.dml.disable_memory_arena", "1");
                }
                options.AppendExecutionProvider_DML(adapterIndex);
            }
            return options;
        }
        catch { options.Dispose(); throw; }
    }

    private void TrimUnderPressure(Entry current, Entry? previous)
    {
        var memory = PreferredGpu.Memory(adapterIndex);
        if (memory is not { } m || m.Budget == 0) return;
        if (m.Usage < m.Budget * .82 && m.Budget > m.Usage && m.Budget - m.Usage >= 768UL * 1024 * 1024) return;
        // Never release a session that owns the active output or input tensor.
        foreach (var entry in sessions.Values.OrderBy(x => x.LastUse))
            if (!ReferenceEquals(entry, current) && !ReferenceEquals(entry, previous)) entry.Partition?.Trim();
    }

    private void Profile(string stage, double elapsed)
    {
        try
        {
            var mem = PreferredGpu.Memory(adapterIndex);
            var line = $"{DateTime.UtcNow:O} {stage}: {elapsed:F0} ms" +
                (mem is { } m ? $", VRAM {m.Usage / 1048576} / {m.Budget / 1048576} MiB" : "") + Environment.NewLine;
            Trace.TraceInformation(line);
            Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath)!);
            if (File.Exists(ProfilePath) && new FileInfo(ProfilePath).Length > 1024 * 1024) File.Delete(ProfilePath);
            File.AppendAllText(ProfilePath, line);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsDeviceLost(Exception error)
    {
        var message = error.ToString();
        return message.Contains("887A0006", StringComparison.OrdinalIgnoreCase)
            || message.Contains("887A0005", StringComparison.OrdinalIgnoreCase)
            || message.Contains("887A0007", StringComparison.OrdinalIgnoreCase)
            || message.Contains("DXGI_ERROR_DEVICE_HUNG", StringComparison.OrdinalIgnoreCase)
            || message.Contains("DXGI_ERROR_DEVICE_REMOVED", StringComparison.OrdinalIgnoreCase)
            || message.Contains("DXGI_ERROR_DEVICE_RESET", StringComparison.OrdinalIgnoreCase);
    }

    internal static NamedOnnxValue ForwardTensor(NamedOnnxValue output, string name, NodeMetadata expected)
    {
        // The legacy API creates a named input over the same tensor; its owning
        // DisposableNamedOnnxValue must remain alive during the next Run.
        if (output.Value is Tensor<float> fp32 && expected.ElementType == typeof(float))
            return NamedOnnxValue.CreateFromTensor(name, fp32);
        if (output.Value is Tensor<Float16> fp16 && expected.ElementType == typeof(Float16))
            return NamedOnnxValue.CreateFromTensor(name, fp16);
        if (output.Value is Tensor<long> i64 && expected.ElementType == typeof(long))
            return NamedOnnxValue.CreateFromTensor(name, i64);
        if (output.Value is Tensor<int> i32 && expected.ElementType == typeof(int))
            return NamedOnnxValue.CreateFromTensor(name, i32);
        throw new InvalidDataException($"Incompatible graph tensor '{output.Name}': {output.Value?.GetType().Name} → {expected.ElementType.Name}");
    }

    private static async Task WriteOutputs(HttpContext context, IDisposableReadOnlyCollection<DisposableNamedOnnxValue> outputs)
    {
        var tensors = new List<(TensorMeta Meta, float[] Data)>();
        long total = 0;
        foreach (var output in outputs)
        {
            var tensor = output.AsTensor<float>();
            var count = tensor.Length;
            total += count * sizeof(float);
            if (total > MaxTensorBytes) throw new InvalidDataException("Native output exceeds limit");
            tensors.Add((new TensorMeta(output.Name, tensor.Dimensions.ToArray(), "float32", checked((int)(count * sizeof(float)))), tensor.ToArray()));
        }
        var header = JsonSerializer.SerializeToUtf8Bytes(tensors.Select(x => x.Meta), Json);
        if (header.Length > MaxHeader) throw new InvalidDataException("Native header exceeds limit");
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, header.Length);
        context.Response.ContentType = "application/octet-stream";
        context.Response.ContentLength = 4 + header.Length + total;
        await context.Response.Body.WriteAsync(prefix, context.RequestAborted);
        await context.Response.Body.WriteAsync(header, context.RequestAborted);
        foreach (var (meta, data) in tensors)
        {
            var buffer = new byte[meta.Bytes];
            Buffer.BlockCopy(data, 0, buffer, 0, meta.Bytes);
            await context.Response.Body.WriteAsync(buffer, context.RequestAborted);
        }

    }

    private static List<NamedOnnxValue> ReadTensors(byte[] packet, InferenceSession session)
    {
        if (packet.Length < 4) throw new InvalidDataException("Missing tensor header");
        var headerLength = BinaryPrimitives.ReadInt32LittleEndian(packet);
        if (headerLength <= 0 || headerLength > MaxHeader || headerLength > packet.Length - 4)
            throw new InvalidDataException("Invalid tensor header");
        var meta = JsonSerializer.Deserialize<TensorMeta[]>(packet.AsSpan(4, headerLength), Json) ?? throw new InvalidDataException("Missing tensors");
        if (meta.Length > 32) throw new InvalidDataException("Too many tensors");
        var offset = 4 + headerLength;
        var result = new List<NamedOnnxValue>();
        var names = new HashSet<string>();
        foreach (var item in meta)
        {
            if (!names.Add(item.Name) || !session.InputMetadata.TryGetValue(item.Name, out var expected) ||
                item.Dims is null || item.Dims.Length > 12 || item.Dims.Any(x => x < 0) || item.Bytes < 0 || item.Bytes > packet.Length - offset)
                throw new InvalidDataException("Invalid input tensor");
            long count = 1;
            foreach (var dim in item.Dims) count = checked(count * dim);
            if (item.Type == "float32" && expected.ElementType == typeof(float) && count * 4 == item.Bytes)
            {
                var values = new float[checked((int)count)];
                Buffer.BlockCopy(packet, offset, values, 0, item.Bytes);
                result.Add(NamedOnnxValue.CreateFromTensor(item.Name, new DenseTensor<float>(values, item.Dims)));
            }
            else if (item.Type == "int64" && expected.ElementType == typeof(long) && count * 8 == item.Bytes)
            {
                var values = new long[checked((int)count)];
                Buffer.BlockCopy(packet, offset, values, 0, item.Bytes);
                result.Add(NamedOnnxValue.CreateFromTensor(item.Name, new DenseTensor<long>(values, item.Dims)));
            }
            else throw new InvalidDataException("Unsupported tensor type or size");
            offset += item.Bytes;
        }
        if (offset != packet.Length) throw new InvalidDataException("Unexpected tensor data");
        return result;
    }

    private static async Task<byte[]> ReadBody(HttpRequest request, int limit, CancellationToken token)
    {
        if (request.ContentLength is long length)
        {
            if (length <= 0 || length > limit) throw new InvalidDataException("Native request exceeds limit");
            var bytes = new byte[checked((int)length)];
            await request.Body.ReadExactlyAsync(bytes, token);
            return bytes;
        }
        using var output = new MemoryStream();
        var buffer = new byte[65536];
        int read;
        while ((read = await request.Body.ReadAsync(buffer.AsMemory(), token)) > 0)
        {
            if (output.Length + read > limit) throw new InvalidDataException("Native request exceeds limit");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private void Release(string id)
    {
        if (!sessions.Remove(id, out var entry)) return;
        try { if (entry.Partition is { } partition) partition.Dispose(); else entry.Session.Dispose(); }
        catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Native model release: {0}", error.Message); }
    }

    public void Dispose()
    {
        cleanup.Dispose();
        gate.Wait();
        try { disposed = true; foreach (var id in sessions.Keys.ToArray()) Release(id); }
        finally { gate.Release(); }
    }
}
