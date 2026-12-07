using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace Composer.Desktop;

public partial class MainWindow
{
    private static readonly string DesktopDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Better Lyrics Composer");
    private static readonly string DesktopPreferencesPath = Path.Combine(DesktopDataFolder, "desktop-settings.json");

    private sealed record DesktopPreferences(bool AutoUpdates = true, bool RememberWindow = true,
        string ExportFolder = "", double? Left = null, double? Top = null,
        double? Width = null, double? Height = null, bool Maximized = false, bool RecoveryCopies = false,
        bool BetaUpdates = false, bool MinimizeToTray = false);

    private DesktopPreferences desktopPreferences = LoadDesktopPreferences();

    private static DesktopPreferences LoadDesktopPreferences()
    {
        try
        {
            if (File.Exists(DesktopPreferencesPath))
                return JsonSerializer.Deserialize<DesktopPreferences>(File.ReadAllText(DesktopPreferencesPath)) ?? new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning("Could not read desktop settings: {0}", error.Message);
        }
        return new();
    }

    private void StoreDesktopPreferences()
    {
        var temporary = DesktopPreferencesPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(DesktopDataFolder);
            File.WriteAllText(temporary, JsonSerializer.Serialize(desktopPreferences));
            File.Move(temporary, DesktopPreferencesPath, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not save desktop settings: {0}", error.Message);
            if (IsLoaded) Warn("Composer could not save your desktop settings.");
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Trace.TraceWarning("Could not remove desktop settings temporary file: {0}", error.Message); }
        }
    }

    private void RestoreDesktopWindow()
    {
        var p = desktopPreferences;
        if (!p.RememberWindow || p.Left is not double x || p.Top is not double y ||
            p.Width is not double w || p.Height is not double h ||
            !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h)) return;
        var area = SystemParameters.WorkArea;
        // Restore inside the current virtual desktop, falling back to the primary work area
        // when a saved monitor has been disconnected.
        var virtualArea = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!virtualArea.IntersectsWith(new Rect(x, y, Math.Max(1, w), Math.Max(1, h)))) { x = area.Left; y = area.Top; }
        Width = Math.Clamp(w, MinWidth, Math.Max(MinWidth, virtualArea.Width));
        Height = Math.Clamp(h, MinHeight, Math.Max(MinHeight, virtualArea.Height));
        Left = Math.Clamp(x, virtualArea.Left, Math.Max(virtualArea.Left, virtualArea.Right - 100));
        Top = Math.Clamp(y, virtualArea.Top, Math.Max(virtualArea.Top, virtualArea.Bottom - 60));
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (p.Maximized) WindowState = WindowState.Maximized;
    }

    private void SaveDesktopWindow(object? sender, EventArgs e)
    {
        if (!desktopPreferences.RememberWindow) return;
        var bounds = RestoreBounds;
        if (bounds.IsEmpty || !double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y)
            || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height)) return;
        desktopPreferences = desktopPreferences with
        {
            Left = bounds.Left, Top = bounds.Top, Width = bounds.Width, Height = bounds.Height,
            Maximized = WindowState == WindowState.Maximized,
        };
        StoreDesktopPreferences();
    }

    private void SendDiskCapacity(string? id)
    {
        if (id is not { Length: <= 80 } || Editor.CoreWebView2 is not { } webView || !IsEditorAddress(webView.Source)) return;
        long? freeBytes = null;
        long? totalBytes = null;
        try
        {
            var root = Path.GetPathRoot(DesktopDataFolder);
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                freeBytes = drive.AvailableFreeSpace;
                totalBytes = drive.TotalSize;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { Trace.TraceWarning("Could not read disk free space: {0}", error.Message); }
        webView.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "desktop-disk-result", id, freeBytes, totalBytes }));
    }

    private void SendDesktopSettings()
    {
        if (Editor.CoreWebView2 is not { } webView || !IsEditorAddress(webView.Source)) return;
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        webView.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            kind = "desktop-settings-state",
            version = version?.ToString(3) ?? "unknown",
            autoUpdates = desktopPreferences.AutoUpdates,
            betaUpdates = desktopPreferences.BetaUpdates,
            minimizeToTray = desktopPreferences.MinimizeToTray,
            rememberWindow = desktopPreferences.RememberWindow,
            recoveryCopies = desktopPreferences.RecoveryCopies,
            dataFolder = DesktopDataFolder,
            exportFolder = desktopPreferences.ExportFolder,
        }));
    }

    private void RunDesktopSettingsCommand(string? command, bool value)
    {
        try
        {
            switch (command)
            {
                case "read": break;
                case "updates": OpenUpdater(); return;
                case "update-read": PublishUpdate(); return;
                case "update-download": _ = DownloadSelectedUpdateAsync(); return;
                case "update-cancel": activeUpdate?.Cancel(); return;
                case "update-install": InstallSelectedUpdate(); return;
                case "betaUpdates":
                    if (desktopPreferences.BetaUpdates != value && ChangeUpdateChannel())
                    {
                        desktopPreferences = desktopPreferences with { BetaUpdates = value };
                        StoreDesktopPreferences();
                        PublishUpdate();
                    }
                    break;
                case "minimizeToTray":
                    desktopPreferences = desktopPreferences with { MinimizeToTray = value };
                    StoreDesktopPreferences();
                    break;
                case "recoveryCopies":
                    desktopPreferences = desktopPreferences with { RecoveryCopies = value };
                    StoreDesktopPreferences();
                    break;
                case "recovery-folder":
                    Directory.CreateDirectory(RecoveryFolder);
                    using (Process.Start(new ProcessStartInfo(RecoveryFolder) { UseShellExecute = true })) { }
                    break;
                case "autoUpdates":
                    desktopPreferences = desktopPreferences with { AutoUpdates = value };
                    StoreDesktopPreferences();
                    break;
                case "rememberWindow":
                    desktopPreferences = desktopPreferences with { RememberWindow = value };
                    StoreDesktopPreferences();
                    break;
                case "data":
                    Directory.CreateDirectory(DesktopDataFolder);
                    using (Process.Start(new ProcessStartInfo(DesktopDataFolder) { UseShellExecute = true })) { }
                    break;
                case "choose-export":
                    var dialog = new OpenFolderDialog { Title = "Choose Composer export and backup folder",
                        InitialDirectory = Directory.Exists(desktopPreferences.ExportFolder) ? desktopPreferences.ExportFolder :
                            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) };
                    if (dialog.ShowDialog(this) == true)
                    {
                        desktopPreferences = desktopPreferences with { ExportFolder = dialog.FolderName };
                        StoreDesktopPreferences();
                    }
                    break;
                case "reset-export":
                    desktopPreferences = desktopPreferences with { ExportFolder = "" };
                    StoreDesktopPreferences();
                    break;
                default: return;
            }
            SendDesktopSettings();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Warn("Composer could not complete the desktop action. " + error.Message);
        }
    }
}
