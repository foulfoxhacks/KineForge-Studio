// KineForge - VRChat OSC tracker output (https://docs.vrchat.com/docs/osc-trackers).
// VRChat expects Unity coordinates: left-handed, Y-up, Z-forward; rotations as Euler degrees
// applied Z, then X, then Y (Unity convention).
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <array>
#include <cstdio>

#include "outputs/generic-osc/osc.hpp"
#include "skeleton/skeleton.hpp"

namespace kf::vrchat {

// Canonical (RH, Z-back) -> Unity (LH, Z-forward): mirror across the XY plane.
inline Vec3 toUnityPosition(const Vec3& p) { return {p.x, p.y, -p.z}; }
// Reflection M=diag(1,1,-1): rotation axis maps as det(M)*M*axis = (-x,-y,z); angle unchanged.
inline Quat toUnityRotation(const Quat& q) { return normalize(Quat{q.w, -q.x, -q.y, q.z}); }
// Unity Quaternion.eulerAngles equivalent (degrees, range (-180, 180]).
Vec3 unityEulerZXY(const Quat& unityQ);
// Inverse of unityEulerZXY (used by tests and by the network input).
Quat unityQuatFromEuler(const Vec3& eulerDeg);

struct TrackerSlot {
    bool enabled = false;
    Joint joint = Joint::Hips;
};

struct Config {
    std::array<TrackerSlot, 8> slots{};
    bool sendHeadReference = false;   // lets VRChat align OSC space to its tracking space
    bool sendPositions = true, sendRotations = true;
    float minConfidence = 0.2f;       // joints below this are not sent this frame
    bool useBundle = false;

    static Config defaults() {
        Config c;
        const Joint order[8] = {Joint::Hips, Joint::LeftAnkle, Joint::RightAnkle, Joint::Chest,
                                Joint::LeftKnee, Joint::RightKnee, Joint::LeftElbow, Joint::RightElbow};
        for (int i = 0; i < 8; ++i) c.slots[i] = {i < 3, order[i]};   // hips + feet on by default
        return c;
    }
};

// Encodes one frame. Returns the number of OSC messages written (each into its own packet
// via `emit`, or into a single bundle). `emit` receives packets ready for UDP send.
template <typename Emit>
int encodeFrame(const SkeletonFrame& f, const Config& c, Emit&& emit) {
    uint8_t buf[2048];
    osc::Writer w(buf, sizeof buf);
    int count = 0;
    char addr[48];
    auto send = [&](const char* a, const Vec3& v) {
        float vals[3] = {v.x, v.y, v.z};
        if (c.useBundle) {
            size_t pos = w.beginElement();
            w.message(a, vals);
            w.endElement(pos);
        } else {
            w.clear();
            w.message(a, vals);
            emit(w.data(), w.size());
        }
        ++count;
    };
    if (c.useBundle) w.beginBundle();
    for (int i = 0; i < 8; ++i) {
        const auto& s = c.slots[i];
        if (!s.enabled) continue;
        const JointState& j = f[s.joint];
        if (!j.valid || j.confidence < c.minConfidence) continue;
        if (c.sendPositions) {
            std::snprintf(addr, sizeof addr, "/tracking/trackers/%d/position", i + 1);
            send(addr, toUnityPosition(j.position));
        }
        if (c.sendRotations) {
            std::snprintf(addr, sizeof addr, "/tracking/trackers/%d/rotation", i + 1);
            send(addr, unityEulerZXY(toUnityRotation(j.rotation)));
        }
    }
    if (c.sendHeadReference && f[Joint::Head].valid) {
        send("/tracking/trackers/head/position", toUnityPosition(f[Joint::Head].position));
        send("/tracking/trackers/head/rotation", unityEulerZXY(toUnityRotation(f[Joint::Head].rotation)));
    }
    if (c.useBundle && count > 0 && !w.overflowed()) emit(w.data(), w.size());
    return count;
}

}  // namespace kf::vrchat
