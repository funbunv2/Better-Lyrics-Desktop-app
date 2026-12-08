# Experimental native Rust processing

This branch preserves the C# WPF and React UI. It moves the bulk centered STFT/ISTFT used by vocal separation (including RoFormer), and the CTC Viterbi alignment path, into a dependency-free native x64 Rust DLL. WebView2 WebGPU/ONNX inference, model cache, main phone/edge decoder, timeline spectrogram analysis and Web Audio playback are unchanged. Existing TypeScript algorithms remain fallbacks.

## Build and test

Install stable Rust using rustup, the x64 MSVC C++ build tools, and the normal desktop prerequisites. Run:

```powershell
rustup target add x86_64-pc-windows-msvc
cargo test --locked --manifest-path desktop/native-processing/Cargo.toml
dotnet build desktop/BetterLyricsComposer.sln
```

The desktop MSBuild target builds and packages composer_native.dll. The loopback API accepts only same-origin worker requests with a custom header, bounded binary payloads, and at most two active native calls. No files or model weights are sent outside the PC. If the DLL or native operation is unavailable, the old JavaScript path runs instead. Requests are synchronous inside workers only; UI work remains asynchronous.

## Before merging

Compare the same songs and models against main: audio round-trip and stem metrics, timing parity (including repeated phones and impossible paths), elapsed separation/alignment time, peak memory and UI responsiveness. Native FFT uses the same Hann window, reflection, and rounding as the JS implementation, but floating-point differences and bridge overhead are possible. No performance gain is assumed; measure before shipping. Native ONNX inference (CUDA/DirectML) and playback-engine replacement are later experiments, not implemented in this branch.
