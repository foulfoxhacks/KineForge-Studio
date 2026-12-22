# VRChat setup

KineForge can drive your avatar in VRChat in two ways. Use **one** of them, not both for the same
joints.

| Method | Works with | Notes |
|---|---|---|
| **OSC trackers** (recommended) | VRChat PC | Up to 8 trackers. No SteamVR driver needed. |
| **SteamVR virtual trackers** | VRChat PC through SteamVR | VRChat sees normal SteamVR trackers. See [SteamVR](steamvr.md). |

## OSC trackers on PC

1. In KineForge, open **VRChat OSC** and make sure **Send trackers to VRChat** is on.
   Host `127.0.0.1`, port `9000` (VRChat's default).
2. Choose the tracker slots. The default sends hips and both ankles. Chest, knees and elbows can
   be added; slots are numbered `/tracking/trackers/1` to `8`.
3. Start live tracking (Dashboard → **Start live tracking**).
4. In VRChat: Action Menu → **Options → OSC → Enabled**.
5. Stand straight, look ahead, and press **Calibrate FBT** in the quick menu. Hold still until
   the tracker spheres line up with your avatar, then pull both triggers.

The status line on the VRChat OSC page shows messages per second and send errors. **OSC monitor →
Live** shows the most recent messages, so you can see that data is going out.

### Coordinate conversion

VRChat uses Unity's left-handed coordinates. KineForge converts positions as `(x, y, -z)` and
sends rotations as Euler angles in Unity's ZXY order, in degrees. Trackers below the confidence
threshold (**Minimum confidence to send**, default 0.2) are not sent, so VRChat keeps their last
pose instead of receiving a poor estimate.

### Settings

| Setting | Default | Meaning |
|---|---|---|
| Send rate | 60 Hz | How often trackers are sent. The engine itself runs at its own rate (default 90 Hz). |
| Send head reference | off | Also sends `/tracking/trackers/head` so VRChat can align the tracker space to the headset. |
| Send as OSC bundles | off | Groups each frame into one UDP packet. |

## Quest standalone

VRChat running natively on a Quest accepts OSC trackers over Wi-Fi: set the **Host** to the
headset's IP address and keep port 9000. The PC and the headset must be on the same network.

What works in this mode depends on where the data comes from:

| Source | Quest standalone |
|---|---|
| Physical trackers through network input (for example SlimeVR) | Works: the trackers are relayed to the headset. |
| Estimation from the headset and controllers | **Not available.** KineForge reads the headset pose through SteamVR on the PC, which a standalone session does not have. |
| Webcam tracking | **Not available** for the same reason: the camera skeleton is anchored to the headset pose. |

For estimation on a Quest, play VRChat through PC VR (Link, Air Link, Steam Link or Virtual
Desktop) with SteamVR running.

## SteamVR trackers in VRChat

If you prefer SteamVR trackers, turn **Send trackers to VRChat** off, enable SteamVR output (see
[SteamVR](steamvr.md)) and calibrate in VRChat as usual. VRChat will show the `KF-<Joint>`
trackers (for example `KF-Hips`).

## Other outputs on this page

The VRChat OSC page also has two outputs for other software. Both are off by default.

| Output | Default target | Format |
|---|---|---|
| **Generic skeleton OSC** | `127.0.0.1:9020`, 90 Hz | One bundle per frame with `/kineforge/joint/<Joint>` and 8 floats: `px py pz qw qx qy qz confidence` (meters, right-handed, Y up). Joints without a valid pose are left out. This is the same format the network input accepts, so two KineForge PCs can be chained. |
| **VMC protocol** | `127.0.0.1:39539`, 60 Hz | `/VMC/Ext/OK`, `/VMC/Ext/T`, `/VMC/Ext/Root/Pos` and `/VMC/Ext/Bone/Pos` with Unity humanoid bone names, for VMC-compatible apps. |

## Troubleshooting

- **Nothing moves in VRChat:** check that OSC is enabled in VRChat, the status line shows messages
  per second, and the Dashboard shows *Live tracking* with *Headset tracking*.
- **Trackers are offset or rotated:** recalibrate FBT in VRChat while standing straight. In
  KineForge run standing calibration first so your height is right.
- **Another OSC app stops working:** VRChat accepts OSC from several senders, but only one app
  can *listen* on port 9001. KineForge does not listen there.

More in [Troubleshooting](troubleshooting.md).
