# KineForge IPC protocol, version 1

All channels are local to the Windows session. Nothing listens on a network interface unless
the user enables a network input or output (UDP, bound to the configured host only).

## Control pipe `\\.\pipe\KineForge.Engine.v1`

Newline-delimited JSON. Each request is one object with a `cmd` field; each reply is one object
with `ok` (and `error` when `ok` is false). The pipe rejects remote clients and its security
descriptor admits only the user running the engine and SYSTEM. Requests larger than 1 MiB are
refused.

| cmd | Arguments | Reply |
|---|---|---|
| `ping`, `version` | | engine version |
| `status` | | engine state, stats, inputs, outputs, calibration, replay, personalization |
| `setMode` | `mode`: `live` \| `simulation` \| `replay` \| `stopped`; `file` for replay; `scenario` for simulation | |
| `getProfile` / `setProfile` | `profile` (object, schema 3) | the active profile |
| `calibrate` | `type`: `height`, `standing`, `floor`, `armspan`, `trackerOffsets`, `clearTrackerOffsets`, `cameraFacing`, `cameraPrecise`, `cancel` | message; `pending` for sampled calibrations |
| `devices` | | SteamVR devices |
| `assignTracker` | `serial`, `joint` | |
| `record` | `action`: `start` (`file`) \| `stop` | frames written |
| `marker` | `text`, optional `joint` | adds a marker to the running recording |
| `replayControl` | `action`: `pause`, `play`, `speed` (`speed`), `seek` (`frame`), `step` (`frames`), `state` | |
| `overlay` | | raw, fused, estimate and predicted positions, recovery state and source attribution of every joint, foot contact, anatomy |
| `quality` | optional `reset` | live motion quality score (docs/motion-quality.md) |
| `trackingEvents` | | recent loss/recovery events |
| `oscMonitor`, `sendTestOsc` | | last VRChat OSC messages / test message |
| `imuYawReset` | | resets IMU yaw drift correction |
| `personalization` | `action`: `get` \| `delete` | learned offsets / deletion result |
| `submitObservation` | plugin observation (IMU or tracker sample) | |
| `shutdown` | | |

## Pose shared memory `Local\KineForge.Pose.v1` (1024 bytes)

Written by the engine every frame, read by Studio and the SteamVR driver. Seqlock: `seq` (offset
8) is odd while the engine writes; readers copy the block and retry if `seq` changed or was odd.
Little-endian.

| Offset | Type | Field |
|---|---|---|
| 0 | u32 | magic `0x5053464B` |
| 4 | u32 | version 1 |
| 8 | u32 | seq |
| 12 | u32 | joint count (17) |
| 16 | u64 | frame index |
| 24 | u64 | timestamp, ns (QueryPerformanceCounter) |
| 32 | u32 | engine state: 0 stopped, 1 running, 2 simulation, 3 replay, 4 no input |
| 36 | u32 | body pose (see schemas/motion.schema.json for names; 15 = Jumping) |
| 40 | f32 | pose confidence |
| 44 | f32 | engine rate, Hz |
| 48 | f32 | estimation time, ms |
| 52 | f32 | input-to-publish latency, ms |
| 56 | u32 | flags: 1 simulated, 2 HMD valid, 4 calibrated, 8 camera active, 16 OpenVR |
| 60 | u32 | SteamVR publish mask (bit i = joint i) |
| 64 | u64 | heartbeat, ns |
| 72 | f32 | VRChat OSC packets per second |
| 76 | u32 | lost joints |
| 80 | u32 | driver heartbeat (written by the driver) |
| 84 | u32 | trackers registered by the driver |
| 88 | f32×3, f32×4, u32 | standing-to-driver transform and its validity |
| 128 | 17 × 36 bytes | joints: position xyz, rotation wxyz, confidence (f32); source (u8), valid (u8), 2 reserved |

Source values: 0 None, 1 Estimated, 2 HMD, 3 Controller, 4 Tracker, 5 IMU, 6 Camera, 7 Fused,
8 Simulated, 9 Predicted (last pose held after a device was lost), 10 Reconstructed (blending
from a lost device back to the estimate). Simulated, Predicted and Reconstructed data is never
presented as live tracking.

## Camera shared memory `Local\KineForge.Vision.v1` (1024 bytes)

Written by KineForge.Vision.exe, read by the engine. Same seqlock rule.

| Offset | Type | Field |
|---|---|---|
| 0 | u32 | magic `0x4353464B` |
| 4 | u32 | version 1 |
| 8 | u32 | seq |
| 12 | u32 | landmark count (33, MediaPipe Pose) |
| 16 | u64 | frame index |
| 24 | u64 | timestamp, ns |
| 32 | f32 | camera fps |
| 36 | f32 | inference, ms |
| 40 | u32 | person detected |
| 44 | u32 | camera index |
| 48, 52 | u32 | width, height |
| 56 | u32 | status: 0 idle, 1 running, 2 error, 3 no camera |
| 64 | 33 × 20 bytes | world landmarks: x, y, z (metres, MediaPipe frame), visibility × lighting factor, presence |

## UDP

* Network input (default 9010, off): VRChat-format `/tracking/trackers/<n>/position|rotation`,
  `/kineforge/joint/<Name>` and `/kineforge/imu/<Name>`; the older `/fbs/…` addresses are still
  accepted. The socket is bound to 127.0.0.1, so only programs on this PC can send.
* VRChat OSC output (9000), generic OSC output (`/kineforge/joint/<Name>` with
  px py pz qw qx qy qz confidence, in bundles) and VMC output (39539, `/VMC/Ext/…`).
