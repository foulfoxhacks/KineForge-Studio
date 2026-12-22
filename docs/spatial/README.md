# KineForge Spatial (in development)

KineForge Spatial is a VR overlay environment for KineForge Studio: desktop windows, a wrist
dashboard, keyboard, media, notifications and tracking controls inside SteamVR. It is developed on
the `spatial` branch and is **not part of any release yet**.

The full requirements are in the expansion blueprint (requirement IDs such as `SP-01` refer to it).
This page records the decisions made and the status of each part.

## Ground rules

- Original KineForge interface and code. Other overlay products are a functional reference only.
- Spatial never writes to the tracking engine's shared memory and never sends tracker poses.
  Tracking keeps running if Spatial crashes.
- Unknown is not zero. Unsupported, unavailable and permission-gated features say so.
- No camera, microphone, network listener or analytics without explicit user action.
- Nothing is labelled working until it has been tested; hardware tests are recorded as such.

## Architecture

| Part | Location | Notes |
|---|---|---|
| Spatial host | `apps/overlay-host/KineForge.Spatial` | .NET 10 process, OpenVR overlay application type. Owns all overlays, D3D11 device, capture, controller input and the VR UI. Started and stopped by Studio. |
| Contracts | `apps/shared/KineForge.Spatial.Contracts` | Interfaces and data types shared by the host and modules |
| Media and audio | `integrations/media/KineForge.Media` | Windows media sessions, Core Audio mixer |
| Notifications and local API | `apps/shared/KineForge.Notifications` | Notification hub, authenticated loopback WebSocket API |
| VRChat | `integrations/vrchat/KineForge.Vrchat` | OSCQuery discovery, chatbox, avatar parameters, OSC inspector |
| System telemetry | `apps/shared/KineForge.Telemetry` | CPU, RAM, GPU, VRAM, per-process usage |
| Speech | `apps/speech-host` | Local whisper.cpp transcription worker |
| Browser, remote streaming | not started | Need dependency decisions (browser engine, client targets) |

### Technology

| Need | Choice | Why |
|---|---|---|
| VR runtime | OpenVR `IVROverlay` through Valve's C# binding (`openvr_api.cs`, BSD-3) | Same SDK version the engine and driver already use |
| GPU | Direct3D 11 through Vortice.Windows (MIT) | Texture type SteamVR overlays accept; GPU-resident capture path |
| Capture | Windows Graphics Capture (WinRT projection), DXGI Desktop Duplication fallback for displays | Documented APIs; protected content stays protected |
| Panel UI | SkiaSharp (MIT, already shipped with Avalonia) drawn into panel textures | Original UI, no browser needed for HUD panels |
| Input | SteamVR Input action manifest; `SendInput` for desktop input | Documented; respects integrity levels |

## Status

| Area | Requirement IDs | Status |
|---|---|---|
| Overlay surfaces, anchors, transforms | SP-01..05 | In progress |
| Window and display capture | CAP-01..10 | In progress |
| Controller input | INPUT-01..08 | In progress |
| Wrist HUD | HUD-01..06 | Not started |
| Keyboard | KB-01..04 | Not started |
| Speech | KB-05..08 | In progress (parallel) |
| Tracking controls | TRK-01..08 | Not started |
| Performance and devices | PERF-01..06 | In progress (parallel, system side) |
| Media and audio | MEDIA-01..04 | In progress (parallel) |
| OBS | MEDIA-05 | Not started |
| Notifications | NOTIF-01..06 | In progress (parallel) |
| Browser | WEB-01..05 | Not started |
| VRChat OSC | VRC-01..07 | In progress (parallel) |
| Remote streaming | STREAM-01..08 | Not started |
| Plugin SDK and local API | SDK-01..06 | Local API in progress (parallel) |

No part of Spatial has been tested in a headset yet.
