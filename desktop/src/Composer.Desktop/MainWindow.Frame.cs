using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;

namespace Composer.Desktop;

public partial class MainWindow
{
    private const uint MonitorDefaultToNearest = 2;

    private void FitEditorToWorkArea()
    {
        if (WindowState != WindowState.Maximized)
        {
            if (Editor.Margin != default) Editor.Margin = default;
            return;
        }

        if (PresentationSource.FromVisual(ClientArea) is not HwndSource { CompositionTarget: { } target } source) return;
        var monitor = MonitorFromWindow(source.Handle, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;

        // WindowChrome clips the invisible resize frame when maximized, while WPF still lays it out.
        // Inset the WebView by the clipped pixels so the entire header and workspace stay visible.
        var topLeft = ClientArea.PointToScreen(new Point(0, 0));
        var bottomRight = ClientArea.PointToScreen(new Point(ClientArea.ActualWidth, ClientArea.ActualHeight));
        var toDip = target.TransformFromDevice;
        Editor.Margin = new Thickness(
            Math.Max(0, info.WorkArea.Left - topLeft.X) * toDip.M11,
            Math.Max(0, info.WorkArea.Top - topLeft.Y) * toDip.M22,
            Math.Max(0, bottomRight.X - info.WorkArea.Right) * toDip.M11,
            Math.Max(0, bottomRight.Y - info.WorkArea.Bottom) * toDip.M22);
    }

    private void SendWindowState()
    {
        if (Editor.CoreWebView2 is not { } webView || !IsEditorAddress(webView.Source)) return;

        webView.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            kind = "window-state",
            maximized = WindowState == WindowState.Maximized,
        }));
    }

    private void RunWindowCommand(string? command)
    {
        switch (command)
        {
            case "minimize":
                SystemCommands.MinimizeWindow(this);
                break;
            case "maximize-or-restore":
                if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
                else SystemCommands.MaximizeWindow(this);
                break;
            case "close":
                Close();
                break;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public MonitorRect MonitorArea, WorkArea;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
