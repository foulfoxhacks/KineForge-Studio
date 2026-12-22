# Third-party software in KineForge

KineForge itself is licensed under the Apache License 2.0 (see `LICENSE`). The release packages
contain the components below. Full license texts of the bundled native and Python components
are installed in the `licenses` folder next to the program; .NET packages carry their license
in their NuGet metadata (URLs below). This inventory was produced from the build environment
of release 0.2.0 (`dotnet list package --include-transitive`, the Vision Python environment and
`CMakeLists.txt`).

## Tracking engine and SteamVR driver (C++)

| Component | Version | License | Shipped as |
|---|---|---|---|
| OpenVR SDK (Valve Corporation) | 2.18.4 | BSD-3-Clause | `openvr_api.dll`; headers compiled into the engine and driver |
| nlohmann/json | 3.12.0 | MIT | compiled into the engine |
| Microsoft C/C++ runtime | MSVC 14.x | Microsoft Visual C++ redistributable terms | linked statically |
| GoogleTest | 1.18.0 | BSD-3-Clause | tests only, not shipped |

## KineForge Studio and KineForge Presence (.NET 10, self-contained)

| Component | Version | License |
|---|---|---|
| .NET runtime and libraries (Microsoft) | 10.0 | MIT (https://github.com/dotnet/runtime/blob/main/LICENSE.TXT) |
| Avalonia, Avalonia.Desktop, Avalonia.Win32, Avalonia.Skia, Avalonia.Themes.Fluent, Avalonia.Remote.Protocol, Avalonia.Native, Avalonia.X11, Avalonia.FreeDesktop | 11.3.24 | MIT |
| Avalonia.Fonts.Inter (Inter typeface) | 11.3.24 | MIT (package); Inter font: SIL Open Font License 1.1 |
| Avalonia.Angle.Windows.Natives (ANGLE) | 2.1.25547 | BSD-3-Clause |
| Avalonia.BuildServices | 11.3.2 | MIT |
| MicroCom.Runtime | 0.11.0 | MIT |
| Tmds.DBus.Protocol | 0.21.3 | MIT |
| SkiaSharp (+ native assets) | 2.88.9 | MIT; Skia: BSD-3-Clause |
| HarfBuzzSharp (+ native assets) | 8.3.1.1 | MIT; HarfBuzz: MIT ("Old MIT") |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| Microsoft.Data.Sqlite, Microsoft.Data.Sqlite.Core | 10.0.16 | MIT |
| SQLitePCLRaw (bundle_e_sqlite3, core, lib.e_sqlite3, provider.e_sqlite3) | 2.1.14 | Apache-2.0 |
| SQLite | 3.x (in e_sqlite3) | Public domain |
| Microsoft.Extensions.DependencyInjection (+ Abstractions) | 10.0.16 | MIT |
| System.Diagnostics.PerformanceCounter, System.Configuration.ConfigurationManager, System.Diagnostics.EventLog, System.Security.Cryptography.ProtectedData | 10.0.6 | MIT |

Tests use xUnit (Apache-2.0), Microsoft.NET.Test.Sdk (MIT) and Avalonia.Headless (MIT); they
are not shipped.

## KineForge Spatial system telemetry (`apps/shared/KineForge.Telemetry`, in development)

No third-party components. The module calls Windows system APIs (kernel32, pdh, dxgi, gdi32
D3DKMT) through its own P/Invoke declarations; Vortice.DXGI was considered and not needed. Its
tests use xUnit (Apache-2.0) and Microsoft.NET.Test.Sdk (MIT), which are not shipped.

## KineForge Spatial (VR overlay host, .NET 10)

| Component | Version | License | Shipped as |
|---|---|---|---|
| OpenVR C# binding (`openvr_api.cs`, Valve Corporation) | 2.18.4 | BSD-3-Clause | compiled into `KineForge.Spatial.dll` |
| Vortice.Direct3D11, Vortice.DXGI, Vortice.DirectX (Amer Koleci) | 3.9.0 | MIT | `Vortice.*.dll` |
| Vortice.Mathematics | 2.1.0 | MIT | `Vortice.Mathematics.dll` |
| SharpGen.Runtime, SharpGen.Runtime.COM | 2.4.2-beta | MIT | `SharpGen.Runtime*.dll` |
| Microsoft Windows SDK projection for .NET (CsWinRT) | 10.0.19041 | MIT | `Microsoft.Windows.SDK.NET.dll`, `WinRT.Runtime.dll` |
| SkiaSharp | 2.88.9 | MIT; Skia: BSD-3-Clause | shared with Studio |

The SteamVR action manifest and controller bindings in `input\` are original KineForge files.

The OBS module (`integrations/obs`) has no third-party components: it uses .NET's own WebSocket client.

## KineForge Browser (`apps/browser`)

| Component | Version | License | Shipped as |
|---|---|---|---|
| Microsoft Edge WebView2 SDK (Microsoft.Web.WebView2) | 1.0.4402.50 | BSD-3-Clause (Microsoft Corporation) | `Microsoft.Web.WebView2.*.dll`, `WebView2Loader.dll` |

The browser engine itself (the Microsoft Edge WebView2 Runtime) is not shipped. It is installed and
updated by Windows under Microsoft's own terms.

## KineForge Vision (camera tracking, Python bundled with PyInstaller)

| Component | Version | License |
|---|---|---|
| CPython | 3.12.10 | Python Software Foundation License 2.0 |
| MediaPipe | 1.5.0 | Apache-2.0 (its own NOTICE lists further components) |
| MediaPipe Pose Landmarker model (`pose_landmarker_full.task`) | full | Apache-2.0 (Google model card) |
| OpenCV (opencv-python / opencv-contrib-python wheels) | 5.1.0.95 | Apache-2.0; see `licenses/opencv/LICENSE-3RD-PARTY.txt` |
| FFmpeg (in `opencv_videoio_ffmpeg*.dll`, used to read video files) | as built by opencv-python | LGPL-2.1-or-later, dynamically loaded DLL |
| NumPy | 2.5.5 | BSD-3-Clause AND 0BSD AND MIT AND Zlib AND CC0-1.0 |
| absl-py | 2.5.1 | Apache-2.0 |
| flatbuffers | 25.12.19 | Apache-2.0 |
| matplotlib (imported by MediaPipe) | 3.11.2 | matplotlib License (PSF-based) |
| contourpy 1.4.0 · cycler 0.12.1 · kiwisolver 1.5.1 · pyparsing 3.3.4 · python-dateutil 4.0.0 · packaging 26.4 | | BSD-3-Clause · BSD-3-Clause · BSD-3-Clause · MIT · BSD-3-Clause · Apache-2.0 OR BSD-2-Clause |
| fonttools 4.69.1 · Pillow 13.0.0 | | MIT · MIT-CMU |
| cffi 2.1.1 · pycparser 3.12 | | MIT-0 · BSD-3-Clause |
| certifi 2026.11.20 | | MPL-2.0 |
| tzdata 2026.6 | | Apache-2.0 |
| PyInstaller bootloader | 6.22.3 | GPL-2.0-or-later with the PyInstaller bootloader exception (permits distribution of bundled programs under any license) |

## KineForge Spatial speech worker (`apps/speech-host`, in development, not in a release yet)

Inventory from `dotnet list package --include-transitive` for `KineForge.Speech` (2026-12-22).
Only the Windows x64 natives are copied to the output; the packages' other platforms are pruned.

| Component | Version | License | Shipped as |
|---|---|---|---|
| Whisper.net (Sandro Hanea) | 1.9.6 | MIT | `Whisper.net.dll` |
| Whisper.net.Runtime (whisper.cpp + ggml, CPU) | 1.9.6 | MIT (package); whisper.cpp and ggml: MIT | `runtimes/win-x64/whisper.dll`, `ggml*-whisper.dll` (2.2 MB) |
| Whisper.net.Runtime.Vulkan (whisper.cpp + ggml, Vulkan backend) | 1.9.6 | MIT (package); whisper.cpp and ggml: MIT | `runtimes/vulkan/win-x64/*.dll` (42.8 MB); optional GPU path, uses the Vulkan loader of the GPU driver (not shipped) |
| Whisper.net.Runtime.Metal | 1.9.6 | MIT | transitive dependency for macOS; nothing from it is shipped on Windows |
| whisper.cpp source inside Whisper.net 1.9.6 | submodule commit 96ec4d9 | MIT | compiled into the natives above |
| Microsoft.Extensions.AI.Abstractions | 11.1.0 | MIT | dependency of Whisper.net |
| NAudio.Core, NAudio.Wasapi (Mark Heath) | 3.4.0 | MIT | WASAPI microphone capture and enumeration |
| System.Numerics.Tensors | 9.0.0 | MIT | dependency of NAudio.Core |

Speech models are **not** shipped. On explicit user request the worker's client downloads whisper
ggml models from `huggingface.co/ggerganov/whisper.cpp` (revision pinned in
`apps/speech-host/KineForge.Speech.Core/ModelCatalog.cs`) and checks their SHA-256. The model
weights are OpenAI Whisper (MIT), converted to ggml by the whisper.cpp project (MIT). The list of
models, sizes and hashes is in `docs/spatial/speech.md`.

## KineForge Creator Suite (Unity package)

No third-party code. It optionally calls the VRChat Avatars SDK, which the user installs
separately under VRChat's own terms; the SDK is not redistributed.

## Not affiliated

VRChat, SteamVR, Discord, Unity, Unreal, Blender, SlimeVR and MediaPipe are trademarks of their
owners. KineForge is not affiliated with or endorsed by them.
