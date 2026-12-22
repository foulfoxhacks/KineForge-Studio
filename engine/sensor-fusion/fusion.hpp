// KineForge Engine - per-joint, confidence-weighted sensor fusion.
// Every device has its own time-ordered buffer, reliability score and (for IMUs) yaw-drift
// correction. Any joint can be driven by any mix of sources; attribution() says which.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <array>
#include <span>
#include <string>

#include "skeleton/skeleton.hpp"
#include "synchronization/clock_sync.hpp"

namespace kf {

// One measurement of one joint by one device, already in the canonical frame.
struct Observation {
    Joint joint = Joint::Hips;
    Vec3 position;
    Quat rotation;
    bool hasPosition = true;    // IMUs typically report rotation only
    bool hasRotation = true;
    float confidence = 1.0f;    // device-reported quality, 0..1
    TrackingSource source = TrackingSource::PhysicalTracker;
    uint64_t timestampNs = 0;   // engine clock (see ClockSync for devices with their own clock)
    uint32_t deviceId = 0;
};

enum class JointSourceMode : uint8_t {
    Auto = 0,          // best available: tracker > camera > estimate
    EstimateOnly,      // ignore devices for this joint
    PreferTracker,     // trackers only (fallback to estimate)
    PreferCamera,      // camera only (fallback to estimate)
    Disabled           // joint is not output at all
};

struct FusionConfig {
    std::array<JointSourceMode, kJointCount> mode{};
    float trackerWeight = 10.0f;    // physical tracker precedence over other sources
    float imuWeight = 4.0f;
    float cameraWeight = 1.0f;
    float minConfidence = 0.25f;    // observations below this are ignored
    float timeoutSeconds = 0.15f;   // older observations count as lost
    // Synchronization: devices slower than the engine are interpolated this far behind real time.
    bool interpolate = true;
    float maxBufferMs = 40.0f;
    float handoverSeconds = 0.25f;  // blend when the set of contributing devices changes
    float maxSpeed = 14.0f;         // m/s; a faster jump is treated as a glitch until it persists
    float imuDriftSeconds = 5.0f;   // time constant for correcting IMU yaw against absolute rotation
};

// Result for one joint after fusion. (Part of the recording format: do not reorder.)
struct FusedJoint {
    bool hasPosition = false, hasRotation = false;
    Vec3 position;
    Quat rotation;
    float confidence = 0;
    TrackingSource source = TrackingSource::None;
    uint64_t timestampNs = 0;
    bool lost = false;          // had a device recently, now timed out
};

// Inspectable per-device state for one joint.
struct SourceInfo {
    uint32_t deviceId = 0;
    TrackingSource source = TrackingSource::None;
    float positionShare = 0, rotationShare = 0;   // fraction of the fused result, 0..1
    float confidence = 0, reliability = 1;
    float ageMs = 0, bufferMs = 0, intervalMs = 0, jitterMs = 0;
    float yawCorrectionDeg = 0;
    uint32_t glitches = 0, reordered = 0, dropped = 0;
    bool stale = false;
};

class SensorFusion {
public:
    static constexpr int kMaxPerJoint = 6;
    void configure(const FusionConfig& c) { cfg_ = c; }
    const FusionConfig& config() const { return cfg_; }

    // Adds a measurement to its device's buffer (late samples are sorted into place).
    void submit(const Observation& o);
    // Fuse everything for time `nowNs`. Allocation-free.
    void fuse(uint64_t nowNs, std::array<FusedJoint, kJointCount>& out);
    void clear();
    int lostCount() const { return lost_; }

    // Devices known for a joint and how much each contributed to the last fuse().
    std::span<const SourceInfo> attribution(Joint j) const {
        return {info_[idx(j)].data(), size_t(infoCount_[idx(j)])};
    }
    // Newest unprocessed measurement of the strongest device; false when there is none.
    bool raw(Joint j, Vec3& position) const {
        position = raw_[idx(j)];
        return rawValid_[idx(j)];
    }
    // "Yaw reset": make every IMU agree with the given body heading (user faces forward).
    int resetImuYaw(float headingYaw);

private:
    struct Slot {
        bool used = false;
        uint32_t deviceId = 0;
        TrackingSource source = TrackingSource::None;
        SampleBuffer buffer;
        TimedPose suspect;           // last rejected jump, accepted if the next samples agree
        int suspectCount = 0;
        float reliability = 1.0f;
        float yawCorrection = 0;     // radians, IMU only
        uint32_t glitches = 0, reordered = 0, dropped = 0, recentGlitches = 0;
    };
    struct Continuity {
        uint32_t key = 0;            // which devices contributed last frame
        bool had = false;
        Vec3 lastPosition, offset;
        Quat lastRotation, rotOffset;
        float t = 1;                 // 0..1 progress of the running handover
    };
    float sourceWeight(TrackingSource s) const;
    std::array<std::array<Slot, kMaxPerJoint>, kJointCount> slots_{};
    std::array<Continuity, kJointCount> continuity_{};
    std::array<std::array<SourceInfo, kMaxPerJoint>, kJointCount> info_{};
    std::array<int, kJointCount> infoCount_{};
    std::array<Vec3, kJointCount> raw_{};
    std::array<bool, kJointCount> rawValid_{};
    std::array<bool, kJointCount> hadDevice_{};
    FusionConfig cfg_;
    uint64_t lastFuseNs_ = 0;
    double framePeriodMs_ = 11.1;
    int lost_ = 0;
};

}  // namespace kf
