using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Composer.Desktop;

public partial class MainWindow
{
    private const string UpdateRepository = "funbunv2/Better-Lyrics-Desktop-app";
    private const long MaximumInstallerBytes = 500L * 1024 * 1024;
    private static readonly HttpClient UpdateHttp = CreateUpdateClient();
    private bool automaticUpdateChecked;
    private bool checkingUpdate;
    private bool updateWindowClosed;
    private string? pendingUpdateInstaller;
    private CancellationTokenSource? activeUpdate;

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
        if (checkingUpdate || pendingUpdateInstaller is not null || updateWindowClosed) return;
        checkingUpdate = true;
        using var cancellation = new CancellationTokenSource();
        activeUpdate = cancellation;
        string? downloaded = null;
        try
        {
            var installed = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
            using var response = await UpdateHttp.GetAsync(
                $"https://api.github.com/repos/{UpdateRepository}/releases/latest", cancellation.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                if (manual && !updateWindowClosed) MessageBox.Show(this, "No published updates are available.", Title);
                return;
            }
            response.EnsureSuccessStatusCode();
            using var release = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation.Token));
            var root = release.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()
                || !Regex.IsMatch(tag, @"^v\d+\.\d+\.\d+$")
                || !Version.TryParse(tag[1..], out var latest))
                throw new InvalidDataException("The latest release has an unsupported version.");
            var current = new Version(installed.Major, installed.Minor, Math.Max(0, installed.Build));
            if (latest <= current)
            {
                if (manual && !updateWindowClosed)
                    MessageBox.Show(this, $"You're up to date (version {current}).", Title);
                return;
            }

            var name = $"BetterLyricsComposer-{latest}-win-x64.msi";
            var expectedUrl = $"https://github.com/{UpdateRepository}/releases/download/{tag}/{name}";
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
            if (updateWindowClosed || requestingClose) return;
            if (MessageBox.Show(this, $"Version {latest} is available. You're running {current}.\n\nDownload and install the update? Composer will save your work before closing.",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            downloaded = await DownloadUpdateAsync(expectedUrl, name, size, digest[7..], cancellation);
            if (updateWindowClosed || cancellation.IsCancellationRequested) return;
            if (requestingClose) return;
            if (MessageBox.Show(this, $"Version {latest} is ready to install. Close Composer and open Windows Installer now?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes) return;
            pendingUpdateInstaller = downloaded;
            downloaded = null;
            Close();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OperationCanceledException
            or CryptographicException)
        {
            Trace.TraceWarning("Composer update failed: {0}", error.Message);
            if (!updateWindowClosed && (manual || downloaded is not null || updateDownloadStarted))
                Warn("Composer couldn't complete the update. " + error.Message);
        }
        finally
        {
            if (downloaded is not null) DeleteUpdate(downloaded);
            activeUpdate = null;
            checkingUpdate = false;
            updateDownloadStarted = false;
        }
    }

    private bool updateDownloadStarted;

    private async Task<string> DownloadUpdateAsync(string url, string name, long size, string expectedHash,
        CancellationTokenSource cancellation)
    {
        updateDownloadStarted = true;
        var token = cancellation.Token;
        var directory = Path.Combine(Path.GetTempPath(), "BetterLyricsComposer-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 12, Margin = new Thickness(0, 12, 0, 12) };
        var status = new TextBlock { Text = "Connecting to GitHub…" };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(14, 5, 14, 5), HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(status);
        panel.Children.Add(progress);
        panel.Children.Add(cancel);
        var dialog = new Window
        {
            Owner = this, Title = "Downloading Composer update", Width = 400, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, Content = panel,
        };
        bool finished = false;
        cancel.Click += (_, _) => cancellation.Cancel();
        dialog.Closing += (_, _) => { if (!finished) cancellation.Cancel(); };
        dialog.Show();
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
                        progress.Value = 100.0 * received / size;
                        status.Text = $"Downloading… {progress.Value:0}%";
                        lastRefresh.Restart();
                        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                    }
                }
                await output.FlushAsync(downloadToken);
            }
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
        finally
        {
            finished = true;
            if (dialog.IsLoaded) dialog.Close();
        }
    }

    private void CancelPendingUpdate()
    {
        if (pendingUpdateInstaller is not { } path) return;
        pendingUpdateInstaller = null;
        DeleteUpdate(path);
    }

    private void FinishUpdateOnClose(object? sender, EventArgs e)
    {
        updateWindowClosed = true;
        activeUpdate?.Cancel();
        if (pendingUpdateInstaller is not { } path) return;
        pendingUpdateInstaller = null;
        try
        {
            var installer = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
            {
                UseShellExecute = false,
            };
            installer.ArgumentList.Add("/i");
            installer.ArgumentList.Add(path);
            using var process = Process.Start(installer);
            if (process is null) throw new InvalidOperationException("Windows Installer did not start.");
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show("Windows Installer could not start. Download the update from GitHub Releases. " + error.Message,
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            DeleteUpdate(path);
        }
    }

    private static void DeleteUpdate(string path)
    {
        try
        {
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not clean up update download: {0}", error.Message);
        }
    }
}
