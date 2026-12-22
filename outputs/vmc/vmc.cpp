// SPDX-License-Identifier: Apache-2.0
#include "outputs/vmc/vmc.hpp"

#include "inverse-kinematics/ik.hpp"
#include "outputs/vrchat-osc/vrchat_osc.hpp"

namespace kf::vmc {

namespace {
enum Bone { Hips, Spine, Chest, Neck, Head, LUpArm, LLoArm, LHand, RUpArm, RLoArm, RHand, LUpLeg, LLoLeg, LFoot, RUpLeg, RLoLeg, RFoot };

// World rotation of an arm bone relative to a T-pose arm along `side` (+-X), rolled so that the
// elbow hinge follows `bendNormal`.
Quat armRotation(const Vec3& dir, float side, const Quat& torso) {
    const Vec3 rest = rotate(torso, Vec3{side, 0, 0});
    return normalize(fromTo(rest, normalize(dir, rest)) * torso);
}
}  // namespace

std::array<BonePose, kBoneCount> toHumanoid(const SkeletonFrame& f, const BodyProportions& b) {
    auto P = [&](Joint j) { return f[j].position; };
    auto R = [&](Joint j) { return f[j].rotation; };
    std::array<Quat, kBoneCount> g;
    std::array<Vec3, kBoneCount> o;    // bone origins (world)
    g[Hips] = R(Joint::Hips); g[Spine] = R(Joint::Chest); g[Chest] = R(Joint::UpperChest);
    g[Neck] = R(Joint::Neck); g[Head] = R(Joint::Head);
    const Vec3 right = rotate(g[Hips], Vec3{1, 0, 0}), fwd = rotate(g[Hips], Vec3{0, 0, -1});
    o[Hips] = P(Joint::Hips); o[Spine] = P(Joint::Chest); o[Chest] = P(Joint::UpperChest);
    o[Neck] = P(Joint::Neck); o[Head] = P(Joint::Neck) + rotate(g[Neck], Vec3{0, 0.5f * b.eyeToNeckDown, 0});
    for (int i = 0; i < 2; ++i) {
        const float side = i == 0 ? -1.0f : 1.0f;
        const Joint s = i ? Joint::RightShoulder : Joint::LeftShoulder, e = i ? Joint::RightElbow : Joint::LeftElbow;
        const Joint h = i ? Joint::RightHand : Joint::LeftHand, k = i ? Joint::RightKnee : Joint::LeftKnee;
        const Joint a = i ? Joint::RightAnkle : Joint::LeftAnkle, t = i ? Joint::RightFoot : Joint::LeftFoot;
        const int ua = i ? RUpArm : LUpArm, ul = i ? RUpLeg : LUpLeg;
        g[ua] = armRotation(P(e) - P(s), side, g[Chest]);
        g[ua + 1] = armRotation(P(h) - P(e), side, g[Chest]);
        g[ua + 2] = g[ua + 1];       // controllers report grip orientation, not the wrist: keep the hand straight
        o[ua] = P(s); o[ua + 1] = P(e); o[ua + 2] = P(h);
        const Vec3 hip = P(Joint::Hips) + right * (side * b.hipHalfWidth);
        g[ul] = basisFromUpForward(hip - P(k), fwd);
        g[ul + 1] = R(k);
        const Vec3 toe = projectOnPlane(P(t) - P(a), Vec3{0, 1, 0});
        // A flat foot means no rotation beyond heading; pitch comes from the toe rising above sole level.
        const float pitch = std::atan2(P(t).y - (P(a).y - b.ankleHeight), std::max(0.02f, length(toe)));
        g[ul + 2] = normalize(lookRotation(normalize(toe, fwd)) * fromAxisAngle({1, 0, 0}, pitch));
        o[ul] = hip; o[ul + 1] = P(k); o[ul + 2] = P(a);
    }
    static constexpr const char* names[kBoneCount] = {
        "Hips", "Spine", "Chest", "Neck", "Head", "LeftUpperArm", "LeftLowerArm", "LeftHand",
        "RightUpperArm", "RightLowerArm", "RightHand", "LeftUpperLeg", "LeftLowerLeg", "LeftFoot",
        "RightUpperLeg", "RightLowerLeg", "RightFoot"};
    static constexpr int parents[kBoneCount] = {-1, Hips, Spine, Chest, Neck, Chest, LUpArm, LLoArm, Chest, RUpArm, RLoArm,
                                                Hips, LUpLeg, LLoLeg, Hips, RUpLeg, RLoLeg};
    std::array<BonePose, kBoneCount> out;
    for (int i = 0; i < kBoneCount; ++i) {
        const int p = parents[i];
        const Quat inv = p < 0 ? Quat{} : conjugate(g[p]);
        out[i] = {names[i], p, p < 0 ? o[i] : rotate(inv, o[i] - o[p]), normalize(inv * g[i])};
    }
    return out;
}

int encodeFrame(const SkeletonFrame& f, const BodyProportions& body, float seconds, bool tracking,
                const std::function<void(const uint8_t*, size_t)>& emit) {
    uint8_t buf[1400];                       // stays below one Ethernet MTU
    osc::Writer w(buf, sizeof buf);
    int count = 0;
    w.beginBundle();
    auto element = [&](auto&& write) {
        if (w.size() + 120 > sizeof buf) { emit(w.data(), w.size()); w.clear(); w.beginBundle(); }
        const size_t pos = w.beginElement();
        write();
        w.endElement(pos);
        ++count;
    };
    element([&] { w.messageInt("/VMC/Ext/OK", tracking ? 1 : 0); });
    element([&] { w.message("/VMC/Ext/T", std::span<const float>(&seconds, 1)); });
    auto pose = [&](const char* addr, const char* name, const Vec3& p, const Quat& q) {
        const Vec3 up = vrchat::toUnityPosition(p);
        const Quat uq = vrchat::toUnityRotation(q);
        const float v[7] = {up.x, up.y, up.z, uq.x, uq.y, uq.z, uq.w};
        element([&] { w.messageNamed(addr, name, v); });
    };
    pose("/VMC/Ext/Root/Pos", "root", {}, {});
    if (tracking)
        for (const auto& b : toHumanoid(f, body)) pose("/VMC/Ext/Bone/Pos", b.name, b.localPosition, b.localRotation);
    if (!w.overflowed()) emit(w.data(), w.size());
    return count;
}

}  // namespace kf::vmc
