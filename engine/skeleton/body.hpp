// KineForge - body proportions.
// Segment lengths are either measured during calibration or derived from the user's own
// height with published anthropometric ratios (Drillis & Contini, 1966). If the user has
// never entered or measured a height, `heightSource` stays Reference and the UI must say so.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include "mathematics/math.hpp"

namespace kf {

enum class HeightSource : uint8_t { Reference = 0, UserEntered = 1, Measured = 2 };

struct BodyProportions {
    float height = 1.70f;           // standing height, meters
    HeightSource heightSource = HeightSource::Reference;

    // Segment lengths (meters). Call deriveFromHeight() or set from measurement.
    float eyeHeight = 0, eyeToNeckDown = 0, eyeToNeckBack = 0;
    float neckToUpperChest = 0, upperChestToChest = 0, chestToHips = 0;
    float shoulderHalfWidth = 0, hipHalfWidth = 0;
    float upperArm = 0, forearm = 0;
    float thigh = 0, shin = 0, ankleHeight = 0, footLength = 0;

    // Fine adjustment multipliers set in the calibration UI (1 = no change).
    float armScale = 1, legScale = 1, torsoScale = 1, shoulderScale = 1, hipScale = 1;

    void deriveFromHeight(float h) {
        height = h;
        eyeHeight = 0.936f * h;
        eyeToNeckDown = 0.135f * h;   // neck pivot ~0.80 H: hips land at ~0.52 H, legs slightly flexed
        eyeToNeckBack = 0.045f * h;
        neckToUpperChest = 0.070f * torsoScale * h;
        upperChestToChest = 0.075f * torsoScale * h;
        chestToHips = 0.145f * torsoScale * h;
        shoulderHalfWidth = 0.1295f * shoulderScale * h;
        hipHalfWidth = 0.050f * hipScale * h;
        upperArm = 0.186f * armScale * h;
        forearm = 0.146f * armScale * h;
        thigh = 0.245f * legScale * h;
        shin = 0.246f * legScale * h;
        ankleHeight = 0.039f * h;
        footLength = 0.152f * h;
    }
    float spineLength() const { return neckToUpperChest + upperChestToChest + chestToHips; }
    float legLength() const { return thigh + shin + ankleHeight; }
    float armLength() const { return upperArm + forearm; }
    bool isCalibrated() const { return heightSource != HeightSource::Reference; }

    static BodyProportions reference() {
        BodyProportions b;
        b.deriveFromHeight(1.70f);
        return b;
    }
};

}  // namespace kf
