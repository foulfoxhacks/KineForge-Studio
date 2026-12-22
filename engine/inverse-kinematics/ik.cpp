// SPDX-License-Identifier: Apache-2.0
#include "inverse-kinematics/ik.hpp"

#include <vector>

namespace kf {

TwoBoneResult solveTwoBone(const Vec3& root, const Vec3& target, const Vec3& pole, float a, float b) {
    TwoBoneResult r{};
    Vec3 toTarget = target - root;
    float d = length(toTarget);
    const float maxReach = (a + b) * 0.9995f;
    const float minReach = std::fabs(a - b) + 1e-4f;
    Vec3 dir = normalize(toTarget, {0, -1, 0});
    r.reached = d <= maxReach && d >= minReach;
    d = std::clamp(d, minReach, maxReach);
    r.end = root + dir * d;

    // Distance along dir to the foot of the mid joint and the bend radius.
    float x = (a * a - b * b + d * d) / (2.0f * d);
    float h = std::sqrt(std::max(0.0f, a * a - x * x));

    Vec3 bend = projectOnPlane(pole - root, dir);
    if (lengthSq(bend) < 1e-10f) {
        // Pole is colinear with the limb: pick any perpendicular deterministically.
        bend = projectOnPlane(Vec3{0, 0, -1}, dir);
        if (lengthSq(bend) < 1e-10f) bend = projectOnPlane(Vec3{1, 0, 0}, dir);
    }
    bend = normalize(bend);
    r.mid = root + dir * x + bend * h;
    return r;
}

float solveFabrik(std::span<Vec3> p, std::span<const float> len, const Vec3& target, int maxIt, float tol) {
    const size_t n = p.size();
    if (n < 2 || len.size() < n - 1) return 0.0f;
    const Vec3 root = p[0];
    float total = 0;
    for (size_t i = 0; i + 1 < n; ++i) total += len[i];

    if (distance(root, target) >= total) {
        Vec3 dir = normalize(target - root);
        for (size_t i = 0; i + 1 < n; ++i) p[i + 1] = p[i] + dir * len[i];
        return distance(p[n - 1], target);
    }
    float err = distance(p[n - 1], target);
    for (int it = 0; it < maxIt && (it == 0 || err > tol); ++it) {   // always one pass: the guess may violate lengths
        // Backward pass
        p[n - 1] = target;
        for (size_t i = n - 1; i > 0; --i) {
            Vec3 dir = normalize(p[i - 1] - p[i]);
            p[i - 1] = p[i] + dir * len[i - 1];
        }
        // Forward pass
        p[0] = root;
        for (size_t i = 0; i + 1 < n; ++i) {
            Vec3 dir = normalize(p[i + 1] - p[i]);
            p[i + 1] = p[i] + dir * len[i];
        }
        err = distance(p[n - 1], target);
    }
    return err;
}

Vec3 enforceHingeSide(const Vec3& root, const Vec3& mid, const Vec3& end, const Vec3& hintDir) {
    Vec3 axis = normalize(end - root);
    Vec3 foot = root + axis * dot(mid - root, axis);
    Vec3 off = mid - foot;
    Vec3 hint = projectOnPlane(hintDir, axis);
    if (dot(off, hint) < 0) return foot - off;
    return mid;
}

Quat basisFromUpForward(const Vec3& up, const Vec3& forwardHint) {
    Vec3 u = normalize(up, {0, 1, 0});
    Vec3 f = projectOnPlane(forwardHint, u);
    if (lengthSq(f) < 1e-8f) f = projectOnPlane(Vec3{0, 0, -1}, u);
    if (lengthSq(f) < 1e-8f) f = projectOnPlane(Vec3{0, -1, 0}, u);
    return lookRotation(normalize(f), u);
}

}  // namespace kf
