// KineForge - calibration routines. Everything here measures; nothing invents values.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <span>
#include <string>

#include "skeleton/body.hpp"

namespace kf {

struct CalibrationResult {
    bool ok = false;
    std::string message;
};

// Accumulates HMD samples while the user stands straight; height = eye height / 0.936.
class StandingCalibrator {
public:
    void reset() { n_ = 0; sumY_ = 0; minY_ = 1e9f; maxY_ = -1e9f; sumYaw_ = {}; }
    void addSample(const Vec3& hmdPos, const Quat& hmdRot, float floorY);
    // Requires >= 45 samples with < 3 cm head motion. Fills body on success.
    CalibrationResult finish(BodyProportions& body, float* forwardYaw) const;
    int samples() const { return n_; }
private:
    int n_ = 0;
    float sumY_ = 0, minY_ = 1e9f, maxY_ = -1e9f;
    Vec3 sumYaw_;
};

// Floor: the user rests a controller on the floor; returns the floor offset (meters).
CalibrationResult calibrateFloor(const Vec3& controllerPos, float controllerRadius, float* floorOffset);

// Arm span from a T-pose: both controller positions + current body -> arm scale.
CalibrationResult calibrateArmSpan(const Vec3& left, const Vec3& right, BodyProportions& body);

// Validation of a body against plausible human ranges (rejects obvious input errors).
CalibrationResult validateBody(const BodyProportions& body);

// Rigid alignment (rotation + translation, optional uniform scale) between corresponding
// point sets using Horn's closed-form quaternion method. Used for camera->VR alignment.
struct RigidAlignment {
    Quat rotation;
    Vec3 translation;
    float scale = 1;
    float rmsError = 0;
    bool ok = false;
    Vec3 apply(const Vec3& p) const { return rotate(rotation, p * scale) + translation; }
};
RigidAlignment alignPointSets(std::span<const Vec3> source, std::span<const Vec3> target, bool withScale);

}  // namespace kf
