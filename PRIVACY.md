# Privacy policy — Better Lyrics Composer Desktop

**Last updated: December 6, 2026**

This policy covers the unofficial Windows desktop adaptation of Better Lyrics Composer distributed through [this repository](https://github.com/funbunv2/Better-Lyrics-Desktop-app). It does not replace the policies of the upstream web application or independent services used by the desktop application.

## Local data

Composer stores projects, imported audio, lyrics, timing information, song metadata, generated vocal stems, cached AI models, preferences, and other editing state on your device. Its WebView2 profile and desktop preferences are stored under `%LOCALAPPDATA%\Better Lyrics Composer`. Optional recovery copies and files you export are saved locally. Exported files may contain song metadata and other information you enter.

The application processes imported local audio and runs vocal separation, lyric alignment, beat detection and pitch detection on your device. These model-inference features do not require uploading your local audio to a remote inference service. The desktop application's internal HTTP server is bound to loopback and is used for its local editor and native-model interface.

## Network requests and third-party services

Some features use the internet. The receiving services may receive your IP address, request headers, timestamps and other connection information. Their own policies govern their processing and retention.

| Service or feature | Information and purpose |
| --- | --- |
| GitHub | Release checks and installer downloads; network metadata associated with those requests. Automatic update checks can be disabled in desktop settings. [GitHub privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement). |
| AI model and resource hosting | Requests for model files, manifests and related resources used for local processing. The model host receives the requested resource and connection information, not the local audio merely because inference is enabled. |
| Unison / Better Lyrics | Searching, viewing and connecting to Unison may send search terms, song or lyric identifiers, authentication and account information. Publishing or revising lyrics sends the content and metadata you choose to submit; submissions may become public. A session token and account details may be stored locally. [Unison](https://unison.betterlyrics.org). |
| YouTube and audio import providers | If you use online audio import, video identifiers or URLs and any required verification/session information may be sent to YouTube, a configured Cobalt instance, or other applicable import services. [Google privacy policy](https://policies.google.com/privacy). |
| Music metadata and artwork providers | MusicBrainz, Cover Art Archive, YouTube, Unison and other applicable metadata services may receive song, artist, album or video identifiers to find matching metadata and artwork. [MusicBrainz privacy policy](https://metabrainz.org/privacy). |
| Discord Rich Presence | When enabled, the application communicates with the local Discord client. Depending on your settings, activity, song title, artist, album, public artwork and progress may be displayed or shared through Discord. Review Settings → Discord to disable presence or individual fields. [Discord privacy policy](https://discord.com/privacy). |
| Google Analytics | The bundled upstream editor contains a Google Analytics 4 integration in its page-head component. Pages that load this integration may send page or usage events, browser/device information and connection metadata to Google. [Google privacy policy](https://policies.google.com/privacy). |
| Microsoft WebView2 | The application uses Microsoft's WebView2 runtime, which may make its own service, update or diagnostic requests independently of Composer. [Microsoft privacy statement](https://privacy.microsoft.com/privacystatement). |

Third-party integrations and availability can differ between builds, configuration and features used. Following external links opens services outside the control of this project.

## Use, sharing and retention

The desktop project uses local information to provide editing, playback, recovery, export and configured integrations. It does not operate a separate central account or project-storage service for ordinary local editing. This policy does not promise that third-party services do not log requests or retain submitted information.

Native model profiling may store a bounded local diagnostic log containing stage timings and GPU memory budget/usage, without audio or lyric contents. It is not uploaded by this feature.

Local information generally remains on your device until deleted, cleared through the application, or removed manually. Uninstalling the application may not remove the user profile, cached files, exported files or backups. Third-party retention and deletion are governed by the applicable service. Information you voluntarily post in public GitHub issues or submit to public lyric databases may be visible to others.

## Your choices

- Use local audio and local editing without connecting an online account.
- Control Discord Rich Presence and automatic update checks in settings.
- Sign out of Unison and manage or request removal of online submissions through that service.
- Delete projects, recovery copies, cached data and exported files you no longer want. Back up important projects before clearing the entire application profile.
- Avoid including credentials, private lyrics, personal data or unpublished audio in public bug reports.

## Questions and changes

For questions about this desktop build's privacy practices, contact the maintainer through the [repository](https://github.com/funbunv2/Better-Lyrics-Desktop-app). Do not post sensitive personal information publicly. Requests regarding data held by independent services should be directed to the applicable service.

This policy may be updated as the application and its integrations change. The current version and its revision history are available in this repository.
