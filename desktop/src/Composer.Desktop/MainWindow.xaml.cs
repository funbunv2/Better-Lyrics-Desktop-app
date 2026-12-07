using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Microsoft.AspNetCore.Builder;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Composer.Desktop;

public partial class MainWindow : Window
{
    private readonly Queue<string[]> fileLaunches = new();
    private bool editorReady;
    private bool allowClose;
    private bool requestingClose;
    private string? closeRequestId;
    private TaskCompletionSource<bool>? closeResult;
    private WebApplication? localServer;

    public MainWindow()
    {
        InitializeComponent();
        RestoreDesktopWindow();
        SourceInitialized += AddDiscordMenuItem;
        StateChanged += (_, _) =>
        {
            FitEditorToWorkArea();
            SendWindowState();
            MinimizeToTray();
        };
        LocationChanged += (_, _) => FitEditorToWorkArea();
        DpiChanged += (_, _) => FitEditorToWorkArea();
        ClientArea.SizeChanged += (_, _) => FitEditorToWorkArea();
        Loaded += InitializeEditor;
        Closing += PrepareToClose;
        Closed += SaveDesktopWindow;
        Closed += DisposeEditor;
        Closed += FinishUpdateOnClose;
        Closed += DisposeDesktopWindows;
    }

    private async void InitializeEditor(object sender, RoutedEventArgs e)
    {
        Loaded -= InitializeEditor;

        try
        {
            var appDirectory = AppContext.BaseDirectory;
            var webDirectory = Path.Combine(appDirectory, "web");
            if (!File.Exists(Path.Combine(webDirectory, "index.html")))
                throw new FileNotFoundException("The bundled Composer editor is missing. Rebuild or reinstall the app.");

            localServer = await new LocalWebContent(webDirectory).StartAsync();

            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Better Lyrics Composer", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: data,
                options: new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--unlimited-storage" });
            if (!IsLoaded) return;
            await Editor.EnsureCoreWebView2Async(environment);
            if (!IsLoaded) return;

            var webView = Editor.CoreWebView2;
            webView.Settings.AreHostObjectsAllowed = false;
            webView.Settings.AreBrowserAcceleratorKeysEnabled = false;
            webView.Settings.IsStatusBarEnabled = false;
            webView.Settings.IsZoomControlEnabled = false;
            webView.Settings.IsPinchZoomEnabled = false;
            Editor.ZoomFactor = 1;
            webView.AddWebResourceRequestedFilter(PreferenceSnapshotUrl, CoreWebView2WebResourceContext.XmlHttpRequest);
            webView.WebResourceRequested += ReadPreferenceSnapshot;
            webView.Settings.IsBuiltInErrorPageEnabled = false;
            webView.Settings.IsNonClientRegionSupportEnabled = true;
#if !DEBUG
            webView.Settings.AreDevToolsEnabled = false;
#endif
            webView.NavigationStarting += Navigate;
            webView.ContextMenuRequested += FilterEditorContextMenu;
            webView.SourceChanged += (_, args) =>
            {
                if (!args.IsNewDocument) return;
                editorReady = false;
                discordPresence.Update(new DiscordActivity());
            };
            webView.NewWindowRequested += OpenNewWindow;
            webView.WebMessageReceived += ReceiveMessage;
            webView.DownloadStarting += SaveDownload;
            webView.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    Warn($"Composer could not load its bundled editor ({args.WebErrorStatus}).");
            };
            var launchScript = await File.ReadAllTextAsync(Path.Combine(appDirectory, "DesktopLaunch.js"));
            await webView.AddScriptToExecuteOnDocumentCreatedAsync(launchScript);
            webView.Navigate(LocalWebContent.EditorUri.AbsoluteUri);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            Warn("Install the Microsoft Edge WebView2 Evergreen Runtime, then open Composer again.");
            Close();
        }
        catch (Exception error) when (error is IOException or COMException or InvalidOperationException)
        {
            if (!IsLoaded) return;
            Warn(error.Message);
            Close();
        }
    }

    private static void FilterEditorContextMenu(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        // Keep text-editing commands and Composer's own menus. Drop browser page and link commands.
        var items = e.MenuItems;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].Name is not ("cut" or "copy" or "paste" or "pasteAsPlainText" or "selectAll" or "undo" or "redo" or "spellCheck"))
                items.RemoveAt(i);
        }
        e.Handled = items.Count == 0;
    }

    private async void DisposeEditor(object? sender, EventArgs e)
    {
        discordPresence.Dispose();
        Editor.Dispose();
        if (localServer is not null) await localServer.DisposeAsync();
    }

    public void OpenFiles(string[] paths, bool activate = false)
    {
        if (activate)
        {
            if (!IsVisible) RestoreFromTray();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        }

        if (paths.Length == 0) return;
        var files = paths.Where(path => Path.IsPathFullyQualified(path) && File.Exists(path)).ToArray();
        if (files.Length == 0)
        {
            Warn("Composer couldn't find the selected file.");
            return;
        }

        fileLaunches.Enqueue(files);
        SendPendingFiles();
    }

    private void SendPendingFiles()
    {
        if (!editorReady || Editor.CoreWebView2 is not { } webView || !IsEditorAddress(webView.Source)) return;

        while (fileLaunches.TryDequeue(out var paths))
        {
            try
            {
                var handles = paths.Select(path => (object)webView.Environment.CreateWebFileSystemFileHandle(
                    path, CoreWebView2FileSystemHandlePermission.ReadOnly)).ToList();
                webView.PostWebMessageAsJson("{\"kind\":\"open-files\"}", handles);
            }
            catch (Exception error) when (error is COMException or ArgumentException)
            {
                Trace.TraceWarning("Could not pass files to Composer: {0}", error.Message);
                Warn("Composer couldn't open the selected files.");
            }
        }
    }

    private void ReceiveMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsEditorAddress(e.Source)) return;
        using var message = JsonDocument.Parse(e.WebMessageAsJson);
        var body = message.RootElement;
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("kind", out var kind)
            || kind.ValueKind != JsonValueKind.String) return;

        switch (kind.GetString())
        {
            case "ready":
                editorReady = true;
                discordPresence.Start();
                SendPresencePreferences();
                SendDesktopSettings();
                SendPendingFiles();
                StartAutomaticUpdateCheck();
                break;
            case "presence-state":
                discordPresence.Update(new DiscordActivity(ReadMessageString(body, "area"), ReadMessageString(body, "title"),
                    ReadMessageString(body, "artist"), ReadMessageCount(body, "lineCount"), ReadMessageCount(body, "syncedLines"),
                    ReadMessageString(body, "artwork"), ReadMessageString(body, "album")));
                break;
            case "window-controls-ready":
                SendWindowState();
                break;
            case "separation-status":
                separationBusy = body.TryGetProperty("busy", out var busy) && busy.ValueKind == JsonValueKind.True;
                separationPercent = ReadMessageCount(body, "percent");
                UpdateTrayStatus();
                break;
            case "window-command":
                var command = ReadMessageString(body, "command");
                Dispatcher.InvokeAsync(() => RunWindowCommand(command));
                break;
            case "desktop-disk":
                var diskId = ReadMessageString(body, "id");
                Dispatcher.InvokeAsync(() => SendDiskCapacity(diskId));
                break;
            case "discord-settings":
                var discordRequest = body.Clone();
                Dispatcher.InvokeAsync(() => { _ = RunDiscordSettingsAsync(discordRequest); });
                break;
            case "editor-preference":
                SaveEditorPreference(ReadMessageString(body, "key"), ReadMessageString(body, "value"));
                break;
            case "project-recovery":
                SaveRecoveryCopy(body);
                break;
            case "desktop-palette":
                ApplyDesktopPalette(body, persist: true);
                break;
            case "desktop-settings":
                var settingsCommand = ReadMessageString(body, "command");
                if (settingsCommand == "update-install") ApplyDesktopPalette(body, persist: false);
                var settingsValue = body.TryGetProperty("value", out var toggle) && toggle.ValueKind == JsonValueKind.True;
                Dispatcher.InvokeAsync(() => RunDesktopSettingsCommand(settingsCommand, settingsValue));
                break;
            case "open-dialog":
                Dispatcher.InvokeAsync(ShowOpenDialog);
                break;
            case "close-result" when body.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                                     && id.GetString() == closeRequestId && body.TryGetProperty("saved", out var saved):
                closeResult?.TrySetResult(saved.ValueKind == JsonValueKind.True);
                break;
        }
    }

    private void ShowOpenDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open in Composer",
            Filter = "Composer files|*.composer;*.json;*.ttml;*.lrc;*.srt;*.qrc;*.xml;*.txt;*.mp3;*.wav;*.m4a;*.ogg;*.flac|All files|*.*",
        };
        if (dialog.ShowDialog(this) == true) OpenFiles(dialog.FileNames);
    }

    private void Navigate(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (IsEditorAddress(e.Uri)) return;
        e.Cancel = true;
        if (e.IsUserInitiated) OpenExternal(e.Uri);
    }

    private void OpenNewWindow(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!e.IsUserInitiated) return;
        if (IsLyricsPopoutAddress(e.Uri) && e.Name == "composer-lyrics-preview")
        {
            _ = OpenLyricsPopoutAsync(e);
            return;
        }
        if (IsEditorAddress(e.Uri)) Editor.CoreWebView2.Navigate(e.Uri);
        else OpenExternal(e.Uri);
    }

    private void OpenExternal(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "mailto"))
            return;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception error)
        {
            Trace.TraceWarning("Could not open the external link: {0}", error.Message);
            Warn("Windows couldn't open the link in your browser.");
        }
    }

    private void SaveDownload(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var deferral = e.GetDeferral();
        e.Handled = true;
        Dispatcher.InvokeAsync(() =>
        {
            using (deferral)
            {
                var dialog = new SaveFileDialog
                {
                    Title = "Save Composer export",
                    FileName = Path.GetFileName(e.ResultFilePath),
                    OverwritePrompt = true,
                    InitialDirectory = Directory.Exists(desktopPreferences.ExportFolder) ? desktopPreferences.ExportFolder : string.Empty,
                };
                if (dialog.ShowDialog(this) == true) e.ResultFilePath = dialog.FileName;
                else e.Cancel = true;
            }
        });
    }

    private async void PrepareToClose(object? sender, CancelEventArgs e)
    {
        if (allowClose || !editorReady) return;
        e.Cancel = true;
        if (requestingClose) return;
        requestingClose = true;
        closeRequestId = Guid.NewGuid().ToString("N");
        closeResult = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = false;
        try
        {
            Editor.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "prepare-close", id = closeRequestId }));
            saved = await closeResult.Task.WaitAsync(TimeSpan.FromSeconds(12));
        }
        catch (Exception error) when (error is TimeoutException or COMException or InvalidOperationException)
        {
            Trace.TraceWarning("Composer could not confirm autosave: {0}", error.Message);
        }
        finally
        {
            closeRequestId = null;
            closeResult = null;
            requestingClose = false;
        }

        if (!saved && pendingUpdateInstaller is not null)
        {
            KeepUpdateAfterCancelledClose();
            NotifyEditor("The update is ready. Composer could not confirm your project was saved. Save your work and try installing again.");
            return;
        }

        if (!saved && MessageBox.Show(this, "Composer couldn't confirm that your changes were saved. Close anyway?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        requestingClose = true;
        if (!StartPreparedUpdater())
        {
            requestingClose = false;
            return;
        }
        await discordPresence.StopAsync();
        allowClose = true;
        Close();
    }

    private static bool IsEditorAddress(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && LocalWebContent.IsEditor(uri);

    private void Warn(string message)
    {
        if (editorReady && Editor.CoreWebView2 is { } view && IsEditorAddress(view.Source)) NotifyEditor(message);
        else MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
