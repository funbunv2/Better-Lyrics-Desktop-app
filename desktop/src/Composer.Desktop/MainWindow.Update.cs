using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;

namespace Composer.Desktop;

public partial class MainWindow
{
    private const string UpdateRepository = "funbunv2/Better-Lyrics-Desktop-app";
    private const long MaximumInstallerBytes = 500L * 1024 * 1024;
    private static readonly HttpClient UpdateHttp = CreateUpdateClient();
    private bool automaticUpdateChecked;
    private string[] updaterColors = ["#1a1a1c", "#28292c", "#ffffff", "#818cf8", "#ffffff"];
    private sealed record ReleaseAsset(Version Version, string Url, string Name, long Size, string Hash,
        bool Beta, string Notes);
    private ReleaseAsset? availableRelease;
    private string? verifiedInstaller;
    private string phase = "idle";
    private string? updateError;
    private long receivedBytes;
    private static readonly Version InstalledVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);

    private void PublishUpdate(bool open = false)
    {
        if (updateWindowClosed || Editor.CoreWebView2 is not { } webView || !IsEditorAddress(webView.Source)) return;
        TaskbarItemInfo ??= new System.Windows.Shell.TaskbarItemInfo();
        TaskbarItemInfo.ProgressState = phase switch
        {
            "downloading" => System.Windows.Shell.TaskbarItemProgressState.Normal,
            "verifying" => System.Windows.Shell.TaskbarItemProgressState.Indeterminate,
            _ => System.Windows.Shell.TaskbarItemProgressState.None,
        };
        TaskbarItemInfo.ProgressValue = availableRelease is { Size: > 0 } asset ? Math.Clamp((double)receivedBytes / asset.Size, 0, 1) : 0;
        webView.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            kind = "desktop-update", phase, open, error = updateError, receivedBytes,
            installed = InstalledVersion.ToString(3), latest = availableRelease?.Version.ToString(),
            beta = availableRelease?.Beta ?? false, betaChannel = desktopPreferences.BetaUpdates,
            notes = availableRelease?.Notes,
            totalBytes = availableRelease?.Size ?? 0,
        }));
    }

    private void OpenUpdater()
    {
        if (activeUpdate is not null) { PublishUpdate(true); return; }
        if (((phase is "idle" or "current") || (phase == "error" && availableRelease is null)) && verifiedInstaller is null)
            _ = CheckForUpdatesAsync(true);
        else PublishUpdate(true);
    }
    private bool updateWindowClosed;
    private string? pendingUpdateInstaller;
    private CancellationTokenSource? activeUpdate;

    private bool ChangeUpdateChannel()
    {
        if (activeUpdate is not null || phase == "installing")
        {
            NotifyEditor("Finish or cancel the current update before changing channels.");
            return false;
        }
        if (verifiedInstaller is { } staged) DeleteUpdate(staged);
        verifiedInstaller = null;
        availableRelease = null;
        receivedBytes = 0;
        updateError = null;
        phase = "idle";
        return true;
    }

    private static HttpClient CreateUpdateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BetterLyricsComposer-Desktop");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private void StartAutomaticUpdateCheck()
    {
        if (automaticUpdateChecked) return;
        automaticUpdateChecked = true;
        if (desktopPreferences.AutoUpdates) _ = CheckForUpdatesAsync(false);
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (activeUpdate is not null || updateWindowClosed) return;
        availableRelease = null;
        receivedBytes = 0;
        updateError = null;
        phase = "checking";
        PublishUpdate(manual);
        using var cancellation = new CancellationTokenSource();
        activeUpdate = cancellation;
        try
        {
            var installed = InstalledVersion;
            var betaChannel = desktopPreferences.BetaUpdates;
            var endpoint = betaChannel ? "releases?per_page=30" : "releases/latest";
            using var response = await UpdateHttp.GetAsync(
                $"https://api.github.com/repos/{UpdateRepository}/{endpoint}", cancellation.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                phase = "current";
                return;
            }
            response.EnsureSuccessStatusCode();
            using var release = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation.Token));
            var current = new Version(installed.Major, installed.Minor, Math.Max(0, installed.Build));
            var candidates = betaChannel ? release.RootElement.EnumerateArray().ToArray() : new[] { release.RootElement };
            var selected = candidates.Select(ReadUpdateVersion)
                .Where(candidate => candidate.Version is not null && (!candidate.Beta || betaChannel))
                .OrderByDescending(candidate => candidate.Version).ThenBy(candidate => candidate.Beta)
                .FirstOrDefault();
            if (selected.Version is not { } latest || latest <= current)
            {
                phase = "current";
                return;
            }

            var root = selected.Release;
            var name = $"BetterLyricsComposer-{latest}-win-x64.msi";
            var expectedUrl = $"https://github.com/{UpdateRepository}/releases/download/{selected.Tag}/{name}";
            var assets = root.GetProperty("assets").EnumerateArray().Where(a =>
                a.GetProperty("name").GetString() == name).ToArray();
            if (assets.Length != 1) throw new InvalidDataException("The release does not contain a unique Windows installer.");
            var asset = assets[0];
            var digest = asset.TryGetProperty("digest", out var hash) ? hash.GetString() : null;
            var size = asset.GetProperty("size").GetInt64();
            if (asset.GetProperty("browser_download_url").GetString() != expectedUrl
                || digest is null || !Regex.IsMatch(digest, @"^sha256:[0-9a-fA-F]{64}$")
                || size <= 0 || size > MaximumInstallerBytes)
                throw new InvalidDataException("The release installer could not be verified.");
            var notes = ReadMessageString(root, "body")?.Trim() ?? "";
            availableRelease = new(latest, expectedUrl, name, size, digest[7..], selected.Beta,
                notes.Length > 8000 ? notes[..8000] : notes);
            phase = "available";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { phase = "idle"; }
        catch (Exception error) when (IsUpdateError(error)) { SetUpdateError(error); }
        finally { activeUpdate = null; PublishUpdate(); }
    }

    private static (JsonElement Release, string Tag, Version? Version, bool Beta) ReadUpdateVersion(JsonElement release)
    {
        var tag = ReadMessageString(release, "tag_name") ?? "";
        var beta = release.GetProperty("prerelease").GetBoolean();
        var match = Regex.Match(tag, beta ? @"^v(\d+\.\d+\.\d+)-beta$" : @"^v(\d+\.\d+\.\d+)$");
        if (release.GetProperty("draft").GetBoolean() || !match.Success
            || !Version.TryParse(match.Groups[1].Value, out var version)) return (release, tag, null, beta);
        return (release, tag, version, beta);
    }

    private static bool IsUpdateError(Exception error) => error is HttpRequestException or IOException or InvalidDataException
        or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException
        or FormatException or OperationCanceledException or CryptographicException;

    private void SetUpdateError(Exception error)
    {
        Trace.TraceWarning("Composer update failed: {0}", error.Message);
        updateError = error is OperationCanceledException ? "The request timed out. Try again." : error.Message;
        phase = "error";
    }

    private async Task DownloadSelectedUpdateAsync()
    {
        if (phase is not ("available" or "error") || availableRelease is not { } release
            || activeUpdate is not null || requestingClose || updateWindowClosed) return;
        using var cancellation = new CancellationTokenSource();
        activeUpdate = cancellation;
        phase = "downloading";
        receivedBytes = 0;
        updateError = null;
        PublishUpdate();
        try
        {
            var path = await DownloadUpdateAsync(release.Url, release.Name, release.Size, release.Hash, cancellation);
            if (updateWindowClosed || cancellation.IsCancellationRequested) { DeleteUpdate(path); phase = "available"; }
            else { verifiedInstaller = path; phase = "ready"; }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { phase = "available"; }
        catch (Exception error) when (IsUpdateError(error)) { SetUpdateError(error); }
        finally { activeUpdate = null; PublishUpdate(); }
    }

    private void InstallSelectedUpdate()
    {
        if (phase != "ready" || verifiedInstaller is null || requestingClose || !editorReady) return;
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "ComposerUpdater.exe")))
        {
            NotifyEditor("The updater is missing. Reinstall Composer from the latest release.");
            return;
        }
        pendingUpdateInstaller = verifiedInstaller;
        verifiedInstaller = null;
        phase = "installing";
        PublishUpdate();
        Close();
    }

    private void KeepUpdateAfterCancelledClose()
    {
        if (pendingUpdateInstaller is null) return;
        verifiedInstaller = pendingUpdateInstaller;
        pendingUpdateInstaller = null;
        phase = "ready";
        PublishUpdate(true);
    }

    private async Task<string> DownloadUpdateAsync(string url, string name, long size, string expectedHash,
        CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        var directory = Path.Combine(Path.GetTempPath(), "BetterLyricsComposer-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        try
        {
            using var downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            downloadTimeout.CancelAfter(TimeSpan.FromMinutes(15));
            var downloadToken = downloadTimeout.Token;
            using var response = await UpdateHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, downloadToken);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length != size)
                throw new InvalidDataException("The installer size does not match the release.");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var input = await response.Content.ReadAsStreamAsync(downloadToken);
            long received = 0;
            var buffer = new byte[128 * 1024];
            var lastRefresh = Stopwatch.StartNew();
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, true))
            {
                int count;
                while ((count = await input.ReadAsync(buffer.AsMemory(), downloadToken)) != 0)
                {
                    received += count;
                    if (received > size) throw new InvalidDataException("The installer exceeds the expected size.");
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), downloadToken);
                    if (lastRefresh.ElapsedMilliseconds >= 100)
                    {
                        receivedBytes = received;
                        PublishUpdate();
                        lastRefresh.Restart();
                        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                    }
                }
                await output.FlushAsync(downloadToken);
            }
            receivedBytes = received;
            phase = "verifying";
            PublishUpdate();
            if (received != size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded installer failed its SHA-256 verification.");
            token.ThrowIfCancellationRequested();
            return path;
        }
        catch
        {
            DeleteUpdate(path);
            throw;
        }
    }

    // Start the independent, temporary updater before closing so a launch failure leaves work accessible.
    private bool StartPreparedUpdater()
    {
        if (pendingUpdateInstaller is not { } path) return true;
        try
        {
            var release = availableRelease ?? throw new InvalidOperationException("Missing release metadata.");
            var helper = Path.Combine(Path.GetDirectoryName(path)!, "ComposerUpdater.exe");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "ComposerUpdater.exe"), helper, true);
            var start = new ProcessStartInfo(helper) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(helper)! };
            using var current = Process.GetCurrentProcess();
            foreach (var arg in new[] { path, Path.Combine(AppContext.BaseDirectory, "BetterLyricsComposer.exe"),
                release.Hash, release.Version.ToString(), current.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                current.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) }.Concat(updaterColors))
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null) throw new InvalidOperationException("The updater did not start.");
            pendingUpdateInstaller = null;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            KeepUpdateAfterCancelledClose();
            NotifyEditor("Could not start the updater. " + error.Message);
            return false;
        }
    }

    private void FinishUpdateOnClose(object? sender, EventArgs e)
    {
        updateWindowClosed = true;
        activeUpdate?.Cancel();
        if (verifiedInstaller is { } staged) DeleteUpdate(staged);
        if (pendingUpdateInstaller is { } pending) DeleteUpdate(pending);
    }

    private static void DeleteUpdate(string path)
    {
        try
        {
            File.Delete(path);
            var directory = Path.GetDirectoryName(path)!;
            File.Delete(Path.Combine(directory, "ComposerUpdater.exe"));
            Directory.Delete(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not clean up update download: {0}", error.Message);
        }
    }
}
