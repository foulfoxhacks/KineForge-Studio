# Discord Rich Presence

KineForge can show your tracking state on your Discord profile. It is **off by default**.

## Turn it on

Open **Discord** and turn on **Show KineForge activity on Discord**. There is nothing else to set up:
KineForge connects to the Discord desktop app on this computer through Discord's local IPC
pipe. It does not use your Discord account, token or the internet directly.

Presence runs in a separate process (`KineForge.Presence.exe`). Tracking is not affected if
Discord is closed, restarted or not installed.

## What is shown

By default only the tracking state (for example *Tracking active* or *Calibrating*) and the
engine rate. You can change the two text lines with templates:

| Variable | Value |
|---|---|
| `{state}` | Tracking state |
| `{mode}` | Engine mode; *Simulation (demo)* when the demo is running |
| `{pose}` | Detected pose (standing, sitting, ...) |
| `{profile}` | Active profile name |
| `{app}` | The running SteamVR game. Only filled when **Show which VR app is running** is on (off by default). |
| `{trackers}` | Number of active trackers |
| `{rate}` | Engine rate in Hz |

**Privacy mode** hides the pose, profile and game even when templates use them.

## Images and your own application

KineForge ships with its own Discord application ID. Images in Rich Presence must be uploaded to
the Discord application that shows them, so the large and small image keys only work with art
that exists in that application. You can also use an `https://` image URL.

To use your own name and artwork, create an application in the
[Discord Developer Portal](https://discord.com/developers/applications), upload your images under
**Rich Presence → Art Assets**, then turn on **Use my own Discord application (advanced)**, paste its application ID
(17-20 digits) and enter your asset keys.

## Troubleshooting

- **Nothing appears:** Discord must be the desktop app (not the browser), running as the same
  Windows user, with **Settings → Activity Privacy → Share your detected activities** on.
- **Images are missing:** the asset key must exist in the application that is used. Keys are
  lowercase letters, digits, `_` and `-`.
