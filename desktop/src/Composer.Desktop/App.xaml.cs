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
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
