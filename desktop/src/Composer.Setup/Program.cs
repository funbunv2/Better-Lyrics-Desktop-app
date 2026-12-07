using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Text.Json;
using System.Runtime.InteropServices;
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
    private enum SetupAction { Install, Repair, Uninstall }

    private static readonly SetupPalette Palette = SetupPalette.Load();
    private static readonly Brush Bg = Paint(Palette.Background), Surface = Paint(Palette.Surface),
        Ink = Paint(Palette.Text), Muted = Paint(Palette.Muted), Accent = Paint(Palette.Accent), OnAccent = Paint(Palette.OnAccent);
    private static readonly Brush Edge = Paint(Palette.Edge), Field = Paint(Palette.Field);
    private readonly StackPanel welcome;
    private readonly Border stageCard;
    private readonly TextBlock stageLabel;
    private int page;
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string DefaultFolder = Path.Combine(LocalAppData, "Programs", "Better Lyrics Composer");
    private const string Executable = "BetterLyricsComposer.exe";
    private readonly string? existingFolder = FindExistingFolder();
    private readonly string version = (Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0)).ToString(3);
    private readonly TextBlock heading, subtitle, detail, progressText;
    private readonly TextBox folder;
    private readonly CheckBox desktopShortcut, launch;
    private readonly Button browse, primary, cancel, close;
    private readonly StackPanel options, progressPanel;
    private readonly StackPanel installOptions;
    private readonly TextBlock maintenanceHint;
    private readonly ProgressBar progress;
    private bool busy, installed;
    private string? destination;
    private SetupAction action;

    private string ActionLabel => action switch
    {
        SetupAction.Repair => "Repair",
        SetupAction.Uninstall => "Uninstall",
        _ => existingFolder is null ? "Install" : "Update",
    };

    private string WorkingLabel => action switch
    {
        SetupAction.Repair => "Repairing",
        SetupAction.Uninstall => "Uninstalling",
        _ => existingFolder is null ? "Installing" : "Updating",
    };

    public SetupWindow()
    {
        Title = "Better Lyrics Composer · Setup";
        Width = 600; Height = 590;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Bg;
        SourceInitialized += (_, _) =>
        {
            // Use the native Windows 11 compositor for rounded corners rather than a layered window.
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            int round = 2;
            try { DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int)); } catch (DllNotFoundException) { }
        };
        try
        {
            var icon = BitmapFrame.Create(new Uri("pack://application:,,,/Brand/Composer.ico"));
            Icon = icon;
        }
        catch { /* The embedded executable icon remains available to Explorer. */ }
        FontFamily = new FontFamily("Segoe UI");
        TaskbarItemInfo = new TaskbarItemInfo();
        var shell = new Border { Background = Bg, BorderBrush = Edge,
            BorderThickness = new Thickness(1), Padding = new Thickness(28, 20, 28, 24) };
        Content = shell;
        var root = new DockPanel { LastChildFill = true };
        shell.Child = root;
        var layout = new StackPanel();

        var top = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 24) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        close = MakeButton("×", Close, false);
        close.Width = 34; close.Height = 30; close.Padding = new Thickness(0);
        DockPanel.SetDock(close, Dock.Right);
        top.Children.Add(close);
        var brand = Text("BETTER LYRICS  /  COMPOSER", 12, Muted);
        brand.VerticalAlignment = VerticalAlignment.Center;
        brand.MouseLeftButtonDown += (_, _) => { try { DragMove(); } catch (InvalidOperationException) { } };
        top.Children.Add(brand);
        stageLabel = Text("01 / 03   ·   Welcome", 12, Muted);
        stageLabel.Margin = new Thickness(0, 0, 0, 12);
        layout.Children.Add(stageLabel);
        var mark = new Image { Source = Icon, Width = 56, Height = 56, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
        RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);
        layout.Children.Add(mark);
        heading = Text(existingFolder is null ? "Install Composer" : "Manage Composer", 25, Ink);
        heading.FontWeight = FontWeights.SemiBold;
        layout.Children.Add(heading);
        subtitle = Text("Better Lyrics Composer · " + version, 13, Muted);
        subtitle.Margin = new Thickness(0, 6, 0, 20);
        layout.Children.Add(subtitle);
        welcome = new StackPanel();
        if (existingFolder is null)
        {
            welcome.Children.Add(Text("Choose where to install Composer and how to open it.", 15, Ink));
        }
        else
        {
            welcome.Children.Add(Text("Choose what you want to do with your installation.", 15, Muted));
            AddAction(SetupAction.Install, "Update Composer", "Install the version included with this setup.");
            AddAction(SetupAction.Repair, "Repair Composer", "Restore missing or damaged app files.");
            AddAction(SetupAction.Uninstall, "Uninstall Composer", "Remove the app and its shortcuts. Keep your projects and preferences.");
        }
        layout.Children.Add(welcome);

        var card = new Border { Background = Surface, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16) };
        card.Visibility = Visibility.Collapsed;
        stageCard = card;
        layout.Children.Add(card);
        var body = new StackPanel();
        card.Child = body;
        options = new StackPanel();
        body.Children.Add(options);
        installOptions = new StackPanel();
        options.Children.Add(installOptions);
        installOptions.Children.Add(Text("Installation folder", 14, Ink));
        var pathRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 8, 0, 7) };
        browse = MakeButton("Browse…", Browse, false);
        DockPanel.SetDock(browse, Dock.Right);
        pathRow.Children.Add(browse);
        folder = new TextBox { Text = existingFolder ?? DefaultFolder, Background = Field, Foreground = Ink,
            BorderBrush = Edge, BorderThickness = new Thickness(1), Padding = new Thickness(9, 8, 9, 8),
            VerticalContentAlignment = VerticalAlignment.Center, CaretBrush = Ink, FontSize = 13 };
        folder.Template = FieldTemplate();
        System.Windows.Automation.AutomationProperties.SetName(folder, "Installation folder");
        pathRow.Children.Add(folder);
        installOptions.Children.Add(pathRow);
        var hint = Text(existingFolder is null ? "Choose a local folder for the app. Projects and settings stay in your user profile."
            : "Your existing installation folder will be kept. Projects and settings will not be moved.", 12, Muted);
        hint.Margin = new Thickness(0, 0, 0, 17);
        installOptions.Children.Add(hint);
        if (existingFolder is not null) { folder.IsReadOnly = true; browse.IsEnabled = false; }
        desktopShortcut = Check("Create a desktop shortcut", File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Better Lyrics Composer.lnk")));
        installOptions.Children.Add(desktopShortcut);
        maintenanceHint = Text("", 14, Ink);
        options.Children.Add(maintenanceHint);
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
        cancel = MakeButton("Cancel", BackOrClose, false);
        primary = MakeButton("Continue", () => _ = NextAsync(), true);
        footer.Children.Add(cancel); footer.Children.Add(primary);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(layout);
        Closing += (_, e) => { if (busy) e.Cancel = true; };
    }

    private void AddAction(SetupAction value, string title, string description)
    {
        var choice = new RadioButton
        {
            Content = Text(title, 15, Ink), Foreground = Ink, GroupName = "SetupAction",
            IsChecked = action == value, Margin = new Thickness(0, 12, 0, 0),
        };
        System.Windows.Automation.AutomationProperties.SetName(choice, title);
        System.Windows.Automation.AutomationProperties.SetHelpText(choice, description);
        choice.Checked += (_, _) => action = value;
        welcome.Children.Add(choice);
        var hint = Text(description, 13, Muted);
        hint.Margin = new Thickness(18, 2, 0, 0);
        welcome.Children.Add(hint);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void AnimatePage()
    {
        var target = page == 0 ? (UIElement)welcome : stageCard;
        target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private async Task NextAsync()
    {
        if (page == 0)
        {
            page = 1;
            welcome.Visibility = Visibility.Collapsed;
            stageCard.Visibility = Visibility.Visible;
            stageLabel.Text = "02 / 03   ·   Confirm";
            heading.Text = ActionLabel + " Composer";
            primary.Content = action == SetupAction.Uninstall ? "Uninstall Composer" : ActionLabel;
            installOptions.Visibility = action == SetupAction.Install ? Visibility.Visible : Visibility.Collapsed;
            maintenanceHint.Visibility = action == SetupAction.Install ? Visibility.Collapsed : Visibility.Visible;
            maintenanceHint.Text = action == SetupAction.Uninstall
                ? "Windows Installer will remove Composer and its shortcuts. Projects and preferences stay in your Windows profile."
                : "Windows Installer will repair the installed version of Composer. Your projects and preferences stay available.";
            launch.Visibility = action == SetupAction.Uninstall ? Visibility.Collapsed : Visibility.Visible;
            cancel.Content = "Back";
            AnimatePage();
            return;
        }
        await RunOrFinishAsync();
    }

    private void BackOrClose()
    {
        if (page != 1 || busy || installed) { Close(); return; }
        page = 0;
        stageCard.Visibility = Visibility.Collapsed;
        welcome.Visibility = Visibility.Visible;
        stageLabel.Text = "01 / 03   ·   Welcome";
        heading.Text = existingFolder is null ? "Install Composer" : "Manage Composer";
        primary.Content = "Continue";
        cancel.Content = "Cancel";
        detail.Text = "";
        AnimatePage();
    }

    private static ControlTemplate FieldTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BackgroundProperty, Field);
        border.SetValue(Border.BorderBrushProperty, Edge);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(FrameworkElement.MarginProperty, new Thickness(9, 7, 9, 7));
        border.AppendChild(host);
        var template = new ControlTemplate(typeof(TextBox)) { VisualTree = border };
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "fieldBorder"));
        // The named element is the actual border, not the TextBox shell.
        border.Name = "fieldBorder";
        template.Triggers.Add(focus);
        return template;
    }

    private static Brush Paint(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    private static TextBlock Text(string value, double size, Brush color) => new() { Text = value, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap };
    private static CheckBox Check(string label, bool value)
    {
        var check = new CheckBox { Content = label, IsChecked = value, Foreground = Ink, Margin = new Thickness(0, 6, 0, 6), FontSize = 13, Cursor = Cursors.Hand };
        var dock = new FrameworkElementFactory(typeof(DockPanel));
        var box = new FrameworkElementFactory(typeof(Border), "checkBox");
        box.SetValue(FrameworkElement.WidthProperty, 18d);
        box.SetValue(FrameworkElement.HeightProperty, 18d);
        box.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 9, 0));
        box.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        box.SetValue(Border.BackgroundProperty, Field);
        box.SetValue(Border.BorderBrushProperty, Edge);
        box.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var tick = new FrameworkElementFactory(typeof(TextBlock), "tick");
        tick.SetValue(TextBlock.TextProperty, "✓");
        tick.SetValue(TextBlock.ForegroundProperty, OnAccent);
        tick.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
        tick.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        tick.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        tick.SetValue(UIElement.VisibilityProperty, Visibility.Hidden);
        box.AppendChild(tick);
        dock.AppendChild(box);
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        dock.AppendChild(content);
        var template = new ControlTemplate(typeof(CheckBox)) { VisualTree = dock };
        var selected = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, Accent, "checkBox"));
        selected.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "tick"));
        template.Triggers.Add(selected);
        check.Template = template;
        return check;
    }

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
        if (settings.GetValue("InstallFolder") is string path && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\"))
            return Path.GetFullPath(path);
        using var association = Registry.CurrentUser.OpenSubKey(@"Software\Classes\BetterLyricsComposer.Project\shell\open\command");
        if (association?.GetValue(null) is string command && command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end > 1 && Path.IsPathFullyQualified(command[1..end])) return Path.GetDirectoryName(command[1..end]);
        }
        return Path.Combine(LocalAppData, "Better Lyrics Composer");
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
            progress.BeginAnimation(ProgressBar.ValueProperty, new DoubleAnimation(Math.Clamp(n, 0, 100), TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            TaskbarItemInfo.ProgressValue = Math.Clamp(n, 0, 100) / 100;
            progressText.Text = $"{WorkingLabel} · {n:0}%";
        }
        else progressText.Text = WorkingLabel + " Composer";
    }

    private async Task RunOrFinishAsync()
    {
        if (busy) return;
        if (installed)
        {
            try
            {
                if (launch.IsVisible && launch.IsChecked == true)
                {
                    using var process = Process.Start(new ProcessStartInfo(Path.Combine(destination!, Executable))
                    { UseShellExecute = true, WorkingDirectory = destination! });
                    if (process is null) throw new InvalidOperationException("Composer did not start.");
                }
                Close();
            }
            catch (Exception error) { detail.Text = "Could not open Composer. " + error.Message; }
            return;
        }
        try
        {
            destination = action == SetupAction.Install ? ValidateFolder() : existingFolder;
            var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Executable));
            try
            {
                if (running.Length > 0) throw new InvalidOperationException("Save your work and close Composer before continuing.");
            }
            finally { foreach (var process in running) process.Dispose(); }
        }
        catch (Exception error) { detail.Text = error.Message; return; }

        busy = true;
        close.IsEnabled = cancel.IsEnabled = primary.IsEnabled = false;
        options.Visibility = Visibility.Collapsed;
        progressPanel.Visibility = Visibility.Visible;
        page = 2;
        stageLabel.Text = "03 / 03   ·   " + WorkingLabel;
        heading.Text = WorkingLabel + " Composer";
        AnimatePage();
        detail.Text = action == SetupAction.Install ? "Checking the included installer." : "Preparing Windows Installer.";
        progressText.Text = WorkingLabel + " Composer";
        progress.BeginAnimation(ProgressBar.ValueProperty, null);
        progress.Value = 0;
        progress.IsIndeterminate = true;
        var shortcut = desktopShortcut.IsChecked == true;
        var staging = Path.Combine(Path.GetTempPath(), "BetterLyricsComposer-setup-" + Guid.NewGuid().ToString("N"));
        var package = Path.Combine(staging, "Composer.msi");
        var log = Path.Combine(staging, "install.log");
        try
        {
            void Report(double? value) => Dispatcher.BeginInvoke(new Action(() => ShowProgress(value)));
            uint result;
            Directory.CreateDirectory(staging);
            if (action == SetupAction.Uninstall)
            {
                result = await Task.Run(() => WindowsInstaller.Uninstall(log, Report));
            }
            else
            {
                await Task.Run(() => ExtractPackageAsync(package));
                detail.Text = destination;
                using var locked = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
                result = await Task.Run(() => action == SetupAction.Repair
                    ? WindowsInstaller.Repair(package, log, Report)
                    : WindowsInstaller.Install(package, destination!, log, Report, shortcut));
            }

            if (result != 0 && result != 3010 && result != 1641)
                throw new InvalidOperationException(InstallerError(result));
            installed = true;
            ShowProgress(100);
            progressText.Text = ActionLabel + " complete";
            heading.Text = action == SetupAction.Uninstall ? "Composer was removed" : "Composer is ready";
            stageLabel.Text = "03 / 03   ·   Complete";
            subtitle.Text = ActionLabel + " finished";
            detail.Text = result != 0 ? "Restart Windows to finish." : action == SetupAction.Uninstall
                ? "Your projects and preferences are still in your Windows profile." : destination;
            options.Visibility = result == 0 && action != SetupAction.Uninstall && destination is not null
                && File.Exists(Path.Combine(destination, Executable)) ? Visibility.Visible : Visibility.Collapsed;
            installOptions.Visibility = maintenanceHint.Visibility = Visibility.Collapsed;
            primary.Content = "Finish";
            cancel.Visibility = Visibility.Collapsed;
        }
        catch (Exception error)
        {
            page = 1;
            stageLabel.Text = "02 / 03   ·   Try again";
            heading.Text = "Setup couldn't finish";
            detail.Text = error.Message + (File.Exists(log) ? "\nLog: " + log : "");
            progress.IsIndeterminate = false;
            TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Error;
            options.Visibility = Visibility.Visible;
            progressPanel.Visibility = Visibility.Collapsed;
            primary.Content = action == SetupAction.Uninstall ? "Retry uninstall" : "Try again";
        }
        finally
        {
            busy = false;
            close.IsEnabled = primary.IsEnabled = cancel.IsEnabled = true;
            try
            {
                File.Delete(package);
                if (installed && File.Exists(log)) File.Delete(log);
                if (Directory.Exists(staging) && !File.Exists(log)) Directory.Delete(staging);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task ExtractPackageAsync(string package)
    {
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
    }

    private static string InstallerError(uint code) => code switch
    {
        1602 => "The installation was canceled. You can retry when ready.",
        1612 or 1706 => "Windows cannot find the original installation files. To repair this version, open its matching Composer Setup.",
        1618 => "Another installation is running. Wait for it to finish, then retry.",
        1638 => "This installer cannot replace the installed version. Use a newer Composer installer.",
        1603 => "Windows could not finish installing Composer. Check the install log for details.",
        _ => $"Windows Installer returned error {code}. Check the install log for details.",
    };
}
