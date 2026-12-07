using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.Web.WebView2.Core;

namespace Composer.Desktop;

public partial class MainWindow
{
    private const string PreferenceSnapshotUrl = "http://localhost:4173/__desktop/preferences.json";
    private static readonly string[] PreferenceKeys = ["composer-settings", "composer-theme", "composer-shortcut-bindings",
        "composer-project-organization"];
    private static string PreferenceFolder => Path.Combine(DesktopDataFolder, "Preferences");
    private static string RecoveryFolder => Path.Combine(DesktopDataFolder, "Recovery");

    private void ApplyDesktopPalette(JsonElement message, bool persist)
    {
        if (!message.TryGetProperty("colors", out var colors) || colors.ValueKind != JsonValueKind.Array
            || colors.GetArrayLength() != 5) return;
        var palette = colors.EnumerateArray().Select(color => color.ValueKind == JsonValueKind.String ? color.GetString() ?? "" : "").ToArray();
        if (palette.Any(color => !System.Text.RegularExpressions.Regex.IsMatch(color, "^#[0-9a-fA-F]{6}$"))) return;
        updaterColors = palette;
        if (!persist) return;
        try { WriteAtomically(PreferenceFolder, "desktop-palette.json", JsonSerializer.Serialize(palette)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Trace.TraceWarning("Could not save the installer palette: {0}", error.Message); }
    }

    private void ReadPreferenceSnapshot(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var request = e.Request;
        if (request.Uri != PreferenceSnapshotUrl) return;
        var trusted = request.Method == "GET" && request.Headers.Contains("Referer")
            && IsEditorAddress(request.Headers.GetHeader("Referer"));
        var snapshot = new Dictionary<string, string>();
        if (trusted)
        {
            foreach (var key in PreferenceKeys)
            {
                var path = Path.Combine(PreferenceFolder, key + ".json");
                try { if (File.Exists(path)) snapshot[key] = File.ReadAllText(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { System.Diagnostics.Trace.TraceWarning("Could not read Composer preferences: {0}", error.Message); }
            }
        }
        e.Response = Editor.CoreWebView2.Environment.CreateWebResourceResponse(
            new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(snapshot)), trusted ? 200 : 403,
            trusted ? "OK" : "Forbidden", "Content-Type: application/json\r\nCache-Control: no-store");
    }

    private static void WriteAtomically(string directory, string name, string json)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        var temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, json);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    private void SaveEditorPreference(string? key, string? value)
    {
        if (key is null || !PreferenceKeys.Contains(key)) return;
        try
        {
            if (value is null) { if (Directory.Exists(PreferenceFolder)) File.Delete(Path.Combine(PreferenceFolder, key + ".json")); }
            else WriteAtomically(PreferenceFolder, key + ".json", value);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { NotifyEditor("Could not save Windows preferences. " + error.Message); }
    }

    private void SaveRecoveryCopy(JsonElement body)
    {
        if (!desktopPreferences.RecoveryCopies || ReadMessageString(body, "id") is not { Length: > 0 } id
            || !body.TryGetProperty("file", out var file) || file.ValueKind != JsonValueKind.Object) return;
        // Project IDs can come from imported files. Keep the filename independent of their contents.
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..24] + ".composer";
        try { WriteAtomically(RecoveryFolder, name, file.GetRawText()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { NotifyEditor("Could not write the recovery copy. " + error.Message); }
    }

    private void NotifyEditor(string message)
    {
        if (Editor.CoreWebView2 is { } view && IsEditorAddress(view.Source))
            view.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "desktop-notice", message }));
    }
}
