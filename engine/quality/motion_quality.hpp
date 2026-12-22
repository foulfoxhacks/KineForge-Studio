// KineForge Engine - measurable tracking quality. Formulas and thresholds: docs/motion-quality.md
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <array>
#include <string>

#include <nlohmann/json.hpp>

#include "contact/foot_contact.hpp"
#include "skeleton/skeleton.hpp"

namespace kf {

struct QualityFrame {
    const SkeletonFrame* frame = nullptr;
    ContactState contact[2] = {ContactState::Swing, ContactState::Swing};
    uint32_t deviceJoints = 0;     // joints that a device currently drives
    uint32_t expectedJoints = 0;   // joints a device has driven at some point this session
    float latencyMs = -1;          // < 0 = unknown
    bool calibrated = false;
};

class MotionQuality {
public:
    void reset() { *this = MotionQuality{}; }
    void add(const QualityFrame& f);
    uint64_t frames() const { return n_; }
    // {"score", "components", "metrics", "joints": [...]}; score is null with under 1 s of data.
    nlohmann::json report() const;

private:
    struct JointAcc {
        Vec3 p1, p2, p3;                  // previous positions, newest first
        Quat q1, q2;
        int have = 0;
        double jitterSq = 0, rotSq = 0, predSq = 0, conf = 0, confSq = 0;
        uint64_t samples = 0, jitterN = 0, invalid = 0, expected = 0, missing = 0;
    };
    std::array<JointAcc, kJointCount> joints_{};
    struct FootAcc { Vec3 last; bool had = false; double slide = 0, seconds = 0; } feet_[2];
    double latencySum_ = 0, latencyMax_ = 0, seconds_ = 0;
    uint64_t latencyN_ = 0, n_ = 0, lastNs_ = 0;
    bool calibrated_ = false;
};

}  // namespace kf
