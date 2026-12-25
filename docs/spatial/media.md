# Spatial media and audio (MEDIA-01..04)

Project: `integrations/media/KineForge.Media` (`net10.0-windows10.0.19041.0`, Windows 10 2004 or
later). Tests: `tests/dotnet/KineForge.Media.Tests`. It implements `IMediaProvider` and
`IAudioMixer` from `apps/shared/KineForge.Spatial.Contracts/Media.cs`. The Spatial host runs it
(`SpatialServices.Media` / `Mixer`) for the media panel and Studio's media card; the panel has not
been tested in a headset.

The module uses only documented Windows APIs and has no third-party packages:

| Part | API |
|---|---|
| Media sessions | WinRT `Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager` |
| Album art | WinRT `Windows.Graphics.Imaging` (decode, scale, PNG encode) |
| Audio devices and app volume | Core Audio COM: `IMMDeviceEnumerator`, `IMMNotificationClient`, `IAudioEndpointVolume`, `IAudioSessionManager2`, `IAudioSessionControl2`, `ISimpleAudioVolume`. The interop is declared in `Audio/CoreAudioInterop.cs`, checked against the Windows SDK 10.0.26100 headers, and the IIDs are pinned by a unit test. |

## Media sessions (`MediaProvider`)

What works (checked on a live desktop, see "Verification"):

- Lists every session Windows reports, and which one Windows says is current.
- Title, artist and album. A field the app does not report is `null`, never an empty string.
- Album art re-encoded as PNG, at most 512 px on the longest side and at most 512 KiB. If the image
  is still too big at full size, it is shrunk in steps. If it cannot be decoded, or still does not
  fit at 32 px, `ArtworkPng` is `null`.
- Timeline: `Position` and `Duration` are relative to the session's StartTime. When the app reports
  no timeline (start, end and position are all zero), both are `null`, not 0:00.
  `TimelineTimestamp` is the monotonic time at which `Position` was true. It is computed once from
  Windows' `LastUpdatedTime`, so a consumer moves a playing position forward from that timestamp.
  It is 0 when Windows gives no update time.
- Playback state, and the controls the session says are enabled right now.
- Commands: play, pause, next, previous, seek.
  - `Unsupported`: the session's controls say the command is not available. Nothing is sent.
  - `Failed`: the app returned false, or the call threw.
  - `Unavailable`: the module is not running, or there is no session with that id.
- Selection: `SelectedSessionId` changes only when the host sets it. Windows changing its current
  session never overrides it. While the selected session is gone, the selection is kept, so the
  same app is picked again when it returns. `MediaProvider.EffectiveSession` (not part of the
  contract) gives the selected session if it is present, otherwise Windows' current session.

### Provider limitations and how they appear

| Situation | What the contract shows |
|---|---|
| Windows build without `Windows.Media.Control` | `Capability` Unsupported, with a reason |
| Session manager request throws | `Capability` Failed, with a reason |
| App publishes no metadata, art or timeline | those fields are `null` |
| App disables a control (for example no "next" on a live stream) | the flag is missing from `Controls`; the command returns `Unsupported` |
| App ignores a command | `Failed`: "... rejected Next." |
| App without a registered display name (for example `Spotify.exe`) | `AppDisplayName` is `null`; `AppId` is the source AUMID |
| Several sessions with the same app id (for example browser tabs) | first one is `AppId`, others `AppId#2`, `#3`... Ids stay with their session as long as Windows returns the same session object (it did in the live check). |
| Windows only knows the session's position at certain moments | `Position` is as of `TimelineTimestamp`; the module does not guess a newer position |

Windows decides which apps publish media sessions. Apps that do not use the system media controls
are not visible, and the module does not try to detect them in other ways.

## Audio mixer (`AudioMixer`)

What works:

- Active render and capture devices, with their friendly name, which device is the default
  (the Windows "console" role, which is what Sound settings shows), master volume (0..1 scalar)
  and mute.
- Per-application sessions on each device. Each has its session instance id, process id, display
  name, volume, mute and whether it is playing now (`Active`). Expired sessions are left out.
  `DisplayName` is the name the session reports (indirect `@dll,-id` strings are resolved), else the
  process name, else `Process <pid>`. `ProcessName` is the executable name without extension, or
  `null` when it cannot be read (process exited, or the system sounds session, pid 0).
- Setting device volume and mute, and app volume and mute. Volumes outside 0..1 or NaN return
  `Failed` and are not sent. Unknown ids return `Unavailable`.
- Refresh: device added, removed or state changed, default device changed, device volume or mute
  changed, and new app sessions all trigger a re-read. Windows gives no notification this module
  subscribes to for app volume changes made by other programs, or for sessions ending, so the state
  is also re-read every second. `Changed` is raised only when something actually differs.

Limitations:

- **Setting the default device returns `Unsupported`.** Windows has no documented API to change it.
  The only known ways use undocumented interfaces, which this project does not use. The message
  tells the user to change it in Windows Sound settings.
- A device that fails while it is being read (for example unplugged at that moment) is left out of
  that snapshot instead of being shown with made-up values. The next refresh tries again.
- Exclusive-mode streams do not respond to per-app volume (a Windows limitation).
- If Windows stops providing an interface the module needs, reading fails and `Capability` becomes
  Failed with the error. It does not hide sessions silently.

## Privacy

- Read only on this PC. Nothing is stored, logged or sent anywhere. The module has no network code.
- Media titles, artists and album art are personal data. They are kept in memory only while the
  module runs, and only the Spatial host gets them.
- The module never uses the microphone. Capture devices are listed only so the user can see and
  set their volume and mute, which is what Windows Sound settings shows too.
- The live tests print which fields are known, not titles.

## Verification

Unit tests (`dotnet test tests/dotnet/KineForge.Media.Tests`) use test doubles for the Windows
backends. They cover selection, id assignment, command gating, failure mapping, volume validation,
change detection and timeline conversion. They also cover album art encoding with the real Windows
codecs, and IIDs pinned to the SDK headers.

The live tests use the real APIs and need an interactive desktop. Without
`KINEFORGE_LIVE_DESKTOP=1` they are skipped:

```powershell
$env:KINEFORGE_LIVE_DESKTOP=1; dotnet test tests/dotnet/KineForge.Media.Tests --filter Category=LiveDesktop --logger "console;verbosity=detailed"
```

They only read state, and they write each volume and mute back at the value it already has, so
nothing the user hears changes. They do not send play, pause or skip.

Observed on 2026-12-22, Windows 11 26H2 (build 26300.10248):

- Media: one session (Spotify, paused), which Windows reported as current, and `IsCurrent` matched.
  Title, artist and album were known. Art was re-encoded to 100,854 bytes. Position was 2:25 of
  3:25. The controls were play, next, previous, seek and stop.
  `GetSessions` returned the same wrapper object on repeated calls.
- Audio: 3 render and 3 capture devices with names, defaults, volumes and mute. There were 8 app
  sessions (System Sounds on each device, RtkUWP, Unity with pid and process name). Setting device
  volume and mute, and an app volume, to their current values returned Ok. Setting the default
  device returned Unsupported.
- Two defects were found by this check and fixed before commit:
  - A wrong `ISimpleAudioVolume` IID, which showed up as E_NOINTERFACE.
  - `GetCurrentSession` returns a different projection wrapper than `GetSessions`, so sessions are
    now matched by COM identity.

Not yet verified: device hot-plug and default-change notifications, and actually changing audible
volume or playback. Those were not exercised, to avoid disturbing the user.
