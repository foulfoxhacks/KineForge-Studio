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
