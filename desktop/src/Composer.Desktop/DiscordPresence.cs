using System.Diagnostics;
using System.Text;
using System.Windows.Threading;
using DiscordRPC;

namespace Composer.Desktop;

internal sealed record DiscordActivity(string? Area = null, string? Title = null, string? Artist = null,
    int? LineCount = null, int? SyncedLines = null, string? Artwork = null, string? Album = null);

internal sealed class DiscordPresence : IDisposable
{
    private const string ComposerName = "Better Lyrics Composer";
    private const string ComposerArtwork = "https://composer.betterlyrics.org/icons/icon-512.png";
    private static readonly TimeSpan SongUpdateInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ProgressUpdateInterval = TimeSpan.FromSeconds(4);
    private readonly Timestamps started = Timestamps.Now;
    private readonly DispatcherTimer publishTimer = new(DispatcherPriority.Background);
    private DiscordRpcClient? client;
    private Task disconnecting = Task.CompletedTask;
    private bool ready;
    private DiscordActivity activity = new();
    private (string? Details, string? State, string Image, string ImageText)? lastPublished;
    private long lastPublishedAt;

    public DiscordPresence() => publishTimer.Tick += (_, _) => Publish();

    public DiscordPresenceSettings Settings { get; private set; } = DiscordPresenceSettings.Load();

    public async Task ConfigureAsync(DiscordPresenceSettings settings)
    {
        var restartConnection = !settings.Enabled || settings.ApplicationId != Settings.ApplicationId;
        Settings = settings;
        if (!settings.ShowSongTitle || !settings.Enabled)
            activity = activity with { Title = null, Artist = null, Artwork = null, Album = null };
        else
            activity = Sanitize(activity);
        if (restartConnection) await StopAsync();
        await disconnecting;
        if (Settings != settings) return;
        Start();
        Publish();
    }

    public void Start()
    {
        if (!Settings.Enabled || client is not null || !disconnecting.IsCompleted) return;

        var connection = new DiscordRpcClient(Settings.ApplicationId);
        void SetReady(bool connected) => publishTimer.Dispatcher.InvokeAsync(() =>
        {
            if (client != connection) return;
            ready = connected;
            if (ready) Publish(force: true);
        });

        connection.OnReady += (_, _) => SetReady(true);
        connection.OnClose += (_, _) => SetReady(false);
        connection.OnConnectionFailed += (_, _) => SetReady(false);
        connection.OnError += (_, error) => Trace.TraceWarning("Discord Rich Presence: {0}", error.Message);
        if (!connection.Initialize())
        {
            connection.Dispose();
            return;
        }
        client = connection;
    }

    public void Update(DiscordActivity next)
    {
        if (!Settings.Enabled) return;
        next = Sanitize(next);
        if (activity == next) return;
        var progressOnly = activity == next with { LineCount = activity.LineCount, SyncedLines = activity.SyncedLines };
        activity = next;
        if (!ready || (progressOnly && publishTimer.IsEnabled)) return;

        var interval = progressOnly ? ProgressUpdateInterval : SongUpdateInterval;
        var remaining = interval - Stopwatch.GetElapsedTime(lastPublishedAt);
        if (remaining <= TimeSpan.Zero)
        {
            Publish();
            return;
        }

        publishTimer.Stop();
        publishTimer.Interval = remaining;
        publishTimer.Start();
    }

    private DiscordActivity Sanitize(DiscordActivity next) => next with
    {
        Title = Settings.ShowSongTitle ? CleanText(next.Title) : null,
        Artist = Settings.ShowSongTitle && Settings.SecondaryLine == DiscordSecondaryLine.Artist ? CleanText(next.Artist) : null,
        Artwork = Settings.ShowSongTitle && Settings.ShowArtwork ? PublicArtwork(next.Artwork) : null,
        Album = Settings.ShowSongTitle && (Settings.ShowArtwork || Settings.SecondaryLine == DiscordSecondaryLine.Album)
            ? CleanText(next.Album) : null,
    };

    private string? SecondaryLine()
    {
        var area = activity.Area switch
        {
            "library" => "Browsing projects",
            "import" => "Importing audio",
            "edit" => "Editing lyrics",
            "languages" => "Working on translations",
            "sync" => "Syncing lyrics",
            "timeline" => "Editing the timeline",
            "preview" => "Previewing lyrics",
            "export" => "Exporting lyrics",
            "unison" => "Browsing Unison",
            _ => "Working in Composer",
        };
        var progress = activity.LineCount is > 0 and var total
            ? $"{Math.Clamp(activity.SyncedLines ?? 0, 0, total)}/{total} lines synced"
            : "No lyrics yet";
        return Settings.SecondaryLine switch
        {
            DiscordSecondaryLine.Hidden => null,
            DiscordSecondaryLine.LineCount when activity.LineCount is int count => $"{count} lyric {(count == 1 ? "line" : "lines")}",
            DiscordSecondaryLine.SyncProgress when activity.LineCount is not null => progress,
            DiscordSecondaryLine.ActivityAndProgress when activity.LineCount is not null => $"{area} · {progress}",
            DiscordSecondaryLine.Artist when Settings.ShowSongTitle => activity.Artist ?? area,
            DiscordSecondaryLine.Album when Settings.ShowSongTitle => activity.Album ?? area,
            _ => area,
        };
    }

    private void Publish(bool force = false)
    {
        publishTimer.Stop();
        if (!ready || client is not { } connection) return;

        var cover = activity.Title is not null ? activity.Artwork : null;
        var imageText = cover is null ? ComposerName : activity.Album ?? "Track artwork";
        var action = activity.Area switch
        {
            "edit" or "timeline" => "Editing",
            "languages" => "Translating",
            "sync" => "Syncing",
            "preview" => "Previewing",
            "export" => "Exporting",
            _ => null,
        };
        var details = action is not null && activity.Title is { } title ? CleanText($"{action} {title}") : activity.Title;
        var fields = (Details: details, State: SecondaryLine(), Image: cover ?? ComposerArtwork, ImageText: imageText);
        if (!force && lastPublished == fields) return;

        // Discord may rewrite returned fields, including external artwork URLs. Compare our own payloads.
        connection.SkipIdenticalPresence = false;
        try
        {
            connection.SetPresence(new RichPresence
            {
                Type = ActivityType.Playing,
                StatusDisplay = StatusDisplayType.Name,
                Name = ComposerName,
                Details = fields.Details,
                State = fields.State,
                Assets = new Assets { LargeImageKey = fields.Image, LargeImageText = fields.ImageText },
                Timestamps = started,
            });
            lastPublished = fields;
            lastPublishedAt = Stopwatch.GetTimestamp();
        }
        finally { connection.SkipIdenticalPresence = true; }
    }

    private static string? PublicArtwork(string? value) =>
        value is not null && Encoding.UTF8.GetByteCount(value) <= 256 && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && (uri.Host is "coverartarchive.org" or "i.ytimg.com"
            || uri.Host == "unison.betterlyrics.org" && uri.AbsolutePath == "/artwork/image") ? value : null;

    private static string? CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var display = new StringBuilder();
        var length = 0;
        foreach (var rune in value.Trim().EnumerateRunes())
        {
            if (Rune.IsControl(rune)) continue;
            if (length + rune.Utf8SequenceLength > 128) break;
            display.Append(rune.ToString());
            length += rune.Utf8SequenceLength;
        }
        var title = display.ToString().Trim();
        return title.Length == 0 ? null : title;
    }

    public Task StopAsync()
    {
        publishTimer.Stop();
        if (client is not { } connection) return disconnecting;
        client = null;
        ready = false;
        disconnecting = ClearAndDisconnectAsync(connection);
        return disconnecting;
    }

    private static async Task ClearAndDisconnectAsync(DiscordRpcClient connection)
    {
        try
        {
            if (connection.CurrentUser is null) return;

            var cleared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.OnPresenceUpdate += (_, message) =>
            {
                if (message.Presence is null) cleared.TrySetResult();
            };
            connection.SkipIdenticalPresence = false;
            connection.ClearPresence();
            // The pipe worker can exit before sending its queued clear when disposed immediately.
            // Allow time for the pipe worker to process the acknowledgment.
            await cleared.Task.WaitAsync(TimeSpan.FromMilliseconds(2500)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Trace.TraceInformation("Discord did not acknowledge the activity clear before disconnecting.");
        }
        finally
        {
            connection.Dispose();
        }
    }

    public void Dispose() => _ = StopAsync();
}
