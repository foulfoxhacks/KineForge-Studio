# Building from source

## Requirements

| Tool | Version | Needed for |
|---|---|---|
| Windows | 10 1809+ / 11, x64 | Everything |
| Visual Studio | 2022 or newer, *Desktop development with C++* (includes CMake and Ninja) | Engine, driver, native tests |
| .NET SDK | 10 | Studio, Presence, .NET tests |
| Python | 3.12, 64-bit | KineForge.Vision, engine integration test, vision tests |
| Inno Setup | 6 | The installer only |
| Unity | 2022.3 | Only to work on the Creator Suite |

Check everything and create the Python build environment:

```powershell
.\scripts\prerequisites.ps1
```

It prints the `winget` command for anything missing and installs nothing system-wide. The
Python environment is created in `fbs-buildenv\camvenv` from
`apps\vision-host\requirements-build.txt` (exact versions).

CMake downloads nlohmann/json, the OpenVR SDK and GoogleTest at configure time (pinned versions in
`CMakeLists.txt`), so the first build needs internet access.

## Build

```powershell
.\scripts\build.ps1                 # native (out\native) and .NET (out\dotnet), Release
.\scripts\build.ps1 -Test           # build and run all test suites
.\scripts\build.ps1 -Configuration Debug
.\scripts\build.ps1 -NativeOnly     # or -DotnetOnly
.\scripts\build-vision.ps1          # KineForge.Vision.exe (PyInstaller) + self-test
```

`build.ps1` loads the Visual Studio environment itself; a normal PowerShell window is enough.

## Run from the build output

Start `out\dotnet\bin\KineForge.Studio\release\KineForge.exe`. In a development build Studio finds
the engine in `out\native` and Vision in `out\vision`. Use **Run simulation (demo)** to work
without a headset.

To keep test data apart from your real data:

```powershell
$env:KINEFORGE_DATA_DIR = "$PWD\out\devdata"
```

## Tests

| Suite | Location | Runs with |
|---|---|---|
| Native unit tests (GoogleTest) | `tests/native` | `ctest --test-dir out\native` |
| Engine integration test | `tests/integration/test_engine_integration.py` | Python; starts the real engine, drives it over the control pipe |
| .NET tests | `tests/dotnet/KineForge.Tests`, `KineForge.Studio.Tests` | `dotnet test KineForge.sln` |
| Vision tests | `tests/vision/test_vision.py` | `fbs-buildenv\camvenv\Scripts\python.exe tests\vision\test_vision.py [KineForge.Vision.exe]` (no camera needed) |
| VPM package validation | `tests/vpm/validate_vpm.py` | `python tests\vpm\validate_vpm.py dist\vpm [unity project]` after packaging |

`build.ps1 -Test` runs the native, integration and .NET suites in parallel and writes each log to
`out\test-<suite>.log`.

None of the tests need a headset, trackers or a camera. That also means **they do not prove
hardware compatibility**; see [feature status](feature-status.md).

## Package a release

```powershell
.\scripts\release.ps1
```

Builds and tests everything, then writes to `dist\`: the installer exe, the MSI, the portable zip,
the Creator Suite `.unitypackage` and VPM package with listing, a broken-down changelog
(`CHANGELOG-<version>.md`) and `checksums.txt`. See [releasing](releasing.md).

The parts can also run alone: `build-installer.ps1` (build, test, exe, zip, Creator Suite),
`build-msi.ps1` (MSI from `out\stage`), `make-changelog.ps1` (changelog only).

**Which installer?** `KineForge-Setup-x64.exe` installs for the current user without administrator
rights. `KineForge-x64.msi` installs for all users into Program Files and needs administrator
rights; it suits managed installs (`msiexec /i KineForge-x64.msi /qn`). Use one or the other on a
PC. The MSI does not register the SteamVR driver; turn that on in Studio. Both keep user data in
`%LOCALAPPDATA%\KineForge` when uninstalled. The MSI is built with the WiX Toolset 5, which
`dotnet` downloads from NuGet on the first build; nothing needs installing.

## Layout

| Folder | Contents |
|---|---|
| `engine/` | Tracking engine library (C++20): math, skeleton, fusion, estimation, IK, quality, export |
| `inputs/`, `outputs/` | Engine input sources and output protocols |
| `apps/engine-host` | `KineForge.Engine.exe`: main loop, control pipe, offline tools |
| `apps/desktop/KineForge.Studio` | The desktop app (Avalonia, MVVM) |
| `apps/shared/KineForge.Common` | Shared .NET library |
| `apps/presence-host`, `integrations/discord` | Discord Rich Presence |
| `apps/vision-host` | Camera tracking (Python) |
| `drivers/steamvr` | SteamVR driver and its manifest |
| `plugins/` | Plugin SDK and example |
| `unity/dev.kineforge.creator-suite` | Unity Editor package |
| `profiles/` | Built-in profiles |
| `schemas/` | IPC protocol, avatar profile and motion export schemas |
| `installer/` | Inno Setup script |
| `scripts/` | Build, packaging and prerequisite scripts |
| `assets/` | Icons, brand images, MediaPipe pose model |

Version numbers live in two places that must match: `project(KineForge VERSION ...)` in
`CMakeLists.txt` and `<Version>` in `Directory.Build.props`. The build scripts stop if they differ.
