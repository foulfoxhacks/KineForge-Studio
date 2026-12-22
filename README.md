<p align="center"><img src="assets/brand/kineforge-logo.png" alt="KineForge" width="420"></p>

<p align="center"><b>Full-body tracking for VRChat with the hardware you already have.</b><br>
Headset and controllers only, a webcam, physical trackers, or any mix of them.</p>

---

KineForge Studio is a free, open-source (Apache-2.0) Windows application for full-body tracking.
It estimates your hips, legs and feet from a headset and controllers alone. Add SteamVR or SlimeVR
trackers, or a webcam, and it uses those for the joints they measure while it keeps estimating the
rest. It sends the result to VRChat over OSC, to any SteamVR game as virtual trackers, or to other
tools over VMC and OSC.

> **What estimation can and cannot do.** Joints that nothing measures are inferred from how bodies
> normally move. It follows walking, crouching, sitting and lying down well, but it cannot know where
> an untracked foot really is. Real trackers always take priority over estimates.

## Features

- **Estimation from headset and controllers:** two-bone and FABRIK inverse kinematics, procedural
  stepping, hip counterbalance, foot contact locking and anatomical joint limits.
- **Pose detection:** standing, walking, running, crouching, sitting, kneeling, reclining and lying
  (back, front and both sides), with smooth transitions between them.
- **Hybrid tracking:** SteamVR trackers (Vive, Tundra and others), SlimeVR and other network IMU
  trackers, and webcam body tracking (MediaPipe, processed locally), all fused per joint.
- **Outputs:** VRChat OSC (up to 8 trackers, PC and Quest standalone), SteamVR virtual trackers,
  VMC protocol and a generic OSC skeleton.
- **Motion Studio:** record, replay frame by frame, analyse, compare and export motion as BVH, CSV
  or JSON.
- **Motion quality score:** measured jitter, dropout, foot sliding, latency and calibration
  ([how it is computed](docs/motion-quality.md)).
- **Creator Suite for Unity:** avatar analysis, tracking preparation and non-destructive optimization
  for VRChat avatars ([details](docs/creator-suite.md)).
- **KineForge Spatial (preview):** desktop windows, a wrist dashboard and alerts inside SteamVR,
  managed from Studio ([status](docs/spatial/README.md)). Not yet tested inside a headset.
- **Optional Discord Rich Presence**, profiles, calibration tools, diagnostics, and a plugin system
  that runs plugins in separate, permission-checked processes.

## Download and install

Get the latest release from the [Releases page](https://github.com/foulfoxhacks/KineForge-Studio/releases).

| File | Use it when |
|---|---|
| `KineForge-Setup-x64.exe` | You want a normal install (per-user, no administrator rights). |
| `KineForge-Portable-x64.zip` | You want to run it from a folder or a USB drive. Settings stay next to the program. |
| `checksums.txt` | You want to verify a download (SHA-256). |

Requirements: Windows 10 (1809) or Windows 11, 64-bit. SteamVR is needed for headset-based
estimation on PC and for SteamVR trackers. Nothing else needs to be installed: the .NET runtime
and the camera-tracking components are included.

> The installer is not code-signed yet, so Windows SmartScreen may show "Windows protected your PC".
> Choose **More info → Run anyway** after checking the SHA-256 checksum against `checksums.txt`.

Then follow **[Getting started](docs/getting-started.md)**.

## Documentation

| For users | For developers |
|---|---|
| [Getting started](docs/getting-started.md) | [Building from source](docs/building.md) |
| [VRChat setup (PC and Quest)](docs/vrchat.md) | [Architecture](docs/architecture.md) |
| [SteamVR virtual trackers](docs/steamvr.md) | [IPC protocol](schemas/ipc-protocol.md) |
| [Physical trackers and SlimeVR](docs/trackers.md) | [Plugin SDK](docs/plugins.md) |
| [Camera tracking](docs/camera.md) | [Feature status](docs/feature-status.md) |
| [Calibration](docs/calibration.md) | [Releasing](docs/releasing.md) |
| [Estimation settings](docs/estimation.md) | |
| [Motion Studio](docs/motion-studio.md) and [motion quality](docs/motion-quality.md) | |
| [Discord Rich Presence](docs/discord.md) | |
| [Creator Suite (Unity)](docs/creator-suite.md) and [avatar profiles](docs/avatar-profiles.md) | |
| [Personalization](docs/personalization.md) | |
| [Privacy](docs/privacy.md) | |
| [Troubleshooting](docs/troubleshooting.md) | |
| [Moving from FullBody Studio](docs/migration.md) | |

## Hardware compatibility

KineForge reports what has been verified and what has not; see [feature status](docs/feature-status.md).
In short: the engine, estimation, VRChat OSC packet format, recording and replay are covered by
automated tests. Use with specific headsets, trackers and webcams depends on community reports.
Please [open an issue](https://github.com/foulfoxhacks/KineForge-Studio/issues) with your setup
and results.

## Building from source

```powershell
.\scripts\prerequisites.ps1          # checks the toolchain and creates the Python build environment
.\scripts\build.ps1 -Test            # engine, driver, apps and all tests
.\scripts\release.ps1                # installer exe, MSI, portable zip, changelog and checksums in dist\
```

Details: [docs/building.md](docs/building.md).

## License

Apache License 2.0, see [LICENSE](LICENSE). Bundled third-party components and their licenses are
listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

KineForge is not affiliated with VRChat Inc., Valve Corporation, Meta Platforms, Discord Inc. or
Google.
