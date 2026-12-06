using System.Windows;

namespace Composer.Desktop;

public partial class App : Application
{
    private SingleInstance? instance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Explorer normally supplies an absolute path. Resolve relative paths in the launching process.
        var files = e.Args.Where(arg => !string.IsNullOrWhiteSpace(arg)).Select(System.IO.Path.GetFullPath).ToArray();
        instance = new SingleInstance();
        if (!instance.IsPrimary)
        {
            try
            {
                await instance.ForwardAsync(files);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException)
            {
                MessageBox.Show("The open Composer window could not be reached. Open the file from that window.",
                    "Better Lyrics Composer", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            Shutdown();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.OpenFiles(files);
        instance.Listen(paths => Dispatcher.InvokeAsync(() => window.OpenFiles(paths, activate: true)).Task);
        window.Show();
        _ = Task.Run(CleanCompletedUpdatesAsync);
    }

    private static async Task CleanCompletedUpdatesAsync()
    {
        // The updater is a temporary executable, so it cannot delete itself on Windows.
        // Only clean completed, non-reparse-point staging folders with our exact generated name.
        await Task.Delay(TimeSpan.FromSeconds(4));
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(Path.GetTempPath(), "BetterLyricsComposer-update-*"))
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(directory), "^BetterLyricsComposer-update-[a-f0-9]{32}$")
                    || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0
                    || !File.Exists(Path.Combine(directory, "completed"))) continue;
                try
                {
                    File.Delete(Path.Combine(directory, "ComposerUpdater.exe"));
                    foreach (var installer in Directory.EnumerateFiles(directory, "BetterLyricsComposer-*-win-x64.msi"))
                        File.Delete(installer);
                    File.Delete(Path.Combine(directory, "install.log"));
                    File.Delete(Path.Combine(directory, "completed"));
                    Directory.Delete(directory);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
