using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;
using Composer.Updater;

namespace Composer.Setup;

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Run(new SetupWindow());
    }
}

internal sealed class SetupWindow : Window
{
    private static readonly Brush Bg = Paint("#1a1a1c"), Surface = Paint("#28292c"),
        Ink = Paint("#ffffff"), Muted = Paint("#b0b0b6"), Accent = Paint("#818cf8"), OnAccent = Paint("#ffffff");
    private static readonly string DefaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Better Lyrics Composer");
    private const string Executable = "BetterLyricsComposer.exe";
    private readonly string? existingFolder = FindExistingFolder();
    private readonly string version = (Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0)).ToString(3);
    private readonly TextBlock heading, subtitle, detail, progressText;
    private readonly TextBox folder;
    private readonly CheckBox desktopShortcut, launch;
    private readonly Button browse, primary, cancel, close;
    private readonly StackPanel options, progressPanel;
    private readonly ProgressBar progress;
    private bool busy, installed;
    private string? destination;

    public SetupWindow()
    {
        Title = "Better Lyrics Composer · Setup";
        Width = 540; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        FontFamily = new FontFamily("Segoe UI");
        TaskbarItemInfo = new TaskbarItemInfo();
        var shell = new Border { Background = Bg, CornerRadius = new CornerRadius(16), BorderBrush = Surface,
            BorderThickness = new Thickness(1), Padding = new Thickness(26) };
        Content = shell;
        var layout = new StackPanel();
        shell.Child = layout;

        var top = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 24) };
        close = MakeButton("×", Close, false);
        close.Width = 34; close.Height = 30; close.Padding = new Thickness(0);
        DockPanel.SetDock(close, Dock.Right);
        top.Children.Add(close);
        var brand = Text("Composer   /   Setup", 14, Muted);
        brand.VerticalAlignment = VerticalAlignment.Center;
        brand.MouseLeftButtonDown += (_, _) => { try { DragMove(); } catch (InvalidOperationException) { } };
        top.Children.Add(brand);
        layout.Children.Add(top);

        heading = Text(existingFolder is null ? "Install Composer" : "Update Composer", 25, Ink);
        heading.FontWeight = FontWeights.SemiBold;
        layout.Children.Add(heading);
        subtitle = Text("Better Lyrics Composer · " + version, 13, Muted);
        subtitle.Margin = new Thickness(0, 6, 0, 20);
        layout.Children.Add(subtitle);

        var card = new Border { Background = Surface, CornerRadius = new CornerRadius(12), Padding = new Thickness(18) };
        layout.Children.Add(card);
        var body = new StackPanel();
        card.Child = body;
        options = new StackPanel();
        body.Children.Add(options);
        options.Children.Add(Text("Installation folder", 14, Ink));
        var pathRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 8, 0, 7) };
        browse = MakeButton("Browse…", Browse, false);
        DockPanel.SetDock(browse, Dock.Right);
        pathRow.Children.Add(browse);
        folder = new TextBox { Text = existingFolder ?? DefaultFolder, Background = Bg, Foreground = Ink,
            BorderBrush = Muted, BorderThickness = new Thickness(1), Padding = new Thickness(9, 8, 9, 8),
            VerticalContentAlignment = VerticalAlignment.Center, CaretBrush = Ink, FontSize = 13 };
        System.Windows.Automation.AutomationProperties.SetName(folder, "Installation folder");
        pathRow.Children.Add(folder);
        options.Children.Add(pathRow);
        var hint = Text(existingFolder is null ? "Choose a local folder for the app. Projects and settings stay in your user profile."
            : "Your existing installation folder will be kept. Projects and settings will not be moved.", 12, Muted);
        hint.Margin = new Thickness(0, 0, 0, 17);
        options.Children.Add(hint);
        if (existingFolder is not null) { folder.IsReadOnly = true; browse.IsEnabled = false; }
        desktopShortcut = Check("Create a desktop shortcut", File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Better Lyrics Composer.lnk")));
        options.Children.Add(desktopShortcut);
        launch = Check("Open Composer when setup finishes", true);
        options.Children.Add(launch);

        progressPanel = new StackPanel { Visibility = Visibility.Collapsed };
        body.Children.Add(progressPanel);
        progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, Background = Bg, Foreground = Accent,
            Margin = new Thickness(0, 6, 0, 9), IsIndeterminate = true };
        progressPanel.Children.Add(progress);
        progressText = Text("Preparing…", 13, Muted);
        progressPanel.Children.Add(progressText);
        detail = Text("", 13, Muted);
        detail.Margin = new Thickness(0, 12, 0, 0);
        layout.Children.Add(detail);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        cancel = MakeButton("Cancel", Close, false);
        primary = MakeButton(existingFolder is null ? "Install" : "Update", () => _ = InstallOrFinishAsync(), true);
        footer.Children.Add(cancel); footer.Children.Add(primary); layout.Children.Add(footer);
        Closing += (_, e) => { if (busy) e.Cancel = true; };
    }

    private static Brush Paint(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    private static TextBlock Text(string value, double size, Brush color) => new() { Text = value, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap };
    private static CheckBox Check(string label, bool value) => new() { Content = label, IsChecked = value, Foreground = Ink, Margin = new Thickness(0, 5, 0, 5), FontSize = 13 };

    private static Button MakeButton(string text, Action action, bool primary)
    {
        var button = new Button { Content = text, Foreground = primary ? OnAccent : Ink,
            Background = primary ? Accent : Bg, Padding = new Thickness(16, 9, 16, 9),
            MinHeight = 35, Margin = new Thickness(7, 0, 0, 0), BorderThickness = new Thickness(0), Cursor = Cursors.Hand, FontSize = 13 };
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetBinding(ContentPresenter.MarginProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        foreach (var (property, value, opacity) in new[] { (UIElement.IsMouseOverProperty, true, 0.82), (UIElement.IsEnabledProperty, false, 0.45) })
        {
            var trigger = new Trigger { Property = property, Value = value };
            trigger.Setters.Add(new Setter(UIElement.OpacityProperty, opacity));
            template.Triggers.Add(trigger);
        }
        button.Template = template;
        button.Click += (_, _) => action();
        return button;
    }

    private static string? FindExistingFolder()
    {
        // The association is also present in earlier versions that did not record InstallFolder.
        using var settings = Registry.CurrentUser.OpenSubKey(@"Software\ComposerDesktop");
        if (settings?.GetValue("Installed") is not int installed || installed != 1) return null;
        if (settings.GetValue("InstallFolder") is string path && File.Exists(Path.Combine(path, Executable))) return Path.GetFullPath(path);
        using var association = Registry.CurrentUser.OpenSubKey(@"Software\Classes\BetterLyricsComposer.Project\shell\open\command");
        if (association?.GetValue(null) is string command && command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end > 1 && File.Exists(command[1..end])) return Path.GetDirectoryName(command[1..end]);
        }
        return DefaultFolder;
    }

    private void Browse()
    {
        var dialog = new OpenFolderDialog { Title = "Choose an installation folder", Multiselect = false };
        if (Directory.Exists(folder.Text)) dialog.InitialDirectory = folder.Text;
        if (dialog.ShowDialog(this) == true)
        {
            // A folder picker usually selects a parent. Keep the app in a dedicated subfolder.
            folder.Text = Path.GetFileName(dialog.FolderName.TrimEnd(Path.DirectorySeparatorChar)).Equals("Better Lyrics Composer", StringComparison.OrdinalIgnoreCase)
                ? dialog.FolderName : Path.Combine(dialog.FolderName, "Better Lyrics Composer");
        }
    }

    private string ValidateFolder()
    {
        var input = folder.Text.Trim();
        if (string.IsNullOrWhiteSpace(input) || !Path.IsPathFullyQualified(input) || input.StartsWith(@"\\") || input.Contains('"'))
            throw new InvalidDataException("Choose an absolute folder on a local drive.");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        var root = Path.GetPathRoot(path)!;
        if (string.Equals(Path.TrimEndingDirectorySeparator(root), path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a subfolder rather than the drive root.");
        var drive = new DriveInfo(root);
        if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
            throw new InvalidDataException("Choose a folder on a local fixed drive.");
        if (drive.AvailableFreeSpace < 1024L * 1024 * 1024)
            throw new InvalidDataException("At least 1 GB of free space is required on the installation drive.");
        if (existingFolder is null && Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
            throw new InvalidDataException("Choose an empty folder for a new installation.");
        return path;
    }

    private void ShowProgress(double? value)
    {
        if (!busy) return;
        progress.IsIndeterminate = !value.HasValue;
        TaskbarItemInfo.ProgressState = value.HasValue ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate;
        if (value is double n)
        {
            progress.Value = Math.Clamp(n, 0, 100);
            TaskbarItemInfo.ProgressValue = progress.Value / 100;
            progressText.Text = $"Installing · {n:0}%";
        }
        else progressText.Text = "Installing…";
    }

    private async Task InstallOrFinishAsync()
    {
        if (busy) return;
        if (installed)
        {
            try
            {
                if (launch.IsChecked == true)
                {
                    using var process = Process.Start(new ProcessStartInfo(Path.Combine(destination!, Executable)) { UseShellExecute = true, WorkingDirectory = destination! });
                    if (process is null) throw new InvalidOperationException("Composer did not start.");
                }
                Close();
            }
            catch (Exception error) { detail.Text = "Could not open Composer. " + error.Message; }
            return;
        }
        try
        {
            destination = ValidateFolder();
            var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Executable));
            try
            {
                if (running.Length > 0) throw new InvalidOperationException("Close Composer and save your work before installing.");
            }
            finally { foreach (var process in running) process.Dispose(); }
        }
        catch (Exception error) { detail.Text = error.Message; return; }

        busy = true;
        close.IsEnabled = cancel.IsEnabled = primary.IsEnabled = false;
        options.Visibility = Visibility.Collapsed;
        progressPanel.Visibility = Visibility.Visible;
        heading.Text = "Installing Composer";
        detail.Text = "Extracting and verifying the installer…";
        progress.IsIndeterminate = true;
        var shortcut = desktopShortcut.IsChecked == true;
        var staging = Path.Combine(Path.GetTempPath(), "BetterLyricsComposer-setup-" + Guid.NewGuid().ToString("N"));
        var package = Path.Combine(staging, "Composer.msi");
        var log = Path.Combine(staging, "install.log");
        try
        {
            await Task.Run(async () =>
            {
                Directory.CreateDirectory(staging);
                var assembly = Assembly.GetExecutingAssembly();
                using var hashStream = assembly.GetManifestResourceStream("Composer.Setup.Package.sha256") ?? throw new InvalidDataException("Missing installer checksum.");
                using var reader = new StreamReader(hashStream);
                var expected = (await reader.ReadToEndAsync()).Trim();
                using var embedded = assembly.GetManifestResourceStream("Composer.Setup.Package.msi") ?? throw new InvalidDataException("Missing embedded installer.");
                await using (var output = new FileStream(package, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
                    await embedded.CopyToAsync(output);
                using var verified = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!Convert.ToHexString(SHA256.HashData(verified)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The embedded installer failed verification.");
            });
            detail.Text = "Installing to " + destination;
            using var locked = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
            var result = await Task.Run(() => WindowsInstaller.Install(package, destination!, log,
                n => Dispatcher.BeginInvoke(new Action(() => ShowProgress(n))), shortcut));
            if (result != 0 && result != 3010 && result != 1641)
                throw new InvalidOperationException($"Windows Installer returned error {result}." + (result == 1618 ? " Another installation is running." : ""));
            installed = true;
            ShowProgress(100);
            progressText.Text = "Installation complete";
            heading.Text = "Composer is ready";
            subtitle.Text = version + " · Installed successfully";
            detail.Text = result == 0 ? "Installed to " + destination : "Windows needs to restart to finish the installation.";
            if (result != 0) launch.IsChecked = false;
            // Keep only the launch choice on the completion screen.
            options.Visibility = Visibility.Visible;
            foreach (UIElement child in options.Children) child.Visibility = child == launch ? Visibility.Visible : Visibility.Collapsed;
            primary.Content = "Finish";
            cancel.Visibility = Visibility.Collapsed;
        }
        catch (Exception error)
        {
            heading.Text = "Setup couldn't finish";
            detail.Text = error.Message + (File.Exists(log) ? "\nLog: " + log : "");
            progress.IsIndeterminate = false;
            TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Error;
            options.Visibility = Visibility.Visible;
            progressPanel.Visibility = Visibility.Collapsed;
            primary.Content = "Try again";
        }
        finally
        {
            busy = false;
            close.IsEnabled = primary.IsEnabled = cancel.IsEnabled = true;
            try
            {
                File.Delete(package);
                if (installed) Directory.Delete(staging, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
