using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Forms = System.Windows.Forms;

namespace Composer.Desktop;

public partial class MainWindow
{
    private Forms.NotifyIcon? trayIcon;
    private Forms.ToolStripMenuItem? trayStatus;
    private Forms.ToolStripMenuItem? trayCancel;
    private System.Drawing.Icon? trayImage;
    private Window? lyricsPopout;
    private bool restoringFromTray;
    private bool separationBusy;
    private int? separationPercent;

    private static bool IsLyricsPopoutAddress(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == "http" &&
        uri.Host == "127.0.0.1" && uri.Port == 4173 && uri.UserInfo.Length == 0 &&
        uri.AbsolutePath.TrimEnd('/') == "/preview-frame" && uri.Fragment.Length == 0 &&
        uri.Query == "?parent=http%3A%2F%2Flocalhost%3A4173";

    private void MinimizeToTray()
    {
        if (!desktopPreferences.MinimizeToTray || restoringFromTray || requestingClose
            || WindowState != WindowState.Minimized || !IsVisible) return;
        if (trayIcon is null)
        {
            trayImage = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ??
                (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open Composer", null, (_, _) => RestoreFromTray());
            trayStatus = new Forms.ToolStripMenuItem { Enabled = false };
            trayCancel = new Forms.ToolStripMenuItem("Cancel separation");
            trayCancel.Click += (_, _) =>
            {
                if (Editor.CoreWebView2 is { } view && IsEditorAddress(view.Source))
                    view.PostWebMessageAsJson("{\"kind\":\"cancel-separation\"}");
            };
            menu.Items.Add(trayStatus);
            menu.Items.Add(trayCancel);
            menu.Items.Add("Exit Composer", null, (_, _) => { RestoreFromTray(); Close(); });
            trayIcon = new Forms.NotifyIcon { Text = "Better Lyrics Composer", Icon = trayImage, ContextMenuStrip = menu };
            trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        }
        UpdateTrayStatus();
        trayIcon.Visible = true;
        Hide();
    }

    private void UpdateTrayStatus()
    {
        if (trayStatus is null || trayCancel is null) return;
        trayStatus.Visible = trayCancel.Visible = separationBusy;
        trayStatus.Text = separationPercent is int percent
            ? $"Vocal separation ({Math.Clamp(percent, 0, 100)}%)" : "Vocal separation running";
    }

    private void RestoreFromTray()
    {
        restoringFromTray = true;
        try
        {
            if (!IsVisible) Show();
            WindowState = WindowState.Normal;
            if (trayIcon is not null) trayIcon.Visible = false;
            Activate();
        }
        finally { restoringFromTray = false; }
    }

    private async Task OpenLyricsPopoutAsync(CoreWebView2NewWindowRequestedEventArgs request)
    {
        using var deferral = request.GetDeferral();
        if (lyricsPopout is not null) { lyricsPopout.Activate(); return; }
        var preview = new WebView2();
        var clientArea = new Grid { UseLayoutRounding = true };
        clientArea.Children.Add(preview);
        var window = new Window
        {
            Title = "Composer Lyrics Preview", Width = 780, Height = 540, MinWidth = 320, MinHeight = 240,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = clientArea, Icon = Icon,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(26, 26, 28)),
        };
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(20), UseAeroCaptionButtons = false,
        });
        lyricsPopout = window;
        window.StateChanged += (_, _) =>
        {
            FitWebViewToWorkArea(window, clientArea, preview);
            SendPopoutWindowState();
        };
        window.LocationChanged += (_, _) => FitWebViewToWorkArea(window, clientArea, preview);
        window.DpiChanged += (_, _) => FitWebViewToWorkArea(window, clientArea, preview);
        clientArea.SizeChanged += (_, _) => FitWebViewToWorkArea(window, clientArea, preview);

        void SendPopoutWindowState()
        {
            if (lyricsPopout != window || preview.CoreWebView2 is not { } webView || !IsLyricsPopoutAddress(webView.Source)) return;
            webView.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "window-state", maximized = window.WindowState == WindowState.Maximized }));
        }
        window.Closed += (_, _) => { lyricsPopout = null; preview.Dispose(); };
        try
        {
            window.Show();
            await preview.EnsureCoreWebView2Async(Editor.CoreWebView2.Environment);
            if (lyricsPopout != window) return;
            var view = preview.CoreWebView2;
            view.Settings.AreHostObjectsAllowed = false;
            view.Settings.AreBrowserAcceleratorKeysEnabled = false;
            view.Settings.IsZoomControlEnabled = false;
            view.Settings.IsPinchZoomEnabled = false;
            view.Settings.IsStatusBarEnabled = false;
            view.Settings.IsWebMessageEnabled = true;
            view.Settings.IsNonClientRegionSupportEnabled = true;
            preview.ZoomFactor = 1;
#if !DEBUG
            view.Settings.AreDevToolsEnabled = false;
#endif
            view.NavigationStarting += (_, e) => e.Cancel = !IsLyricsPopoutAddress(e.Uri);
            view.NewWindowRequested += (_, e) => e.Handled = true;
            view.WindowCloseRequested += (_, _) => window.Close();
            view.WebMessageReceived += (_, e) =>
            {
                if (!IsLyricsPopoutAddress(e.Source) || lyricsPopout != window) return;
                using var message = JsonDocument.Parse(e.WebMessageAsJson);
                var body = message.RootElement;
                if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String) return;
                if (kind.GetString() == "window-controls-ready") SendPopoutWindowState();
                else if (kind.GetString() == "window-command" && body.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String)
                {
                    var action = command.GetString();
                    Dispatcher.InvokeAsync(() => { if (lyricsPopout == window) RunWindowCommand(window, action); });
                }
            };
            var launchScript = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "DesktopLaunch.js"));
            if (lyricsPopout != window) return;
            await view.AddScriptToExecuteOnDocumentCreatedAsync(launchScript);
            if (lyricsPopout != window) return;
            request.NewWindow = view;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or OperationCanceledException or IOException)
        {
            if (lyricsPopout == window) window.Close();
            Trace.TraceWarning("Could not open lyrics preview: {0}", error.Message);
            NotifyEditor("Composer couldn't open the lyrics preview window.");
        }
    }

    private void DisposeDesktopWindows(object? sender, EventArgs e)
    {
        lyricsPopout?.Close();
        trayIcon?.ContextMenuStrip?.Dispose();
        trayIcon?.Dispose();
        trayImage?.Dispose();
    }
}
