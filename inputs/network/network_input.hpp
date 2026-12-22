// KineForge - network tracker input over OSC/UDP.
// Accepts two address families:
//   1) VRChat OSC tracker format  /tracking/trackers/{1-8|head}/{position|rotation}
//      (what SlimeVR Server and other tools emit for VRChat; Unity coordinates)
//   2) KineForge native  /kineforge/joint/<JointName>  ,fffffff[f]  px py pz qw qx qy qz [confidence]
//      and /kineforge/imu/<JointName> ,ffff[f]  qw qx qy qz [confidence]   (rotation-only IMU)
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <array>
#include <span>

#include "outputs/generic-osc/osc.hpp"
#include "sensor-fusion/fusion.hpp"
#include "synchronization/clock_sync.hpp"

namespace kf {

struct NetworkInputConfig {
    bool enabled = false;
    int port = 9010;
    // Which joint each VRChat-format tracker slot drives when received.
    std::array<Joint, 8> vrchatSlotJoint = {Joint::Hips, Joint::LeftAnkle, Joint::RightAnkle, Joint::Chest,
                                            Joint::LeftKnee, Joint::RightKnee, Joint::LeftElbow, Joint::RightElbow};
    TrackingSource vrchatFormatSource = TrackingSource::PhysicalTracker;
};

class NetworkInputDecoder {
public:
    void configure(const NetworkInputConfig& c) { cfg_ = c; }
    // Decode one UDP payload; observations are delivered through `sink`.
    // Returns number of observations produced (0 for unknown / malformed packets).
    template <typename Sink>
    int decode(std::span<const uint8_t> packet, uint64_t nowNs, Sink&& sink);
    uint64_t packets() const { return packets_; }
    uint64_t rejected() const { return rejected_; }
    // Clock state of one device stream (0-7 VRChat slots, then native joints, then IMUs).
    static constexpr int kStreams = 8 + 2 * kJointCount;
    const ClockSync& clock(int stream) const { return clocks_[stream]; }

private:
    NetworkInputConfig cfg_;
    struct Partial { Vec3 pos; Quat rot; bool hasPos = false, hasRot = false; };
    std::array<Partial, 8> slots_{};
    std::array<ClockSync, kStreams> clocks_{};
    static int streamOf(uint32_t deviceId) {
        const int low = int(deviceId & 0xFFFFFF);
        return (deviceId >> 24) == 0x0E ? low - 1 : (deviceId >> 24) == 0x0F ? 8 + low : 8 + kJointCount + low;
    }
    uint64_t packets_ = 0, rejected_ = 0;
public:
    bool handle(const osc::Message& m, uint64_t nowNs, Observation& out);
};

template <typename Sink>
int NetworkInputDecoder::decode(std::span<const uint8_t> packet, uint64_t nowNs, Sink&& sink) {
    int n = 0;
    ++packets_;
    bool ok = osc::parse(packet, [&](const osc::Message& m) {
        Observation o;
        if (!handle(m, nowNs, o)) return;
        // Bundles may carry the sender's own time (timetag 0 and 1 mean "now").
        if (m.timetag > 1) o.timestampNs = clocks_[streamOf(o.deviceId)].normalize(osc::timetagToNs(m.timetag), nowNs);
        sink(o); ++n;
    });
    if (!ok) ++rejected_;
    return n;
}

}  // namespace kf
