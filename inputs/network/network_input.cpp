// SPDX-License-Identifier: Apache-2.0
#include "inputs/network/network_input.hpp"

#include <charconv>
#include <string_view>

#include "outputs/vrchat-osc/vrchat_osc.hpp"

namespace kf {

namespace {
Vec3 fromUnityPosition(const Vec3& p) { return {p.x, p.y, -p.z}; }
Quat fromUnityRotation(const Quat& q) { return normalize(Quat{q.w, -q.x, -q.y, q.z}); }   // reflection is its own inverse
}  // namespace

bool NetworkInputDecoder::handle(const osc::Message& m, uint64_t nowNs, Observation& o) {
    std::string_view a = m.address;
    const auto& f = m.floats;
    constexpr std::string_view kTrk = "/tracking/trackers/";
    if (a.starts_with(kTrk)) {
        a.remove_prefix(kTrk.size());
        size_t slash = a.find('/');
        if (slash == std::string_view::npos || f.size() < 3) return false;
        std::string_view id = a.substr(0, slash), kind = a.substr(slash + 1);
        int slot = 0;
        if (std::from_chars(id.data(), id.data() + id.size(), slot).ec != std::errc{} || slot < 1 || slot > 8) return false;
        Partial& p = slots_[slot - 1];
        if (kind == "position") { p.pos = fromUnityPosition({f[0], f[1], f[2]}); p.hasPos = true; }
        else if (kind == "rotation") { p.rot = fromUnityRotation(vrchat::unityQuatFromEuler({f[0], f[1], f[2]})); p.hasRot = true; }
        else return false;
        if (!p.hasPos) return false;  // positions are required for VRChat-format trackers
        o = {};
        o.joint = cfg_.vrchatSlotJoint[slot - 1];
        o.position = p.pos; o.rotation = p.rot; o.hasPosition = true; o.hasRotation = p.hasRot;
        o.confidence = 0.9f; o.source = cfg_.vrchatFormatSource; o.timestampNs = nowNs;
        o.deviceId = 0x0E000000u | uint32_t(slot);
        return true;
    }
    // "/fbs/..." is the pre-rename address family; existing senders keep working.
    bool native = false;
    for (std::string_view root : {std::string_view("/kineforge/"), std::string_view("/fbs/")})
        if (a.starts_with(root)) { a.remove_prefix(root.size()); native = true; break; }
    constexpr std::string_view kJoint = "joint/", kImu = "imu/";
    bool isImu = native && a.starts_with(kImu);
    if (native && (a.starts_with(kJoint) || isImu)) {
        a.remove_prefix(isImu ? kImu.size() : kJoint.size());
        Joint j;
        if (!jointFromName(a, j)) return false;
        o = {};
        o.joint = j; o.timestampNs = nowNs;
        o.deviceId = (isImu ? 0x1D000000u : 0x0F000000u) | uint32_t(idx(j));
        if (isImu) {
            if (f.size() < 4) return false;
            o.hasPosition = false; o.hasRotation = true;
            o.rotation = normalize(Quat{f[0], f[1], f[2], f[3]});
            o.confidence = f.size() > 4 ? clamp01(f[4]) : 0.8f;
            o.source = TrackingSource::Imu;
        } else {
            if (f.size() < 7) return false;
            o.position = {f[0], f[1], f[2]};
            o.rotation = normalize(Quat{f[3], f[4], f[5], f[6]});
            o.confidence = f.size() > 7 ? clamp01(f[7]) : 0.9f;
            o.source = TrackingSource::PhysicalTracker;
        }
        return isFinite(o.position) && isFinite(o.rotation);
    }
    return false;
}

}  // namespace kf
