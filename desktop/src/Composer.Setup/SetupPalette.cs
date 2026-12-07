using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Media;

namespace Composer.Setup;

internal sealed record SetupPalette(string Background, string Surface, string Text, string Muted, string Accent, string OnAccent, string Edge, string Field)
{
    public static SetupPalette Load()
    {
        var tokens = new Dictionary<string, string> { ["bg-dark"] = "#1a1a1c", ["bg"] = "#28292c", ["text"] = "#ffffff", ["accent"] = "#818cf8" };
        try
        {
            var preferences = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Better Lyrics Composer", "Preferences");
            var resolved = Path.Combine(preferences, "desktop-palette.json");
            if (File.Exists(resolved) && new FileInfo(resolved).Length < 256)
            {
                var values = JsonSerializer.Deserialize<string[]>(File.ReadAllText(resolved));
                if (values is { Length: 5 } && values.All(value => value is not null &&
                    System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9a-fA-F]{6}$")))
                    return FromTokens(values[0], values[1], values[2], values[3], values[4]);
            }
            var path = Path.Combine(preferences, "composer-theme.json");
            if (File.Exists(path) && new FileInfo(path).Length < 1024 * 1024)
            {
                using var state = JsonDocument.Parse(File.ReadAllText(path));
                var theme = state.RootElement.GetProperty("state");
                var id = theme.GetProperty("activeThemeId").GetString() ?? "default";
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Composer.Setup.ThemePresets.json")!;
                using var presets = JsonDocument.Parse(stream);
                JsonElement selected = default;
                if (!presets.RootElement.TryGetProperty(id, out selected) && theme.TryGetProperty("customThemes", out var custom))
                {
                    foreach (var candidate in custom.EnumerateArray())
                        if (candidate.GetProperty("id").GetString() == id) { selected = candidate.GetProperty("tokens"); break; }
                }
                if (selected.ValueKind == JsonValueKind.Object)
                    foreach (var p in selected.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is string v &&
                            System.Text.RegularExpressions.Regex.IsMatch(v, "^#[0-9a-fA-F]{6}$")) tokens[p.Name] = v;
            }
        }
        catch { /* A missing or older preference uses the default Composer theme. */ }
        string bg = tokens["bg-dark"], surface = tokens["bg"], text = tokens["text"], accent = tokens["accent"];
        return FromTokens(bg, surface, text, accent,
            tokens.GetValueOrDefault("on-accent", Luminance(accent) > .31 ? "#15161a" : "#ffffff"));
    }

    private static SetupPalette FromTokens(string bg, string surface, string text, string accent, string onAccent) =>
        new(bg, surface, text, Mix(surface, text, .55), accent, onAccent,
            Mix(surface, text, .13), Mix(bg, surface, .45));

    private static string Mix(string a, string b, double t)
    {
        var x = (Color)ColorConverter.ConvertFromString(a);
        var y = (Color)ColorConverter.ConvertFromString(b);
        byte Blend(byte l, byte r) => (byte)Math.Round(l + (r - l) * t);
        return $"#{Blend(x.R,y.R):x2}{Blend(x.G,y.G):x2}{Blend(x.B,y.B):x2}";
    }
    private static double Luminance(string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        double Linear(byte v) { double x = v / 255d; return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4); }
        return .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
    }
}
