using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace Composer.Updater;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length != 11 || !int.TryParse(args[4], out var pid) ||
            !long.TryParse(args[5], out var started) || !Version.TryParse(args[3], out _)) return;
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Run(new UpdateWindow(args, pid, started));
    }
}

internal sealed class UpdateWindow : Window
{
    private readonly string package, composer, hash, version, log;
    private readonly int parentId;
    private readonly long parentStarted;
    private readonly TextBlock heading, status, percentage;
    private readonly ProgressBar bar;
    private readonly Button retry, openComposer, close;
    private bool busy, installed;
    private readonly Brush background, surface, ink, accent, onAccent, muted;

    public UpdateWindow(string[] args, int parentId, long parentStarted)
    {
        package = Path.GetFullPath(args[0]);
        composer = Path.GetFullPath(args[1]);
        hash = args[2];
        version = args[3];
        log = Path.Combine(Path.GetDirectoryName(package)!, "install.log");
        this.parentId = parentId;
        this.parentStarted = parentStarted;
        background = BrushFrom(args[6], "#1a1a1c");
        surface = BrushFrom(args[7], "#28292c");
        ink = BrushFrom(args[8], "#ffffff");
        accent = BrushFrom(args[9], "#818cf8");
        onAccent = BrushFrom(args[10], "#ffffff");
        muted = new SolidColorBrush(((SolidColorBrush)ink).Color) { Opacity = 0.65 };
        Title = "Better Lyrics Composer · Updater";
        Width = 460; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        FontFamily = new FontFamily("Segoe UI");
        TaskbarItemInfo = new TaskbarItemInfo();
        var shell = new Border { Background = background, CornerRadius = new CornerRadius(16),
            BorderBrush = surface, BorderThickness = new Thickness(1), Padding = new Thickness(24) };
        Content = shell;
        var panel = new StackPanel();
        shell.Child = panel;
        var top = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 22) };
        close = MakeButton("×", Close, false);
        close.Width = 34; close.Height = 30; close.Padding = new Thickness(0);
        DockPanel.SetDock(close, Dock.Right);
        top.Children.Add(close);
        var brand = new TextBlock { Text = "Composer  /  Updates", Foreground = muted,
            FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        brand.MouseLeftButtonDown += (_, _) => { try { DragMove(); } catch (InvalidOperationException) { } };
        top.Children.Add(brand);
        panel.Children.Add(top);
        var card = new Border { Background = surface, CornerRadius = new CornerRadius(12), Padding = new Thickness(18) };
        panel.Children.Add(card);
        var body = new StackPanel();
        card.Child = body;
        heading = new TextBlock { Text = "Updating Composer", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = ink };
        body.Children.Add(heading);
        body.Children.Add(new TextBlock { Text = "Version " + version, Foreground = muted, FontSize = 13, Margin = new Thickness(0, 5, 0, 20) });
        status = new TextBlock { Foreground = ink, TextWrapping = TextWrapping.Wrap, FontSize = 14 };
        body.Children.Add(status);
        bar = new ProgressBar { Height = 8, Minimum = 0, Maximum = 100, IsIndeterminate = true,
            Foreground = accent, Background = background, Margin = new Thickness(0, 14, 0, 8) };
        body.Children.Add(bar);
        percentage = new TextBlock { Foreground = muted, FontSize = 12, Text = "Preparing update…" };
        body.Children.Add(percentage);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        retry = MakeButton("Try again", () => _ = RunAsync(), true);
        openComposer = MakeButton("Open Composer", Relaunch, false);
        buttons.Children.Add(openComposer); buttons.Children.Add(retry); panel.Children.Add(buttons);
        Closing += (_, e) => { if (busy) e.Cancel = true; };
        Loaded += async (_, _) => await RunAsync();
    }

    private static Brush BrushFrom(string input, string fallback)
    {
        var value = System.Text.RegularExpressions.Regex.IsMatch(input, "^#[0-9a-fA-F]{6}$") ? input : fallback;
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
    }

    private Button MakeButton(string text, Action action, bool primary)
    {
        var button = new Button { Content = text, Foreground = primary ? onAccent : ink,
            Background = primary ? accent : surface, Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(6, 0, 0, 0), MinHeight = 34, BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand, FontSize = 13 };
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetBinding(ContentPresenter.MarginProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(OpacityProperty, 0.82));
        template.Triggers.Add(hover);
        var disabled = new Trigger { Property = IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(OpacityProperty, 0.45));
        template.Triggers.Add(disabled);
        button.Template = template;
        button.Click += (_, _) => action();
        return button;
    }

    private void SetProgress(double? value)
    {
        bar.IsIndeterminate = !value.HasValue;
        TaskbarItemInfo.ProgressState = value.HasValue ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate;
        if (value is double n)
        {
            bar.Value = n;
            TaskbarItemInfo.ProgressValue = n / 100;
            percentage.Text = $"Installing · {n:0}%";
        }
        else percentage.Text = "Working…";
    }

    private async Task RunAsync()
    {
        if (busy || installed) return;
        busy = true;
        retry.Visibility = openComposer.Visibility = Visibility.Collapsed;
        close.IsEnabled = false;
        heading.Text = "Updating Composer";
        status.Text = "Waiting for Composer to close…";
        SetProgress(null);
        try
        {
            await Task.Run(async () =>
            {
                Process? parent = null;
                try { parent = Process.GetProcessById(parentId); }
                catch (ArgumentException) { }
                using (parent)
                {
                    if (parent is not null)
                    {
                        try
                        {
                            if (parent.StartTime.ToUniversalTime().Ticks == parentStarted)
                            {
                                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                                await parent.WaitForExitAsync(timeout.Token);
                            }
                        }
                        catch (InvalidOperationException) when (parent.HasExited) { }
                    }
                }
            });
            status.Text = "Checking the downloaded installer…";
            // Keep the verified file open for reading so it cannot be replaced between verification and install.
            using var stream = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
            var digest = await Task.Run(() => Convert.ToHexString(SHA256.HashData(stream)));
            if (!digest.Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The installer failed verification.");
            status.Text = "Installing the new version. Keep this window open.";
            var result = await Task.Run(() => WindowsInstaller.Install(package, Path.GetDirectoryName(composer)!, log,
                n => Dispatcher.BeginInvoke(new Action(() => { if (busy) SetProgress(n); }))));
            if (result != 0 && result != 3010 && result != 1641)
                throw new InvalidOperationException($"Windows Installer returned error {result}." + (result == 1618 ? " Another installation is running." : ""));
            installed = true;
            SetProgress(100);
            heading.Text = "You're up to date";
            status.Text = result == 0 ? "Reopening Composer…" : "The update is installed. Windows requires a restart.";
            percentage.Text = "Installation complete";
            busy = false;
            if (result == 0) Relaunch();
            else { close.IsEnabled = true; openComposer.Visibility = Visibility.Visible; }
        }
        catch (Exception error)
        {
            heading.Text = "Couldn't finish the update";
            status.Text = error is OperationCanceledException ? "Composer did not close. Close it before retrying." : error.Message;
            percentage.Text = File.Exists(log) ? "Installation log: " + log : "No changes to your projects were requested.";
            bar.IsIndeterminate = false;
            TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Error;
            retry.Visibility = openComposer.Visibility = Visibility.Visible;
        }
        finally { busy = false; close.IsEnabled = true; }
    }

    private void Relaunch()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(composer) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(composer)! });
            if (process is null) throw new InvalidOperationException("Composer did not start.");
            if (installed)
            {
                // The running helper cannot remove its own executable. The next Composer launch cleans its staging directory.
                try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(package)!, "completed"), ""); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            Close();
        }
        catch (Exception error)
        {
            status.Text = "Could not reopen Composer. " + error.Message;
            openComposer.Visibility = Visibility.Visible;
        }
    }
}
