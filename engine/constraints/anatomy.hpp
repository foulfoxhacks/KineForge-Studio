// KineForge Engine - anatomical constraints. Limits are configurable per profile and avatar.
// Joints measured by a device are never moved; conflicts with them are reported instead.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <array>

#include "skeleton/body.hpp"
#include "skeleton/skeleton.hpp"

namespace kf {

struct AnatomyConfig {
    bool enabled = true;
    float kneeMaxFlexionDeg = 155;     // 0 = straight leg
    float elbowMaxFlexionDeg = 155;
    float spineMaxBendDeg = 40;        // between neighbouring spine segments
    float hipFlexionDeg = 135, hipExtensionDeg = 40, hipAbductionDeg = 60;
    float shoulderGirdle = 0.045f;     // m the shoulder may reach toward a distant hand
    bool detectSelfIntersection = true;
};

enum Intersection : uint32_t { LegsCrossing = 1, LeftArmTorso = 2, RightArmTorso = 4, ArmsCrossing = 8 };

struct AnatomyReport {
    uint32_t clamped = 0;              // joints moved by a limit this frame (bit = Joint)
    uint32_t conflicts = 0;            // measured joints that break a bone length by more than 5 cm
    uint32_t intersections = 0;        // Intersection bits
    float maxLengthError = 0;          // m, over measured limbs
};

using Positions = std::array<Vec3, kJointCount>;

struct TorsoFrame { Vec3 up, right, forward; };

// Enforces limits and bone lengths on every joint whose bit is not set in `measured`.
AnatomyReport applyAnatomy(Positions& p, const BodyProportions& body, const AnatomyConfig& c,
                           uint32_t measured, const TorsoFrame& torso, const Vec3& kneeHint);

// Shortest distance between segments a0-a1 and b0-b1.
float segmentDistance(const Vec3& a0, const Vec3& a1, const Vec3& b0, const Vec3& b1);

}  // namespace kf
