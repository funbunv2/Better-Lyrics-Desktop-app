# WebView2 GPU and setup beta

- Removed experimental native DirectML inference, the native acceleration toggle and build-time model partition downloads.
- GPU models use WebView2 WebGPU again. Smaller DSP queues, exact-size GPU buffer caching, synchronized tensor disposal and idle GPU model cleanup reduce memory pressure. Cached model downloads remain on disk.
- Preserved the detached audio buffer fix, smoother RoFormer chunk blending and the optional original versus smooth WebGPU vocal comparison.
- Kept the themed standalone setup wizard with install folder, shortcut and launch options. Existing installations keep their current folder when upgrading.

Download the **Setup.exe** for the setup wizard, or use the MSI. This is a beta, not the latest stable release.
