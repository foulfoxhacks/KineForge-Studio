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

### Spatial features added late in 0.3.0

| Item | Status | Notes |
|---|---|---|
| Media panel and Studio media card (`integrations/media`) | Tested on the PC (39 module tests, live session list and volume read through the host) | Panel buttons in the headset unverified |
| VR keyboard (KB-01..04) | Built, headset unverified | Text is typed or sent only on Send; never into windows running as administrator |
| Dictation (`apps/speech-host`, KB-05..08) | Built, not tested end to end | Needs a model installed from Studio; 6 of 41 module tests need a model and were skipped |
| VRChat OSC: KF_ status parameters and chatbox (`integrations/vrchat`) | Tested (81 module tests), **not tested with VRChat running** | Off by default; turned on in Studio |
| OBS control (`integrations/obs`, MEDIA-05) | Tested against a protocol fake (12 tests), **not tested with OBS** | Loopback only; going live needs confirmation |
| Browser panels (`apps/browser`, WEB-01..05) | Partial | WebView2 window shown through capture; prompts for permissions and downloads; private mode |

### Not implemented

| Item | Why |
|---|---|
| Remote desktop streaming (STREAM-01..08) | Needs an encrypted, paired transport, hardware encoding and client targets that can be tested on real hardware |
| Browser tabs and off-screen rendering (part of WEB-01/02) | This version shows one browser window per panel through window capture |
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
