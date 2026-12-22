# Feature status

This page says what is implemented and how it has been checked. It is kept honest on purpose:
please do not describe a feature as working with specific hardware until someone has verified it.

| Label | Meaning |
|---|---|
| **Tested** | Covered by automated tests in this repository (no hardware involved) |
| **Hardware unverified** | Implemented against the official API or protocol, tested with generated data, not yet confirmed on real devices by the project |
| **Community** | Confirmed on real hardware by users (add your report) |
| **Not available** | Not implemented, or not possible |

Version 0.3.0.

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

## KineForge Spatial (preview)

Spatial is new in 0.3.0 and is a **preview**: it has been tested on a PC without a headset
connected, so nothing below has been confirmed inside a headset yet. Details per requirement are in
[spatial/README.md](spatial/README.md).

| Feature | Status | Notes |
|---|---|---|
| Start/stop from Studio, control pipe, single instance | Tested | UI test drives the real `KineForge.Spatial.exe` |
| Window and display list, capture (Windows Graphics Capture, GPU path) | Hardware unverified | Source listing tested; frames are only captured once SteamVR is connected |
| Overlays, anchors (world, head, hands), grab/move/two-hand resize, recenter, hide all | Hardware unverified | Layout, hit-mapping and input-ownership logic covered by 40 unit tests |
| Desktop mouse input from controllers (SendInput) | Hardware unverified | Releases held buttons on focus loss, dashboard, controller loss and shutdown |
| Workspaces (save, open, delete, export/import, source matching) | Tested | Unit tests; tolerant source matching asks when ambiguous |
| Wrist, performance and devices panels | Hardware unverified | Show measured values only; unknown battery is shown as unknown |
| Notifications: hub, VR toasts, do-not-disturb, low-battery and tracking-lost alerts | Tested (hub) / Hardware unverified (toasts) | 38 tests for the hub and API |
| Local WebSocket API with pairing (off by default) | Tested | Loopback only, per-client tokens, approved in Studio |
| System telemetry (CPU, RAM, GPU, VRAM, processes) | Tested | 55 tests; first CPU sample after start can be noisy |
| SteamVR frame timing and device batteries | Hardware unverified | From OpenVR when connected |

### Spatial parts that are built and tested but not yet connected to the app

| Module | Status | What is missing |
|---|---|---|
| Media sessions and audio mixer (`integrations/media`) | Tested (39 tests) | No media panel in VR or Studio yet |
| VRChat OSC: OSCQuery discovery, chatbox gate, avatar parameters, inspector (`integrations/vrchat`) | Tested (81 tests) | Not yet started by Spatial or Studio |
| Local speech (whisper.cpp worker, `apps/speech-host`) | Tested (35 tests, 6 need a model) | No VR keyboard to dictate into; not in the installer |

### Not implemented

| Item | Why |
|---|---|
| VR keyboard (KB-01..04) | Not built yet |
| Browser panels (WEB-01..05) | Needs a browser engine decision (CEF or WebView2 off-screen) and its security review |
| Remote desktop streaming (STREAM-01..08) | Needs an encrypted transport and tested client targets |
| OBS control (MEDIA-05) | Not built yet |
| Game-specific automatic workspaces (SP-10) | Not built yet |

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
