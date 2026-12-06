using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using System.IO;

namespace Composer.Desktop;

// Model files are generated from verified upstream pins during the Windows build.
// Their lookup key is the SHA256 of the exact original model supplied by the editor.
internal sealed class RoformerPartition : IDisposable
{
    internal sealed record Plan(string[] Files, string[] Outputs);
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "native-roformer");
    private static readonly Lazy<Dictionary<string, Plan>> Plans = new(() =>
    {
        var path = Path.Combine(Folder, "manifest.json");
        return File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, Plan>>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new()
            : new();
    });
    private readonly Plan plan;
    private readonly InferenceSession?[] sessions;
    private readonly Func<SessionOptions> options;
    public InferenceSession First { get; }
    public IReadOnlyList<string> OutputNames => plan.Outputs;

    public static Plan? Find(byte[] original)
    {
        var hash = Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant();
        return Plans.Value.TryGetValue(hash, out var plan) ? plan : null;
    }

    public RoformerPartition(Plan plan, Func<SessionOptions> options)
    {
        this.plan = plan;
        this.options = options;
        if (plan.Files.Length < 2 || plan.Files.Length > 128 ||
            plan.Files.Any(f => Path.GetFileName(f) != f || !f.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Invalid RoFormer partition manifest");
        sessions = new InferenceSession?[plan.Files.Length];
        First = Get(0);
    }

    private InferenceSession Get(int index)
    {
        if (sessions[index] is { } cached) return cached;
        using var opts = options();
        return sessions[index] = new InferenceSession(Path.Combine(Folder, plan.Files[index]), opts);
    }

    // Keep CPU-backed tensor owners alive only as long as a later stage needs them.
    // No intermediate tensors pass through WebView2.
    public IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run(
        IReadOnlyCollection<NamedOnnxValue> inputs, CancellationToken cancellation, Action<int, int, double> profile)
    {
        var values = inputs.ToDictionary(x => x.Name);
        var owners = new List<IDisposableReadOnlyCollection<DisposableNamedOnnxValue>>();
        try
        {
            for (int i = 0; i < sessions.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var session = Get(i);
                var feeds = session.InputNames.Select(name => values[name]).ToArray();
                var start = System.Diagnostics.Stopwatch.StartNew();
                var result = session.Run(feeds);
                owners.Add(result);
                profile(i + 1, sessions.Length, start.Elapsed.TotalMilliseconds);
                foreach (var value in result) values[value.Name] = value;
                if (i == sessions.Length - 1)
                {
                    // Last partition owns the original graph's output.
                    owners.RemoveAt(owners.Count - 1);
                    return result;
                }
                // Drop collections whose tensors are no longer needed by later
                // stages, using the manifest's actual session input names. Loading
                // future sessions merely for metadata would defeat lazy allocation,
                // so retain the small bounded live outputs until this graph returns.
            }
            throw new InvalidDataException("Empty native partition");
        }
        finally { foreach (var owner in owners) owner.Dispose(); }
    }

    // Keep the first session for the graph's input metadata. Evict lazily created
    // sessions only when no run is active and their previous outputs are released.
    public void Trim()
    {
        for (int i = 1; i < sessions.Length; i++)
        {
            sessions[i]?.Dispose();
            sessions[i] = null;
        }
    }
    public void Dispose() { Trim(); First.Dispose(); }
}
