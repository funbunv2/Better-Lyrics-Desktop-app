using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace Composer.Desktop;

internal sealed class SingleInstance : IDisposable
{
    private readonly string pipeName;
    private readonly Mutex mutex;
    private readonly CancellationTokenSource stopping = new();

    public SingleInstance()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        pipeName = $"BetterLyricsComposer-{identity.User?.Value}-{process.SessionId}";
        mutex = new Mutex(true, $"Local\\{pipeName}", out var primary);
        IsPrimary = primary;
    }

    public bool IsPrimary { get; }

    public async Task ForwardAsync(string[] paths)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token);
        await JsonSerializer.SerializeAsync(pipe, paths, cancellationToken: timeout.Token);
    }

    public void Listen(Func<string[], Task> receive) => _ = ListenAsync(receive, stopping.Token);

    private async Task ListenAsync(Func<string[], Task> receive, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var paths = await JsonSerializer.DeserializeAsync<string[]>(pipe, cancellationToken: timeout.Token)
                    .ConfigureAwait(false);
                if (paths is not null)
                    await receive(paths).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or JsonException or OperationCanceledException)
            {
                if (!cancellationToken.IsCancellationRequested)
                    Trace.TraceWarning("Could not receive a file launch: {0}", error.Message);
            }
        }
    }

    public void Dispose()
    {
        stopping.Cancel();
        stopping.Dispose();
        if (IsPrimary)
            mutex.ReleaseMutex();
        mutex.Dispose();
    }
}
