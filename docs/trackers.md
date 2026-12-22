# Physical trackers and SlimeVR

Real trackers always take priority over estimation for the joints they measure. KineForge
estimates only what no tracker covers, so a single hip tracker already improves the legs.

## SteamVR trackers (Vive, Tundra and others)

1. Pair the trackers in SteamVR as usual.
2. In KineForge open **Physical Trackers** and make sure **Read SteamVR devices** and
   **Use SteamVR trackers for body joints** are on.
3. Open **Devices**. Every tracker is listed with its model, state and battery. Choose the body
   part in **Body assignment**.
   - Without an assignment, KineForge uses the role set in **SteamVR → Manage Trackers**.
   - An assignment in KineForge overrides that role for KineForge only.
4. Stand in a neutral pose and run **Calibration → Tracker offsets → Record offsets**. This
   records where each tracker sits relative to its joint, so a tracker on the top of your foot
   still drives the ankle correctly.

## SlimeVR

There are two ways to use SlimeVR trackers.

**A. Through SteamVR (recommended).** Let SlimeVR Server create SteamVR trackers with its own
driver. They then appear on the Devices page like any other SteamVR tracker.

**B. Over the network.** In SlimeVR Server go to **Settings → OSC → VRChat**, set the address to
`127.0.0.1` and the port to KineForge's network input port (default **9010**, not VRChat's 9000).
In KineForge enable **Physical Trackers → Listen for network trackers**. Choose *imu* under
**Treat VRChat-format data as** if your sender provides rotation only.

> Network input has been tested with generated OSC packets. It has not yet been verified with
> physical SlimeVR hardware; please report your results.

## Network input format

The network input listens on UDP `127.0.0.1` only. It accepts three kinds of OSC messages:

| Address | Arguments | Meaning |
|---|---|---|
| `/tracking/trackers/<1-8>/position` and `/rotation` | 3 floats each | VRChat tracker format (Unity coordinates, Euler ZXY degrees). Slot N maps to the joint in VRChat slot N. |
| `/kineforge/joint/<Joint>` | `px py pz qw qx qy qz [confidence]` | A tracker for one joint, KineForge coordinates (meters, right-handed, Y up). |
| `/kineforge/imu/<Joint>` | `qw qx qy qz [confidence]` | Rotation only. IMUs cannot measure absolute position, so KineForge never takes one from them. |

`<Joint>` is one of `Head`, `Neck`, `UpperChest`, `Chest`, `Hips`, `LeftShoulder`, `LeftElbow`,
`LeftHand`, `RightShoulder`, `RightElbow`, `RightHand`, `LeftKnee`, `LeftAnkle`, `LeftFoot`,
`RightKnee`, `RightAnkle`, `RightFoot`. The older `/fbs/joint/...` and `/fbs/imu/...` addresses from
FullBody Studio still work.

## How sources are combined

Every device has its own buffer and a reliability score. Per joint, KineForge weighs trackers
(default weight 10), IMUs (4) and the camera (1). A reliable tracker suppresses camera data for its
joint. IMU yaw drift is corrected over time against a tracker on the same joint; **Estimation → IMU yaw reset**
resets it while you face forward. You can force a source
per joint under **Estimation → Per-joint source**.

When a tracker drops out, the joint holds briefly, then fades back to the estimate, and blends
back in smoothly when the tracker returns. The **Diagnostics** page lists every loss and recovery.
