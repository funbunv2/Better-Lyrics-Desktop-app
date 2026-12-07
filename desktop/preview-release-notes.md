# WebView2 GPU and setup beta

- Removed experimental native DirectML inference, the native acceleration toggle and build-time model partition downloads.
- GPU models use WebView2 WebGPU again. Smaller DSP queues, exact-size GPU buffer caching, synchronized tensor disposal and idle GPU model cleanup reduce memory pressure. Cached model downloads remain on disk.
- Preserved the detached audio buffer fix, smoother RoFormer chunk blending and the optional original versus smooth WebGPU vocal comparison.
- Kept the themed standalone setup wizard with install folder, shortcut and launch options. Existing installations keep their current folder when upgrading.

Download the **Setup.exe** for the setup wizard, or use the MSI. This is a beta, not the latest stable release.
# Desktop editor and Windows improvements

- Pop the lyrics preview into its own draggable window or use Karaoke mode in the editor.
- Review timing warnings in Export and filter the lyric editor by singer or backing vocals.
- Organize projects with folders, tags and pins. Try the built-in practice project from the library or Windows desktop settings.
- Choose compact spacing, share theme files, and use the active palette in Setup and the updater.
- Opt into beta updates, see release notes, or keep background jobs accessible from the notification area.
- Discord settings include privacy presets and a sharing preview. Unison asks for a final submission review.
- RoFormer uses less intermediate audio memory and can switch to conservative GPU buffer handling after a memory failure.
