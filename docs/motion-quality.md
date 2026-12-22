# Motion quality score

KineForge measures how clean the tracked motion is and reports a score from 0 to 100, with the
measurements behind it. The score is shown in Motion Studio (for recordings) and is available live
through the engine's `quality` command. It needs at least one second of data; before that it is
empty rather than a guess.

The score measures **smoothness and reliability of the output**. It cannot measure how close an
estimated joint is to where your real body was, because nothing measured that joint.

## Per joint

For every joint, over all frames where it is valid:

| Measurement | How |
|---|---|
| Position jitter (mm) | RMS of the second difference of position, divided by √6. Zero for constant-velocity motion; equals the noise level for white noise. |
| Rotation jitter (°) | The same for rotation: angle between the actual rotation and the one predicted by repeating the last rotation step. |
| Dropout | The larger of: share of frames the joint was invalid, and share of frames a device that had driven the joint was missing. |
| Confidence consistency | Standard deviation of the joint's confidence. |
| Prediction error (mm) | RMS error of a constant-velocity forecast two frames ahead. |

Each measurement is graded linearly between a *good* value (grade 1) and a *bad* value
(grade 0):

| Measurement | Good | Bad | Weight |
|---|---|---|---|
| Position jitter | 0.5 mm | 6 mm | 35 % |
| Rotation jitter | 0.2° | 3° | 20 % |
| Dropout | 0 | 25 % | 25 % |
| Confidence standard deviation | 0.03 | 0.30 | 20 % |

Joint score = 100 × weighted sum of the grades.

## Overall score

| Component | Weight | Grade |
|---|---|---|
| Joints | 50 % | Average joint score |
| Foot sliding | 20 % | Horizontal movement of a planted foot per second of contact: good 5 mm/s, bad 80 mm/s |
| Prediction | 10 % | Average prediction error: good 2 mm, bad 25 mm |
| Latency | 10 % | Average pipeline latency: good 5 ms, bad 50 ms |
| Calibration | 10 % | 100 when the body is calibrated, 0 when the reference height is used |

A component that could not be measured (for example foot sliding with less than 0.5 s of foot
contact, or latency in a replay without timing data) is left out and the remaining weights are
rescaled. The report shows such components as `null`.

Gaps longer than 0.1 s (a pause or a mode change) reset the frame-to-frame differences so they do
not count as jitter.

Source: `engine/quality/motion_quality.cpp`.
