# Getting started

## 1. Install

1. Download `KineForge-Setup-x64.exe` from the
   [Releases page](https://github.com/foulfoxhacks/KineForge-Studio/releases).
2. Optional: check the download. In PowerShell run
   `Get-FileHash .\KineForge-Setup-x64.exe` and compare the result with `checksums.txt`.
3. Run the installer. It installs for your Windows user only and does not need administrator
   rights. The default folder is `%LOCALAPPDATA%\Programs\KineForge`.
   - The installer is not code-signed yet. If SmartScreen says "Windows protected your PC", choose
     **More info → Run anyway**.
   - **Register the SteamVR driver** is only offered when SteamVR is installed. You only need it if
     you want KineForge trackers in SteamVR games; VRChat works over OSC without it.

**Portable alternative:** unzip `KineForge-Portable-x64.zip` anywhere and run `KineForge.exe`.
Portable mode keeps all settings in a `data` folder next to the program.

### Requirements

- Windows 10 version 1809 or newer, or Windows 11, 64-bit.
- For estimation on PC: SteamVR and a PC VR headset (including Quest through Link, Air Link,
  Steam Link or Virtual Desktop) with two controllers.
- Optional: SteamVR or SlimeVR trackers, a webcam, Discord.

## 2. The setup guide

KineForge opens an 8-step setup guide the first time it starts. You can skip it and run it again
later from **Settings → Run the setup guide again**.

1. **Welcome.** What KineForge does, and what estimation cannot do.
2. **System check.** Whether the tracking engine, SteamVR, your headset, the SteamVR driver,
   cameras and Discord were found. Nothing here is required to continue.
3. **Your setup.** Choose a starting profile: headset and controllers only, headset plus some
   trackers, a full tracker set, or headset plus webcam.
4. **Body.** Enter your height, or measure it with the headset. If you skip this, a 1.70 m
   reference is used and clearly marked as not calibrated. KineForge never guesses your height.
5. **Outputs.** VRChat over OSC, SteamVR virtual trackers, Discord Rich Presence.
6. **Calibrate.** Standing calibration and floor calibration (needs the headset to be tracked).
7. **Test.** A live view of your skeleton, or a clearly labelled demo.
8. **Finish.**

## 3. Your first session

1. Start SteamVR and put on your headset.
2. In KineForge press **Start live tracking** on the Dashboard.
3. In VRChat open the Action Menu → **Options → OSC → Enabled**.
4. Stand straight and use **Calibrate FBT** in VRChat's quick menu.

See [VRChat setup](vrchat.md) for details and for Quest standalone.

To try KineForge without a headset, press **Run simulation (demo)**. The skeleton then plays
generated motion that is clearly labelled as a demo. Simulated motion is never sent to SteamVR.

## The pages

| Page | Use it for |
|---|---|
| Dashboard | Engine state, outputs, warnings, a small live view |
| Live Tracking | The 3D skeleton: orbit, zoom, select joints, trails, record |
| Calibration | Height, floor, arm span, tracker offsets, camera alignment |
| Devices | Everything SteamVR reports; assign trackers to body parts |
| Estimation | How untracked joints are inferred ([guide](estimation.md)) |
| Camera Tracking | Webcam tracking ([guide](camera.md)) |
| Physical Trackers | SteamVR trackers, SlimeVR, network input ([guide](trackers.md)) |
| SteamVR | Driver registration and virtual trackers ([guide](steamvr.md)) |
| VRChat OSC | Tracker slots, host and port, OSC monitor ([guide](vrchat.md)) |
| Discord | Rich Presence ([guide](discord.md)) |
| Motion Studio | Record, replay, analyse and export ([guide](motion-studio.md)) |
| Profiles | Saved configurations: activate, duplicate, import, export |
| Diagnostics | Performance, joint sources, tracking events, support report |
| Extensions | Plugins and their permissions ([guide](plugins.md)) |
| Settings | Startup behaviour, data folder, backup and restore |

Settings apply immediately to the active profile and the running engine; there is no Apply button.

## Where your data lives

| Install type | Folder |
|---|---|
| Installed | `%LOCALAPPDATA%\KineForge` |
| Portable | `data` next to `KineForge.exe` |

It contains `kineforge.db` (profiles, calibration history, device names), `settings.json`,
`discord.json`, `active-profile.json`, `logs\`, `recordings\`, `backups\` and `plugins\`.
**Settings → Back up** writes the database, `settings.json`, `discord.json` and the active profile
to one zip file. Logs, recordings, plugins and personalization data are not included.

Setting the environment variable `KINEFORGE_DATA_DIR` moves the data folder; this is meant for
testing.

## Updating

Run the newer installer over the existing installation. Profiles, calibration and recordings are
kept. Built-in profiles added by the new version appear automatically; existing profiles,
including built-in ones you edited, are kept and upgraded to the new profile format.

## Uninstalling

Use **Settings → Apps → KineForge → Uninstall** in Windows, or the Start menu entry. The
uninstaller removes the program and any SteamVR driver registration that points into the
installation. Your data in `%LOCALAPPDATA%\KineForge` is kept; the uninstaller tells you where it
is so you can delete it yourself.
