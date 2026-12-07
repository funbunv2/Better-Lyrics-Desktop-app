using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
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
        var window = new Window
        {
            Title = "Composer Lyrics Preview", Width = 780, Height = 540, MinWidth = 320, MinHeight = 240,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = preview,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(26, 26, 28)),
        };
        lyricsPopout = window;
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
            view.Settings.IsWebMessageEnabled = false;
#if !DEBUG
            view.Settings.AreDevToolsEnabled = false;
#endif
            view.NavigationStarting += (_, e) => e.Cancel = !IsLyricsPopoutAddress(e.Uri);
            view.NewWindowRequested += (_, e) => e.Handled = true;
            view.WindowCloseRequested += (_, _) => window.Close();
            request.NewWindow = view;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or OperationCanceledException)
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
