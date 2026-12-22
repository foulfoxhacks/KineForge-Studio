// KineForge - inverse kinematics solvers.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <span>

#include "mathematics/math.hpp"

namespace kf {

struct TwoBoneResult {
    Vec3 mid;       // elbow / knee
    Vec3 end;       // reached end effector (clamped to max reach)
    bool reached;   // false when target was out of reach and got clamped
};

// Analytic two-bone IK (law of cosines). `pole` is a world point the mid joint bends toward.
// Bone lengths are always preserved exactly; unreachable targets are clamped along the
// root->target line (minus a small epsilon to avoid a fully locked, singular joint).
TwoBoneResult solveTwoBone(const Vec3& root, const Vec3& target, const Vec3& pole,
                           float upperLen, float lowerLen);

// FABRIK solver for an articulated chain. `points` holds the joint positions (in/out);
// lengths[i] is the distance between points[i] and points[i+1].
// The root (points[0]) stays fixed; the last point is pulled to `target`.
// Returns the remaining end-effector error in meters.
float solveFabrik(std::span<Vec3> points, std::span<const float> lengths, const Vec3& target,
                  int maxIterations = 16, float tolerance = 1e-4f);

// Hinge constraint: keep a mid joint on the side of the root->end line indicated by `hintDir`
// (e.g. knees bend forward, elbows bend down/back). Mirrors the mid joint if it flipped.
Vec3 enforceHingeSide(const Vec3& root, const Vec3& mid, const Vec3& end, const Vec3& hintDir);

// Build a rotation whose local +Y points along `up` and whose local -Z is as close as
// possible to `forwardHint` (used to give bones/trackers a stable orientation).
Quat basisFromUpForward(const Vec3& up, const Vec3& forwardHint);

}  // namespace kf
