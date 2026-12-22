# KineForge 0.3.0

Adds **KineForge Spatial (preview)**: desktop windows, a wrist dashboard and alerts inside SteamVR,
controlled from the new **Spatial** page in Studio.

## Highlights

- **Spatial overlay host** (`KineForge.Spatial.exe`). Shows windows and displays as panels in
  SteamVR using Windows Graphics Capture on the GPU, with world, head and hand anchors, grab to
  move, two-hand resize, recenter and an emergency "Hide everything". Controllers can click and
  scroll in windows; held buttons are always released when focus, the controller or the dashboard
  changes. Programs running as administrator are view only.
- **Wrist, performance and devices panels** with the time, session length, tracking state, headset
  and controller batteries (shown as unknown when a device does not report it), CPU, RAM, GPU and
  SteamVR frame timing.
- **Notifications** in the headset, with do-not-disturb, low-battery and tracking-lost alerts.
- **Local API** (WebSocket on 127.0.0.1, off by default): other programs on this PC can send
  notifications after you approve them once in Studio.
- **Workspaces**: save and reopen panel layouts; windows are found again by program and title.
- Spatial is optional. It never starts SteamVR, your camera or your microphone, and tracking keeps
  running if Spatial is closed or crashes.
- Creator Suite 0.3.0: the VRChat performance rank is now shown (it was never computed before).

## Not in this release

The VR keyboard, browser panels, remote streaming, OBS control and game-specific workspaces are not
implemented yet. Media control, VRChat OSC tools (OSCQuery, chatbox, avatar parameters) and local
speech exist as tested modules but are not connected to the app yet. See `docs/feature-status.md`.

## Known limitations

- **Spatial has not been tested inside a headset yet.** It was tested on a PC with SteamVR closed.
  Please report results.
- The installer is **not code-signed**; Windows SmartScreen will warn. Verify the checksum.
- Hardware support from 0.2.0 is unchanged and still largely unverified on real devices.

## Verification of this build

See the end of this file for the commands and results of this build.

---

# KineForge 0.2.0

First public release under the KineForge name (formerly FullBody Studio).

## Highlights

- **Rename to KineForge Studio.** FullBody Studio data is imported automatically on first start;
  the original folder is never changed. See `docs/migration.md`.
- **Foot contact locking, anatomical joint limits and loss recovery** for steadier legs.
- **Synchronization** of devices with different rates, and IMU yaw drift correction.
- **Motion Studio:** record, frame-by-frame replay, analysis, comparison, and export to BVH, CSV
  and JSON. Also from the command line (`KineForge.Engine.exe --analyze / --export`).
- **Motion quality score** with documented measurements (`docs/motion-quality.md`).
- **VMC protocol output.**
- **Optional personalization** (off by default, stored locally, one-click delete).
- **KineForge Creator Suite** for Unity 2022.3: avatar analysis, tracking preparation,
  non-destructive optimization and avatar profile export.
- New built-in profile: Development.

## Downloads

| File | |
|---|---|
| `KineForge-Setup-x64.exe` | Installer, per-user, no administrator rights |
| `KineForge-Portable-x64.zip` | Portable build |
| `KineForge-CreatorSuite-0.2.0.unitypackage` | Unity package (or add the VPM listing in VCC) |
| `checksums.txt` | SHA-256 of every download |

Windows 10 1809 or newer, 64-bit.

## Known limitations

- The installer is **not code-signed**; Windows SmartScreen will warn. Verify the checksum.
- Hardware support (SteamVR headsets and trackers, SlimeVR, webcams, VRChat) is implemented
  against official APIs and covered by automated tests with generated data, but has **not yet
  been verified on a range of real hardware**. See `docs/feature-status.md` and please report
  results.
- Estimation and camera tracking need PC VR with SteamVR. On Quest standalone, only physical
  trackers can be relayed to VRChat.
- No automatic update check yet.

## Verification of this build

Automated: native unit tests (79), engine integration test, .NET tests (31), and the Vision
self-test passed. No hardware tests were run as part of the build.
