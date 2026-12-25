# Troubleshooting

Start with the **Dashboard**: it lists current warnings. **Diagnostics** shows the engine rate,
latency, the source of every joint and a list of tracking losses and recoveries.

## Installing and starting

| Problem | Fix |
|---|---|
| "Windows protected your PC" | The installer is not code-signed yet. Check the SHA-256 against `checksums.txt`, then **More info → Run anyway**. |
| Nothing happens when starting KineForge | Only one instance runs at a time. A window may already be open or minimized: check the taskbar. |
| "KineForge.Engine.exe not found" or the engine keeps stopping | Reinstall. Antivirus software sometimes quarantines `KineForge.Engine.exe`; restore it and add an exception. Logs are in `logs\` in the data folder. |
| KineForge closed unexpectedly | Studio, Spatial, Presence and Browser write `<app>-crash-<time>.log` to `logs\` in the data folder (the newest 20 are kept). It contains the error and version numbers only. Attach it, or a diagnostics report, to an issue. |
| The setup guide shows every time | Finish it or press **Skip setup**. It can be opened again from Settings. |

## Headset and SteamVR

| Problem | Fix |
|---|---|
| Dashboard says *No headset* | Start SteamVR first and make sure the headset is tracked (green in SteamVR). |
| Legs stay still | Live tracking must be started. In simulation the skeleton moves only in KineForge. |
| The avatar sinks into the floor or floats | Run **Calibration → Floor**, then recalibrate in VRChat. |
| Legs too long or too short | Set your real height (**Calibration**), or adjust **Estimation → Body proportions**. |
| KineForge trackers missing in SteamVR | See [SteamVR](steamvr.md#troubleshooting). |

## VRChat

| Problem | Fix |
|---|---|
| Nothing moves in VRChat | Enable OSC in VRChat's Action Menu. On the VRChat OSC page the status should show messages per second. |
| Trackers offset after calibrating | Stand straight and still while VRChat calibrates. Run KineForge's standing calibration first. |
| Two sets of trackers | You are sending the same joints over OSC and SteamVR. Turn one off. |
| Quest standalone: legs don't move | Estimation and camera tracking need PC VR. See [VRChat](vrchat.md#quest-standalone). |

## Estimation behaviour

| Problem | Try |
|---|---|
| Feet slide | Keep **Lock planted feet** on; lower **Contact speed** slightly. |
| Body turns when looking around | Increase **Head-turn deadzone**. |
| Sits down when crouching | Turn off **Allow automatic sitting detection**, or force a pose mode. |
| Motion lags | Lower **Smoothing**; add a little **Prediction** (10-20 ms). |
| Jitter | Raise **Smoothing**. Check the [quality score](motion-quality.md) in Motion Studio to compare settings. |

## Trackers and camera

| Problem | Fix |
|---|---|
| A tracker drives the wrong joint | Assign it on the **Devices** page. |
| Tracker joints are offset | **Calibration → Record offsets** in a neutral pose. |
| Network input: "cannot listen on UDP" | Another program uses the port. Change the port on both sides. |
| Camera: "No person" | Step back so your whole body is visible; improve lighting. |
| Camera joints in the wrong place | Run camera alignment (**Calibration → Precise alignment**). |
| Camera uses a lot of CPU | Lower the resolution or frame rate; try **GPU inference**. |

## Reporting a problem

1. **Diagnostics → Export diagnostics report…** It contains status, settings and logs, no camera
   images or account data. Check it before you share it.
2. Open an issue on [GitHub](https://github.com/foulfoxhacks/KineForge-Studio/issues) with the
   report, your headset, trackers and Windows version, and what you expected to happen.
