# Better Lyrics Desktop app

This desktop build runs [Better Lyrics Composer](https://github.com/better-lyrics/composer) in a C# .NET 10 WPF window. It bundles the upstream React editor, fonts, and ONNX Runtime Web. A single WebView2 control renders the editor and its separate Timeline preview frame. The desktop app serves these files through an in-process Kestrel server bound to loopback. Local editing, playback, preview, and export work offline.

[Privacy policy](../PRIVACY.md)

## Install and open files

Download the MSI from [GitHub Releases](https://github.com/funbunv2/Better-Lyrics-Desktop-app/releases/latest) and open **Better Lyrics Composer** from Start. Use **Ctrl+O**, drop files on the editor, or select **Open with → Better Lyrics Composer** for a `.composer` file in Explorer. Explorer opens files in the existing window. The desktop profile and autosaves are stored under `%LOCALAPPDATA%\Better Lyrics Composer\WebView2`. To move projects from the website, export a Composer backup there and import it in the desktop app.

Windows needs the [Microsoft Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/#download). Microsoft offers the **Evergreen Standalone Installer** for offline installation. The MSI includes the .NET desktop and web hosting runtimes.

The standalone **Setup.exe** installs from its bundled, verified MSI. When Composer is already installed, Setup offers **Update**, **Repair**, or **Uninstall**. Repair and uninstall use the installed Windows Installer registration and keep projects and preferences in your Windows profile. New installations through Setup default to `%LOCALAPPDATA%\Programs\Better Lyrics Composer`. Updates keep the existing installation folder.

## Discord Rich Presence

With Discord desktop open, Discord shows **Playing Better Lyrics Composer** and the elapsed session time. Composer shares the current song title and available artwork by default. Open **Settings → Discord** to control sharing and choose the extra line. It can show the current activity, lyric line count, sync progress, activity and progress, artist, or album name. It can also be hidden.

With song and artwork sharing enabled, Composer uses the public Unison cover for a linked song when available, with MusicBrainz and YouTube artwork as fallbacks. Local-only cover images stay in Composer. The Composer icon fills in when artwork is unavailable. [Discord Rich Presence docs](https://github.com/discord/discord-api-docs/blob/main/developers/discord-social-sdk/development-guides/setting-rich-presence.mdx) · [MusicBrainz cover art](https://musicbrainz.org/doc/Cover_Art_Archive/API)

## Build from Visual Studio

Use Visual Studio with the **.NET desktop development** workload and .NET 10 SDK, plus Git, PowerShell 7.4+, Node 24 and Corepack on `PATH`. Open `BetterLyricsComposer.sln`, select `Composer.Desktop` as the startup project, and press F5. The first build fetches the pinned upstream commit and installs its lockfile with its own pnpm version. Later builds reuse the compiled editor when the pin and build inputs match.

The solution also builds the pinned [DiscordRichPresence source revision](https://github.com/Lachee/discord-rpc-csharp/tree/933f22ff9b2417be04a7c71eca2de66ebd6d4ef7), which provides the local Discord connection.

```powershell
dotnet build BetterLyricsComposer.sln
pwsh -NoProfile -File scripts/Build-Installer.ps1 -Version 1.0.0
```

Run the commands from the `desktop` directory in the GitHub fork. The installer script uses a pinned WiX compiler in the build cache and also produces a runnable app folder at `artifacts/win-x64-1.0.0`.

## Desktop settings

Open Composer's Settings → General to find Windows desktop controls. Check for updates, toggle startup checks, remember window size and position, open the local data folder, or choose a default folder for native export and backup Save dialogs. These preferences are stored locally in `desktop-settings.json`. The existing WebView2 project database remains in its original profile; changing the export folder does not move projects. Discord Rich Presence has its own themed settings page. Save & Storage reports available space on the local profile's drive and does not apply Composer's optional storage cap. WebView2 is requested to use unlimited origin storage; actual behavior depends on the runtime. Smart cleanup remains available for low disk space or storage errors.

## App updates

Composer checks GitHub Releases once at startup after the editor is ready. To check manually, open the Windows system menu with **Alt+Space → Check for updates…**. Stable releases with a higher version number are offered for installation. The updater downloads the Windows MSI, checks its expected size and GitHub-provided SHA-256 digest, and asks before closing Composer through its existing autosave process. Windows Installer performs the upgrade; reopen Composer after it finishes. Local project data is retained by the existing per-user upgrade mechanism. Preview Actions artifacts are never offered as updates.

## Automatic Windows builds

The **Desktop Windows Beta** workflow packages the setup wizard, MSI, and matching Composer source ZIP. Successful pushes to `main` normally publish a beta release. A commit message containing `[snapshot]` builds the packages without publishing them. To build a snapshot manually, run the workflow from `main` with **Publish the build as a GitHub beta release** unchecked. Download snapshot installers from the completed run's **Artifacts** section.

The workflow automatically selects the next patch version above existing version tags, using the version in `src/Composer.Desktop/Composer.Desktop.csproj` as a minimum. For example, `v1.0.0` is followed by `v1.0.1`, then `v1.0.2`. To start a new minor or major version, raise the project version before pushing. No manual tag is required. GitHub serializes release workflows; if several pushes arrive while a build is running, it may replace an older queued run with the newest one. Existing releases and tags are never overwritten.

## Update Composer

```powershell
pwsh -NoProfile -File scripts/Update-Composer.ps1
dotnet build BetterLyricsComposer.sln
```

`Update-Composer.ps1` resolves upstream HEAD and builds it before changing `upstream/composer.json`. Use `-Ref` to select a branch, tag, or full commit ID. Use `-Verify` to run upstream’s duplication, unit, and browser checks before advancing the pin. To prepare the upstream Chromium browser, run `corepack pnpm exec playwright install chromium` in `.cache/composer` after the first build.

`upstream/desktop.patch` contains the web-side changes for local fonts, ONNX assets, Discord activity, the desktop header, and the Windows close/autosave handshake. If an upstream change conflicts with the patch, the update stops with the old pin intact. Rebase that patch against the new upstream source, then rerun the update. Rebuild the MSI with a higher `-Version` to install it as an upgrade.

## Online features

- **YouTube import** uses the upstream [Composer Bridge](https://github.com/better-lyrics/composer-bridge) or a Cobalt instance configured in Composer’s settings. Bridge recognizes the app’s `http://localhost:4173` origin in its default allowed origins. The website’s hosted Cobalt instance rejects this origin. For a custom Cobalt build, `Build-Web.ps1` accepts the existing `VITE_COBALT_API_URL` and `VITE_TURNSTILE_SITEKEY` settings through environment variables.
- **Unison** uses the upstream service and its identity-file sign-in under **Other ways to connect**. The published Better Lyrics browser extension authorizes sign-in from specific website origins and uses the browser’s own profile. On Windows, use the identity file for the same Unison account. Keep the identity file private.
- **Translation, metadata lookup, and model downloads** use upstream services. Vocal separation and auto-alignment use Composer’s model host by default and retain Composer’s model cache. `VITE_VOCAL_MODEL_BASE_URL`, `VITE_ALIGNMENT_MODEL_MANIFEST_URL`, and `VITE_UNISON_API_URL` can override the build defaults.

Composer uses `localhost:4173` for the editor and `127.0.0.1:4173` for the Timeline preview. Keep port 4173 available when starting the desktop app. These addresses keep the current upstream service compatibility and separate the preview’s rendering from the editor.

## Source and licenses

[Upstream Composer’s AGPL-3.0 license](https://github.com/better-lyrics/composer/blob/master/LICENSE) applies to the bundled editor. The pinned commit, desktop patch, and build scripts identify the corresponding Composer source for the installer. Distribute that source with redistributed binaries under the license terms. The installed `web` folder contains the upstream license and notices for the locally packaged fonts and ONNX Runtime. The installer also includes the [DiscordRichPresence MIT license](https://github.com/Lachee/discord-rpc-csharp/blob/master/LICENSE).

## GPU processing

The desktop build uses WebView2's WebGPU backend for accelerated AI models, with the upstream CPU fallback for supported models. RoFormer keeps tensors on the GPU between graph stages, waits before recycling buffers, uses exact-size buffer caching, and releases idle model sessions after 90 seconds. Model downloads remain cached on disk. Windows graphics preferences and the WebView2 runtime determine adapter availability; actual performance depends on hardware and drivers.
