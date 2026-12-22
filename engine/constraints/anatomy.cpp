// SPDX-License-Identifier: Apache-2.0
#include "constraints/anatomy.hpp"

#include "inverse-kinematics/ik.hpp"

namespace kf {

float segmentDistance(const Vec3& p1, const Vec3& q1, const Vec3& p2, const Vec3& q2) {
    // Ericson, Real-Time Collision Detection, 5.1.9.
    const Vec3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
    const float a = dot(d1, d1), e = dot(d2, d2), f = dot(d2, r);
    float s = 0, t = 0;
    if (a <= 1e-9f && e <= 1e-9f) return length(r);
    if (a <= 1e-9f) t = clamp01(f / e);
    else {
        const float c = dot(d1, r);
        if (e <= 1e-9f) s = clamp01(-c / a);
        else {
            const float b = dot(d1, d2), den = a * e - b * b;
            if (den > 1e-9f) s = clamp01((b * f - c * e) / den);
            t = (b * s + f) / e;
            if (t < 0) { t = 0; s = clamp01(-c / a); }
            else if (t > 1) { t = 1; s = clamp01((b - c) / a); }
        }
    }
    return distance(p1 + d1 * s, p2 + d2 * t);
}

namespace {
// Root-to-end distance at which a two-bone limb is flexed by `flexionDeg`.
float reachAtFlexion(float a, float b, float flexionDeg) {
    return std::sqrt(std::max(0.0f, a * a + b * b + 2 * a * b * std::cos(flexionDeg * kDeg2Rad)));
}

// Keeps a thigh direction inside the hip's flexion / extension / abduction range.
Vec3 clampThigh(const Vec3& dir, const TorsoFrame& t, float side, const AnatomyConfig& c, bool& clamped) {
    const float down = -dot(dir, t.up), fwd = dot(dir, t.forward), out = dot(dir, t.right) * side;
    const float abd = std::asin(std::clamp(out, -1.0f, 1.0f));
    const float flex = std::atan2(fwd, down);
    const float abd2 = std::clamp(abd, -35 * kDeg2Rad, c.hipAbductionDeg * kDeg2Rad);
    const float flex2 = std::clamp(flex, -c.hipExtensionDeg * kDeg2Rad, c.hipFlexionDeg * kDeg2Rad);
    if (std::fabs(abd - abd2) + std::fabs(flex - flex2) < 1e-4f) return dir;
    clamped = true;
    const float m = std::cos(abd2);
    return normalize(t.right * (side * std::sin(abd2)) + (t.forward * std::sin(flex2) - t.up * std::cos(flex2)) * m);
}
}  // namespace

AnatomyReport applyAnatomy(Positions& p, const BodyProportions& b, const AnatomyConfig& c, uint32_t measured,
                           const TorsoFrame& torso, const Vec3& kneeHint) {
    AnatomyReport rep;
    auto isMeasured = [&](Joint j) { return (measured >> idx(j)) & 1u; };
    auto mark = [&](Joint j) { rep.clamped |= 1u << idx(j); };
    auto checkLength = [&](const Vec3& a, Joint j, float len) {
        const float e = std::fabs(distance(a, p[idx(j)]) - len);
        rep.maxLengthError = std::max(rep.maxLengthError, e);
        if (e > 0.05f) rep.conflicts |= 1u << idx(j);
    };
    if (!c.enabled) return rep;

    // --- Spine curvature: limit the bend between neighbouring segments, hips upward.
    const Joint spine[4] = {Joint::Hips, Joint::Chest, Joint::UpperChest, Joint::Neck};
    const float lens[3] = {b.chestToHips, b.upperChestToChest, b.neckToUpperChest};
    const float maxBend = c.spineMaxBendDeg * kDeg2Rad;
    for (int i = 1; i < 3; ++i) {
        if (isMeasured(spine[i])) continue;
        const Vec3 in = normalize(p[idx(spine[i])] - p[idx(spine[i - 1])], torso.up);
        const Vec3 next = normalize(p[idx(spine[i + 1])] - p[idx(spine[i])], torso.up);
        const float ang = std::acos(std::clamp(dot(in, next), -1.0f, 1.0f));
        if (ang <= maxBend) continue;
        // Pull the joint toward the straight line between its neighbours, then restore its length.
        const Vec3 mid = lerp(p[idx(spine[i - 1])], p[idx(spine[i + 1])], lens[i - 1] / (lens[i - 1] + lens[i]));
        const Vec3 moved = lerp(p[idx(spine[i])], mid, clamp01((ang - maxBend) / ang));
        p[idx(spine[i])] = p[idx(spine[i - 1])] + normalize(moved - p[idx(spine[i - 1])], torso.up) * lens[i - 1];
        mark(spine[i]);
    }

    // --- Legs
    for (int i = 0; i < 2; ++i) {
        const float side = i == 0 ? -1.0f : 1.0f;
        const Joint kj = i == 0 ? Joint::LeftKnee : Joint::RightKnee;
        const Joint aj = i == 0 ? Joint::LeftAnkle : Joint::RightAnkle;
        const Joint fj = i == 0 ? Joint::LeftFoot : Joint::RightFoot;
        const Vec3 hip = p[idx(Joint::Hips)] + torso.right * (side * b.hipHalfWidth);
        const Vec3 ankle0 = p[idx(aj)];
        if (!isMeasured(aj)) {
            // Too much flexion would fold the shin through the thigh.
            const float minReach = reachAtFlexion(b.thigh, b.shin, c.kneeMaxFlexionDeg);
            const float d = distance(hip, ankle0);
            if (d < minReach) { p[idx(aj)] = hip + normalize(ankle0 - hip, -torso.up) * minReach; mark(kj); }
        }
        if (!isMeasured(kj)) {
            // Re-solving toward the current knee keeps its direction and restores both lengths
            // (layout blends interpolate positions, which shortens bones).
            const Vec3 pole = distance(hip, p[idx(kj)]) > 1e-3f ? p[idx(kj)] : hip + kneeHint;
            TwoBoneResult r = solveTwoBone(hip, p[idx(aj)], pole, b.thigh, b.shin);
            bool clamped = false;
            const Vec3 dir = clampThigh(normalize(r.mid - hip, -torso.up), torso, side, c, clamped);
            p[idx(kj)] = hip + dir * b.thigh;
            if (clamped) mark(kj);
            if (!isMeasured(aj))
                p[idx(aj)] = clamped ? p[idx(kj)] + normalize(r.end - p[idx(kj)], -torso.up) * b.shin : r.end;
            else checkLength(p[idx(kj)], aj, b.shin);
        } else {
            checkLength(hip, kj, b.thigh);
            if (!isMeasured(aj)) p[idx(aj)] = p[idx(kj)] + normalize(p[idx(aj)] - p[idx(kj)], -torso.up) * b.shin;
            else checkLength(p[idx(kj)], aj, b.shin);
        }
        if (!isMeasured(fj)) p[idx(fj)] += p[idx(aj)] - ankle0;   // the foot moves with its ankle
    }

    // --- Elbow flexion. Hands are measured (or already solved), so only the elbow can give way.
    for (int i = 0; i < 2; ++i) {
        const Joint sj = i == 0 ? Joint::LeftShoulder : Joint::RightShoulder;
        const Joint ej = i == 0 ? Joint::LeftElbow : Joint::RightElbow;
        const Joint hj = i == 0 ? Joint::LeftHand : Joint::RightHand;
        if (isMeasured(ej)) { checkLength(p[idx(sj)], ej, b.upperArm); continue; }
        if (distance(p[idx(sj)], p[idx(hj)]) < reachAtFlexion(b.upperArm, b.forearm, c.elbowMaxFlexionDeg)) mark(ej);
        p[idx(ej)] = p[idx(sj)] + normalize(p[idx(ej)] - p[idx(sj)], -torso.up) * b.upperArm;
    }

    if (c.detectSelfIntersection) {
        auto P = [&](Joint j) { return p[idx(j)]; };
        const float limb = 0.030f * b.height, trunk = 0.062f * b.height;   // capsule radii
        if (segmentDistance(P(Joint::LeftKnee), P(Joint::LeftAnkle), P(Joint::RightKnee), P(Joint::RightAnkle)) < limb) rep.intersections |= LegsCrossing;
        if (segmentDistance(P(Joint::LeftElbow), P(Joint::LeftHand), P(Joint::Hips), P(Joint::UpperChest)) < trunk) rep.intersections |= LeftArmTorso;
        if (segmentDistance(P(Joint::RightElbow), P(Joint::RightHand), P(Joint::Hips), P(Joint::UpperChest)) < trunk) rep.intersections |= RightArmTorso;
        if (segmentDistance(P(Joint::LeftElbow), P(Joint::LeftHand), P(Joint::RightElbow), P(Joint::RightHand)) < limb) rep.intersections |= ArmsCrossing;
    }
    return rep;
}

}  // namespace kf
