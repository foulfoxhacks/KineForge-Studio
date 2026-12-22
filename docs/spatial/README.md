# KineForge Spatial (in development)

KineForge Spatial is a VR overlay environment for KineForge Studio: desktop windows, a wrist
dashboard, notifications and tracking status inside SteamVR. It ships as a **preview** in
KineForge 0.3.0 (Studio → Spatial). It has not yet been tested inside a headset.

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

Labels: **Done** = implemented and covered by automated tests; **Done, headset unverified** =
implemented against the documented API, runs on a PC without a headset, not yet tried in VR;
**Module only** = library implemented and tested, not yet connected to the host or Studio;
**Not started**.

| Area | Requirement IDs | Status |
|---|---|---|
| Overlay surfaces, anchors, transforms, recenter, hide all | SP-01..05 | Done, headset unverified |
| Window navigator and source re-selection | SP-06 | Done in Studio (list, add, re-select ambiguous sources) |
| Controller pointers, grab, two-hand scale | SP-07, SP-08 | Done, headset unverified |
| Workspaces | SP-09 | Done (save, open, delete, export/import in the pipe API) |
| Game-specific workspaces | SP-10 | Not started |
| Window and display capture (WGC, GPU-resident) | CAP-01..10 | Done, headset unverified; HDR tone mapping not implemented |
| Controller input to desktop (SendInput, ownership, release) | INPUT-01..08 | Done, headset unverified; no keyboard text input yet |
| Wrist dashboard, performance and devices panels | HUD-01..06 | Done, headset unverified; panels are display-only (no buttons on them yet) |
| Keyboard | KB-01..04 | Not started |
| Speech | KB-05..08 | Module only |
| Tracking status in VR and Studio | TRK-02, TRK-06, TRK-07 | Done (state, rate, confidence, camera indicator, tracking-lost alert) |
| Tracking controls from VR | TRK-03..05 | Not started (use Studio) |
| Performance and devices | PERF-01..04, PERF-06 | Done (system side tested; SteamVR timing headset unverified) |
| Budget governor | PERF-05 | Partial: capture frame pacing per surface; no global governor |
| Media and audio | MEDIA-01..04 | Module only |
| OBS | MEDIA-05 | Not started |
| Notifications | NOTIF-01..05 | Done (hub tested; VR toasts headset unverified) |
| XSOverlay-format compatibility port | NOTIF-06 | Not started |
| Browser | WEB-01..05 | Not started |
| VRChat OSC | VRC-01..07 | Module only |
| Remote streaming | STREAM-01..08 | Not started |
| Local API | SDK-05 | Done (off by default, pairing approved in Studio) |
| Plugin SDK capabilities for Spatial | SDK-01..04, SDK-06 | Not started (existing plugin SDK unchanged) |

No part of Spatial has been tested in a headset yet. The host, its control pipe, notifications, telemetry
and the Studio page were exercised on the development PC with SteamVR closed.
