# Native GPU and setup beta

- Native model mode now uses Windows DirectML directly, with native CPU fallback instead of browser GPU inference.
- RoFormer runs its full graph chain in the native engine to avoid sending intermediate tensors back through WebView2.
- Chooses the hardware GPU with the most dedicated VRAM.

- Fixed the high-quality vocal model retry using audio buffers that were already transferred to another worker.

- Added a standalone Composer setup wizard instead of the standard Windows Installer popup.
- Choose an install folder on a fresh installation, add a desktop shortcut and choose whether to open Composer when setup is finished.
- Existing installations keep their current folder when upgrading.
- Native model acceleration from the previous beta is still available in Settings.

Download the **Setup.exe** for the new installation experience. The MSI is still available for unattended installations and the in-app updater.

This is a beta, not the latest stable release.

- Redesigned setup with a branded welcome page, separate installation options and completion screen, saved Composer theme colors, and smoother controls.

- Fixed native RoFormer graph chaining to preserve FP16 intermediate tensors instead of assuming all graph outputs are FP32. Native errors now identify the failing stage.

- RoFormer now avoids DirectML graph fusion and extended optimization to reduce GPU device-hang failures. If the device is lost, the same high-quality model retries on native CPU; no WebGPU fallback. Restart Composer to attempt GPU processing again.

- Restored DirectML graph fusion. Release builds attempt to partition the pinned transformer graphs at typed, bounded tensor boundaries and compare the previously failing graph against the original on native CPU before packaging. If the model host denies access or validation fails, the installer uses the original graphs with fusion disabled only for the pinned graph 7. Native execution lazily caches subgraph sessions, trims unused sessions under VRAM pressure, and records local per-stage timings and memory estimates. Existing native CPU recovery remains in place.
