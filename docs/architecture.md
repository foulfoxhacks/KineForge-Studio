# Architecture

KineForge is a set of small processes that talk over local Windows IPC. The tracking engine is
native C++ and has no UI; everything else can crash or restart without stopping tracking.

```
                 SteamVR (OpenVR)                     webcam
                       │                                 │
                       ▼                                 ▼
 network OSC ──► KineForge.Engine.exe ◄── shm ── KineForge.Vision.exe  (Python, MediaPipe)
 (trackers)      C++20, 90 Hz loop
                  │      │      │
          control pipe   │      └── UDP ──► VRChat OSC · generic OSC · VMC
                  │      │
                  │   pose shm ──► driver_kineforge.dll (inside SteamVR) ──► KF-<Joint> trackers
                  │      │
                  ▼      ▼
            KineForge.exe (Studio, .NET 10 + Avalonia)
                  │
                  ├── starts/stops Engine, Vision and Presence
                  ├── SQLite database, settings, profiles
                  └── plugin broker ── pipe ──► plugin processes (Job Object)

            KineForge.Presence.exe ── control pipe (status) ──► Discord desktop app (RPC pipe)
```

## Processes

| Process | Source | Role |
|---|---|---|
| `KineForge.exe` (Studio) | `apps/desktop/KineForge.Studio` | UI, profiles, calibration flow, database, starts the other processes, plugin broker |
| `KineForge.Engine.exe` | `apps/engine-host`, `engine/`, `inputs/`, `outputs/` | Reads inputs, fuses and estimates the skeleton, publishes outputs; recording, replay, analysis and export |
| `driver_kineforge.dll` | `drivers/steamvr` | SteamVR driver: exposes selected joints as virtual trackers |
| `KineForge.Vision.exe` | `apps/vision-host` | Webcam pose detection (MediaPipe), writes landmarks to shared memory |
| `KineForge.Presence.exe` | `apps/presence-host`, `integrations/discord` | Discord Rich Presence |
| Plugins | `plugins/` | Out-of-process extensions, see [plugins](plugins.md) |

Shared .NET code (IPC clients, storage, Discord settings, plugin host) is in
`apps/shared/KineForge.Common`.

## IPC

All channels are local to the Windows session. Details: [`schemas/ipc-protocol.md`](../schemas/ipc-protocol.md).

| Channel | Name | Used for |
|---|---|---|
| Control pipe | `\\.\pipe\KineForge.Engine.v1` | Newline-delimited JSON commands from Studio, Presence and the plugin broker. Restricted to the current user and SYSTEM. |
| Pose shared memory | `Local\KineForge.Pose.v1` | The skeleton, written every frame with a seqlock; read by Studio and the driver |
| Vision shared memory | `Local\KineForge.Vision.v1` | Camera landmarks from Vision to the engine |

## Engine frame

Each frame (`engine/core/pipeline.cpp`):

1. **Inputs**: OpenVR poses (`inputs/openvr`), network OSC (`inputs/network`), camera landmarks
   (`inputs/camera`), plugin observations, or the simulator / a replay instead of live inputs.
2. **Synchronization** (`engine/synchronization`): device clocks are mapped to the engine clock;
   slow devices are interpolated.
3. **Calibration** (`engine/calibration`): tracker offsets, camera alignment, floor.
4. **Sensor fusion** (`engine/sensor-fusion`): per-joint, confidence-weighted, with reliability
   scores and IMU yaw drift correction.
5. **Pose classification** (`engine/classification`).
6. **Estimation** (`engine/estimation`, `engine/inverse-kinematics`): hips, spine (FABRIK),
   two-bone limbs, procedural stepping; [personalization](personalization.md) offsets.
7. **Foot contact, joint limits, loss recovery** (`engine/contact`, `engine/constraints`,
   `engine/recovery`).
8. **Filtering** (`engine/filtering`): One Euro filters, optional prediction.
9. **Outputs**: pose shared memory, VRChat OSC, generic OSC, VMC; quality metrics
   (`engine/quality`); recording.

## Coordinates and units

- Internal frame: SteamVR's, right-handed, Y up, −Z forward, meters. Rotations are unit
  quaternions `(w, x, y, z)`.
- VRChat OSC: Unity frame, position `(x, y, −z)`, rotation as Euler ZXY in degrees.
- 17 joints: Head, Neck, UpperChest, Chest, Hips, Left/Right Shoulder, Elbow, Hand, Knee, Ankle,
  Foot.

## Rules the code keeps

- **No simulated data leaves the app.** The engine clears the SteamVR publish mask unless it is
  tracking live; the pose header carries a *simulated* flag; plugins see it too.
- **No invented measurements.** Without calibration the reference height is used and flagged
  as not calibrated.
- **Devices win over estimates**, and joint limits never move a measured joint.
- **SteamVR files:** only `vrpathreg` is used to add or remove the driver path.
- **No camera images are stored or sent.**

## Data

| What | Where | Format |
|---|---|---|
| Profiles, calibration history, device names, diagnostics snapshots | `kineforge.db` | SQLite (Microsoft.Data.Sqlite) |
| Active profile for the engine | `active-profile.json` | Profile schema 3 |
| App and Discord settings | `settings.json`, `discord.json` | JSON |
| Recordings | `recordings/*.kfrec` + `.kfrec.json` | Binary input frames + sidecar |
| Personalization | `personalization.json` | JSON |

Profiles carry `schemaVersion`; older profiles are upgraded on load (`engine/core/config.cpp` and
`ProfileDocument`).
