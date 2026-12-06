using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;

namespace Composer.Desktop;

public partial class MainWindow
{
    private const int SystemCommandMessage = 0x0112;
    private const int UpdateMenuCommand = 0x1F20;
    private const uint MenuSeparator = 0x0800;
    private readonly DiscordPresence discordPresence = new();

    private void AddDiscordMenuItem(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var menu = GetSystemMenu(handle, false);
        if (menu == IntPtr.Zero || HwndSource.FromHwnd(handle) is not { } source) return;

        AppendMenu(menu, MenuSeparator, 0, null);
        AppendMenu(menu, 0, UpdateMenuCommand, "Check for updates…");
        source.AddHook(HandleDiscordMenu);
    }

    private IntPtr HandleDiscordMenu(IntPtr handle, int message, IntPtr command, IntPtr parameter, ref bool handled)
    {
        if (message == SystemCommandMessage && (command.ToInt64() & 0xFFF0) == UpdateMenuCommand)
        {
            handled = true;
            Dispatcher.InvokeAsync(() => { _ = CheckForUpdatesAsync(true); });
        }
        return IntPtr.Zero;
    }

    private void SendDiscordSettings(string? error = null)
    {
        if (Editor.CoreWebView2 is not { } webView || !IsEditorAddress(webView.Source)) return;
        var s = discordPresence.Settings;
        webView.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            kind = "discord-settings-state", error,
            preferences = new { enabled = s.Enabled, showSongTitle = s.ShowSongTitle, showArtwork = s.ShowArtwork,
                secondaryLine = s.SecondaryLine.ToString(), applicationId = s.ApplicationId },
        }));
    }

    private bool savingDiscordSettings;
    private async Task RunDiscordSettingsAsync(JsonElement request)
    {
        var command = ReadMessageString(request, "command");
        if (command == "read") { SendDiscordSettings(); return; }
        if (command != "save" || savingDiscordSettings || !request.TryGetProperty("preferences", out var p)
            || p.ValueKind != JsonValueKind.Object) return;
        var id = ReadMessageString(p, "applicationId")?.Trim();
        if (!DiscordPresenceSettings.IsApplicationId(id) ||
            !Enum.TryParse<DiscordSecondaryLine>(ReadMessageString(p, "secondaryLine"), out var line) || !Enum.IsDefined(line))
        { SendDiscordSettings("Enter a valid numeric Discord Application ID and activity option."); return; }
        if (!p.TryGetProperty("enabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !p.TryGetProperty("showSongTitle", out var song) || song.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !p.TryGetProperty("showArtwork", out var art) || art.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        { SendDiscordSettings("Invalid Discord preferences."); return; }
        savingDiscordSettings = true;
        try
        {
            var updated = new DiscordPresenceSettings(id!, enabled.GetBoolean(), song.GetBoolean(), line, art.GetBoolean());
            updated.Save();
            await discordPresence.ConfigureAsync(updated);
            SendPresencePreferences();
            SendDiscordSettings();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SendDiscordSettings("Could not save Discord settings: " + error.Message);
        }
        finally { savingDiscordSettings = false; }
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
