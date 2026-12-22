# Personalization

Personalization is **optional and off by default**. It lets KineForge learn how your body differs
from its general model, using sessions where you wear trackers, and apply that correction on days
you play without them.

## What is learned

While a physical tracker measures your hips or chest, KineForge records the average difference
between the measured position and its estimate, separately for each pose (standing, sitting, and
so on). Later, when no tracker is present, the estimate for that pose is shifted by the learned
difference.

- Nothing is applied until at least 450 samples (about 5 seconds at 90 Hz) exist for a pose.
- A correction is limited to 10 cm.
- Corrections fade in and out when the pose changes, so there are no jumps.

## Turning it on

On the **Estimation** page under **Personalization**:

1. **Learn while trackers are on**: collect data during sessions with trackers.
2. **Use what was learned**: apply the corrections when trackers are absent.

You can learn without applying, to collect data first.

## Where it is stored

The model is a few numbers in `personalization.json` in your data folder. It never leaves your
computer. It is not part of exported profiles or of **Settings → Back up**; copy the file yourself if
you want to keep it.

## Deleting it

Press **Delete personalization data** on the Estimation page, or delete `personalization.json` while
KineForge is closed.
