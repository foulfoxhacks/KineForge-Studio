# Calibration

All calibration is on the **Calibration** page. Results are saved into the active profile and
listed under **History**.

KineForge never invents your measurements. Your height is either entered by you, measured with
the headset, or shown as the 1.70 m reference and marked *not calibrated*.

| Calibration | How | Needs |
|---|---|---|
| **Height** | Type your height in cm (100-240) and press **Set height**. | Nothing |
| **Standing height** | Stand straight, look ahead, keep still for 1.5 s. Your height is computed from eye height. | Tracked headset |
| **Floor** | Rest one controller on the floor, press **Calibrate floor**. | A controller |
| **Arm span** | Hold both arms straight out to the sides (T-pose), press **Calibrate arm span**. | Both controllers |
| **Tracker offsets** | Wear your trackers, stand in a neutral pose, press **Record offsets**. | Headset and assigned trackers |
| **Camera facing** | Face the camera, press **Align facing**. | Headset, running camera |
| **Camera precise** | Move both controllers around your body for 8 s. | Headset, controllers, running camera |

Limb lengths are derived from your height with standard body proportions. If your avatar's arms
or legs look too long or short, adjust **Estimation → Body proportions**, or import an
[avatar profile](avatar-profiles.md) made with the Creator Suite.

## Order that works well

1. Height (standing measurement or typed).
2. Floor.
3. Tracker offsets, if you use trackers.
4. Camera alignment, if you use a camera.
5. **Calibrate FBT** in VRChat last.

Buttons that need a headset pose are disabled while no headset is tracked.
