# Feature status

This page says what is implemented and how it has been checked. It is kept honest on purpose:
please do not describe a feature as working with specific hardware until someone has verified it.

| Label | Meaning |
|---|---|
| **Tested** | Covered by automated tests in this repository (no hardware involved) |
| **Hardware unverified** | Implemented against the official API or protocol, tested with generated data, not yet confirmed on real devices by the project |
| **Community** | Confirmed on real hardware by users (add your report) |
| **Not available** | Not implemented, or not possible |

Version 0.2.0.

## Engine

| Feature | Status | Notes |
|---|---|---|
| Estimation from head and hands (IK, stepping, counterbalance) | Tested | Native unit tests, integration test |
| Pose detection (standing to lying) | Tested | Simulator scenarios |
| Sensor fusion, reliability, IMU yaw drift | Tested | |
| Foot contact, joint limits, loss recovery, synchronization | Tested | |
| Personalization | Tested | Off by default |
| Calibration (height, floor, arm span, offsets, camera) | Tested | With simulated and recorded input |
| Recording, deterministic replay | Tested | Integration test replays and compares |
| Motion quality score | Tested | Formulas in [motion-quality.md](motion-quality.md) |
| Export BVH / CSV / JSON | Tested | BVH not yet checked in every 3D tool |

## Inputs

| Input | Status | Notes |
|---|---|---|
| SteamVR headset and controllers (OpenVR) | Hardware unverified | Uses the official OpenVR API |
| SteamVR trackers (Vive, Tundra, ...) | Hardware unverified | |
| SlimeVR through SteamVR | Hardware unverified | Appears as SteamVR trackers |
| Network OSC input (SlimeVR OSC, `/kineforge/...`) | Hardware unverified | Tested with generated OSC packets |
| Webcam (MediaPipe) | Hardware unverified | Tested on a generated video file; no camera in CI |
| Plugin input | Tested | Broker and permission tests |

## Outputs

| Output | Status | Notes |
|---|---|---|
| VRChat OSC trackers (PC) | Hardware unverified | Packet format and coordinate conversion tested |
| VRChat OSC trackers (Quest standalone) | Hardware unverified | Relaying physical trackers only; estimation needs PC VR |
| SteamVR virtual trackers (driver) | Hardware unverified | Driver builds and registers through `vrpathreg` |
| Generic OSC skeleton | Tested | The same message format is tested as network input; the sender has no dedicated test |
| VMC protocol | Tested (message format) | Not yet checked against VMC receiver apps |
| Discord Rich Presence | Hardware unverified | Depends on the Discord desktop app |

## Apps and tools

| Item | Status | Notes |
|---|---|---|
| KineForge Studio UI | Tested | UI tests for startup and pages |
| Installer and portable build | Built by `build-installer.ps1` | Not code-signed |
| FullBody Studio migration | Tested | |
| Unity Creator Suite | Built and validated (package, VPM listing) | Not yet tested on many avatars |
| Plugin SDK and example | Tested | |

## Not available

| Item | Why |
|---|---|
| Estimation on Quest standalone | The PC cannot read the headset pose of a standalone Quest session. Use PC VR. |
| A Quest app running next to VRChat | Quest runs one immersive app at a time, and apps cannot read another app's tracking. |
| Automatic updates | Planned. Check the Releases page for now. |
| Code-signed installer | Planned. |
| macOS and Linux | KineForge depends on Windows IPC, SteamVR on Windows and Windows-only APIs. |

## Reporting hardware results

Open an issue titled `Hardware report: <device>` with the headset, trackers or camera, Windows
version, what you tested (estimation, VRChat OSC, SteamVR trackers, camera) and the result. A
diagnostics report (**Diagnostics → Export diagnostics report**) helps. Confirmed devices are
added here as **Community**.
