# KineForge documentation

Start with **[Getting started](getting-started.md)**. It takes you from installing to seeing your
avatar's legs move in VRChat.

## Using KineForge

| Guide | What it covers |
|---|---|
| [Getting started](getting-started.md) | Install, the setup guide, first session, where your data lives, uninstalling |
| [VRChat](vrchat.md) | OSC trackers on PC, SteamVR trackers in VRChat, Quest standalone, calibrating in game |
| [SteamVR virtual trackers](steamvr.md) | Registering the driver, choosing joints, tracker roles |
| [Physical trackers and SlimeVR](trackers.md) | SteamVR trackers, SlimeVR, network OSC input, assignments |
| [Camera tracking](camera.md) | Webcam setup, alignment, privacy |
| [Calibration](calibration.md) | Height, floor, arm span, tracker offsets, camera alignment |
| [Estimation settings](estimation.md) | What each setting on the Estimation page does |
| [Motion Studio](motion-studio.md) | Recording, replay, analysis, comparison and export |
| [Motion quality score](motion-quality.md) | How the score and its components are measured |
| [Personalization](personalization.md) | Optional learned corrections, how to delete them |
| [Discord Rich Presence](discord.md) | Turning it on, templates, privacy mode |
| [Creator Suite for Unity](creator-suite.md) | Preparing VRChat avatars for full-body tracking |
| [Avatar profiles](avatar-profiles.md) | The `.kfavatar.json` format shared by the Creator Suite and Studio |
| [Plugins](plugins.md) | Installing plugins and what their permissions mean |
| [Privacy](privacy.md) | What KineForge stores, sends and never collects |
| [Troubleshooting](troubleshooting.md) | Common problems and fixes |
| [Moving from FullBody Studio](migration.md) | The automatic one-time import |

## Developing KineForge

| Guide | What it covers |
|---|---|
| [Building from source](building.md) | Toolchain, build scripts, tests |
| [Architecture](architecture.md) | Processes, data flow, coordinate conventions |
| [IPC protocol](../schemas/ipc-protocol.md) | Control pipe and shared memory layouts |
| [Plugin SDK](plugins.md#writing-a-plugin) | Writing an out-of-process plugin |
| [Feature status](feature-status.md) | What is implemented, verified, partial or planned |
| [Releasing](releasing.md) | Producing and publishing a release |
