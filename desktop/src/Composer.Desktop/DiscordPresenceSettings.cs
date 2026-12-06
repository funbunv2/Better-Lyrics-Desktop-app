using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Composer.Desktop;

internal enum DiscordSecondaryLine { Activity, LineCount, SyncProgress, ActivityAndProgress, Artist, Hidden, Album }

internal sealed record DiscordPresenceSettings(string ApplicationId, bool Enabled, bool ShowSongTitle,
    DiscordSecondaryLine SecondaryLine = DiscordSecondaryLine.Activity, bool ShowArtwork = true)
{
    public bool IncludesProgress => SecondaryLine is DiscordSecondaryLine.LineCount or DiscordSecondaryLine.SyncProgress
        or DiscordSecondaryLine.ActivityAndProgress;

    public const string ComposerApplicationId = "1578851522169671800";
    private static readonly DiscordPresenceSettings Defaults = new(ComposerApplicationId, true, true);
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Better Lyrics Composer", "discord-presence.json");

    public static bool IsApplicationId(string? value) =>
        value is { Length: >= 17 and <= 20 } && value.All(char.IsAsciiDigit)
        && ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0;

    public static DiscordPresenceSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return Defaults;
            var settings = JsonSerializer.Deserialize<DiscordPresenceSettings>(File.ReadAllText(FilePath));
            if (settings is not null && IsApplicationId(settings.ApplicationId))
                return Enum.IsDefined(settings.SecondaryLine) ? settings : settings with { SecondaryLine = DiscordSecondaryLine.Activity };
            Trace.TraceWarning("Discord Rich Presence settings contain an invalid application ID.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning("Discord Rich Presence settings could not be read: {0}", error.Message);
        }

        return Defaults with { Enabled = false };
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
