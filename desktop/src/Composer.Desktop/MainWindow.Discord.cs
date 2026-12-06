using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;

namespace Composer.Desktop;

public partial class MainWindow
{
    private const int SystemCommandMessage = 0x0112;
    private const int DiscordMenuCommand = 0x1F10;
    private const int UpdateMenuCommand = 0x1F20;
    private const uint MenuSeparator = 0x0800;
    private readonly DiscordPresence discordPresence = new();

    private void AddDiscordMenuItem(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var menu = GetSystemMenu(handle, false);
        if (menu == IntPtr.Zero || HwndSource.FromHwnd(handle) is not { } source) return;

        AppendMenu(menu, MenuSeparator, 0, null);
        AppendMenu(menu, 0, DiscordMenuCommand, "Discord Rich Presence…");
        AppendMenu(menu, 0, UpdateMenuCommand, "Check for updates…");
        source.AddHook(HandleDiscordMenu);
    }

    private IntPtr HandleDiscordMenu(IntPtr handle, int message, IntPtr command, IntPtr parameter, ref bool handled)
    {
        if (message == SystemCommandMessage && (command.ToInt64() & 0xFFF0) == DiscordMenuCommand)
        {
            handled = true;
            Dispatcher.InvokeAsync(ShowDiscordSettings);
        }
        else if (message == SystemCommandMessage && (command.ToInt64() & 0xFFF0) == UpdateMenuCommand)
        {
            handled = true;
            Dispatcher.InvokeAsync(() => { _ = CheckForUpdatesAsync(true); });
        }
        return IntPtr.Zero;
    }

    private async void ShowDiscordSettings()
    {
        var window = new DiscordPresenceWindow(discordPresence.Settings) { Owner = this };
        if (window.ShowDialog() != true) return;
        await discordPresence.ConfigureAsync(window.Settings);
        SendPresencePreferences();
    }

    private void SendPresencePreferences()
    {
        if (!editorReady || Editor.CoreWebView2 is not { } webView || !IsEditorAddress(webView.Source)) return;
        var settings = discordPresence.Settings;
        webView.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            kind = "presence-preferences",
            enabled = settings.Enabled,
            showSongTitle = settings.ShowSongTitle,
            showArtwork = settings.ShowSongTitle && settings.ShowArtwork,
            showArtist = settings.ShowSongTitle && settings.SecondaryLine == DiscordSecondaryLine.Artist,
            showAlbum = settings.ShowSongTitle && settings.SecondaryLine == DiscordSecondaryLine.Album,
            showProgress = settings.IncludesProgress,
        }));
    }

    private static string? ReadMessageString(JsonElement message, string property) =>
        message.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadMessageCount(JsonElement message, string property) =>
        message.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var count) && count >= 0 ? count : null;

    [DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool revert);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, nuint item, string? text);
}
