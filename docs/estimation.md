# Estimation settings

The **Estimation** page controls how KineForge infers joints that no device measures. Changes
apply immediately to the active profile. The defaults suit most people; change one thing at a time
and watch the **Live Tracking** view.

## How estimation works

From the headset (and controllers) KineForge knows where your head and hands are. Each frame it:

1. **Detects your pose** (standing, walking, running, crouching, squatting, kneeling, sitting,
   cross-legged, reclining, lying on the back, front or either side) from head height, head
   orientation and motion. A pose must hold for **Pose change delay** before it switches, and the
   body blends between layouts over **Pose blend time**.
2. **Places the hips** under the head, offset for leaning (**Hip counterbalance**) and turned to
   follow the head only beyond **Head-turn deadzone**, so looking around does not twist the body.
3. **Solves the spine** between head and hips with FABRIK, and the arms and legs with two-bone
   inverse kinematics.
4. **Steps the feet** procedurally: when the body moves more than **Step trigger distance** from
   where a foot stands, that foot takes a step.
5. **Applies foot contact and joint limits**, then filters the result.

Any joint measured by a tracker, IMU or camera replaces the estimate for that joint, and the
rest of the body is solved around it.

## Settings

### Smoothing and latency

| Setting | Default | Effect |
|---|---|---|
| Smoothing | 0.35 | Higher is steadier but lags more. 0 turns filtering off. |
| Prediction | 0 ms | Extrapolates the headset to hide latency. It stops after 120 ms without data. |
| Engine rate | 90 Hz | Internal solve rate. Outputs have their own send rates. |

### Body orientation and balance

| Setting | Default | Effect |
|---|---|---|
| Head-turn deadzone | 30° | How far you can turn your head before the hips turn too. |
| Hip counterbalance | 0.55 | How much the hips move back when you lean forward. |
| Estimate elbows | on | Bends elbows from controller positions. |

### Feet and stepping

| Setting | Default | Effect |
|---|---|---|
| Step trigger distance | 0.22 m | How far the body moves before a foot steps. |
| Step duration | 0.28 s | How long one step takes. |
| Step height | 0.07 m | How high the foot lifts. |
| Floor offset | 0 m | Set by floor calibration. |
| Seat height | 0.45 m | Used when sitting. |
| Knee steadiness | 0.6 | Stops knees swinging when you turn or step. |

### Ground contact and foot locking

A tracked foot that is low and slow is pinned to the floor so it does not slide. The lock is
released when the foot lifts above **Release height**, moves faster than **Release speed**, or
drifts more than **Release distance**. Feet with low confidence are never locked.

### Joint limits

Keeps estimated joints inside a human range: knee and elbow bend, spine bend per segment, hip
forward, backward and sideways range, and shoulder reach. Joints measured by a device are never
moved by limits. An [avatar profile](avatar-profiles.md) can bring its own limits.

### Loss recovery

When a device disappears, its last pose is held for **Hold last pose** (shown as *Predicted*),
then blended into the estimate over **Blend to estimate** (shown as *Reconstructed*). When the
device returns, it blends back in over **Blend back to device**.

### Synchronization

Devices that update slower than the engine (for example a 30 fps camera) are shown up to
**Maximum added delay** late so their motion can be interpolated. Full-rate devices are never
delayed. **IMU drift correction** slowly aligns an IMU's heading to a tracker on the same joint;
0 turns it off.

### Personalization

Optional and off by default. See [Personalization](personalization.md).

### Pose detection

| Setting | Effect |
|---|---|
| Pose mode | `auto`, or force `standing`, `sitting` or `lying` when auto guesses wrong. |
| Allow automatic sitting | Off keeps you standing when you are only crouched and still. |

### Body proportions

Scales relative to the proportions derived from your height. Leave them at 1.00 unless the avatar
looks wrong, or import an avatar profile from the Creator Suite (**Profiles → Import avatar
profile**).

### Sensor fusion and per-joint source

Relative trust between trackers, IMUs and the camera, and how long a silent source is still used.
Per joint you can choose `auto` (best available), `estimate` (ignore devices), `tracker` or
`camera` (prefer that source), or `disabled`.
