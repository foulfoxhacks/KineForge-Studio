# SteamVR virtual trackers

KineForge includes a SteamVR driver (`driver_kineforge.dll`) that shows selected joints as
ordinary SteamVR trackers. Any SteamVR game that supports trackers can use them, including
VRChat on PC.

You do **not** need the driver for VRChat OSC trackers. See [VRChat](vrchat.md).

## Register the driver

Either tick **Register the SteamVR driver** in the installer, or open the **SteamVR** page in
KineForge and press **Register driver**. Then restart SteamVR.

Registration uses SteamVR's own `vrpathreg` tool, which adds one entry to
`%LOCALAPPDATA%\openvr\openvrpaths.vrpath`. KineForge changes no other SteamVR file. The
uninstaller and **Unregister driver** remove only entries that point into the KineForge folder.

## Choose the joints

On the **SteamVR** page:

1. Turn on **Publish virtual trackers to SteamVR**.
2. Tick the joints to publish. The default is hips and both ankles. Each joint appears as a
   tracker with the serial number `KF-<Joint>`, for example `KF-Hips` or `KF-LeftAnkle`.
3. Start live tracking.

The **Live** line shows whether the driver is connected and how many trackers are active.

## Safety rules the driver follows

- Only **live** tracking is published. In simulation or replay the trackers stay idle, so demo
  motion never reaches a game.
- If the engine stops or crashes, the trackers report an invalid pose within 250 ms instead of
  freezing in place.
- KineForge ignores its own `KF-` trackers when it reads SteamVR devices, so there is no feedback
  loop.

## Tracker roles

SteamVR may ask you to assign a role to each new tracker (**SteamVR → Settings → Controllers →
Manage Trackers**). Set `KF-Hips` to *Waist*, `KF-LeftAnkle` to *Left Foot* and so on. VRChat
reads these roles.

## Troubleshooting

- **The trackers don't appear:** check the SteamVR page says *Registered*, restart SteamVR, and
  make sure the driver is enabled in **SteamVR → Settings → Startup / Shutdown → Manage Add-ons**.
- **The trackers appear but don't move:** KineForge must be in *Live tracking* with a tracked
  headset.
- **Two sets of legs in VRChat:** you are sending the same joints over OSC and SteamVR. Turn one
  of them off.
