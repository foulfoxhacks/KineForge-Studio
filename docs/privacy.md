# Privacy

KineForge runs entirely on your computer. It has no account, no telemetry, no analytics and no
automatic update check.

## Network use

KineForge sends data only where you point it:

| Feature | Destination | Default |
|---|---|---|
| VRChat OSC | `127.0.0.1:9000`, or the IP you enter (Quest standalone) | On |
| Generic OSC skeleton | `127.0.0.1:9020` | Off |
| VMC protocol | `127.0.0.1:39539` | Off |
| Network tracker input | Listens on `127.0.0.1:9010` only | Off |
| Discord Rich Presence | The local Discord app, through its IPC pipe | Off |

Nothing is uploaded anywhere by KineForge itself. Links in the app (documentation, the
repository) open in your browser only when you click them.

## Camera

- Camera frames are processed in memory and immediately discarded.
- No video or images are ever saved, recorded or sent.
- The preview window is off by default.
- Motion Studio recordings contain joint positions, never camera images.

## Body data

- Your height is only what you enter or measure; KineForge never guesses it.
- [Personalization](personalization.md) is off by default, stored only on this computer, and can be
  deleted with one button.

## Stored on your computer

Everything is in your data folder (`%LOCALAPPDATA%\KineForge`, or `data` next to the program in
portable mode): profiles, calibration history, device names, settings, logs, recordings,
plugins and personalization data. Logs contain no camera data. The uninstaller leaves this folder
in place so you do not lose your settings; delete it yourself to remove everything.

## Discord

Presence shows only the tracking state unless you add more. The running game is never shown
unless you turn on **Show which VR app is running**, and **Privacy mode** hides pose, profile and game.

## Support reports

**Diagnostics → Export diagnostics report** writes a zip file for you to attach to a bug report. It
contains logs, engine status and device information. Open it and check it before you share it.
