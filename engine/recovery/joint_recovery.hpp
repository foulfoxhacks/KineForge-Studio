// KineForge Engine - staged recovery of a joint whose device data disappears.
//   Tracking -> Holding        last good pose, confidence halving every `halfLifeSeconds`
//            -> Reconstructing  blend from the held pose to the kinematic estimate
//            -> Untracked       plain estimate; the stale pose is gone
//   device data returns -> Reacquiring -> Tracking, or Alternative when another source took over.
// A held pose therefore never outlives holdSeconds + reconstructSeconds.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include "sensor-fusion/fusion.hpp"

namespace kf {

enum class RecoveryState : uint8_t { Untracked = 0, Tracking, Holding, Alternative, Reconstructing, Reacquiring };
constexpr const char* recoveryName(RecoveryState s) {
    constexpr const char* n[] = {"untracked", "tracking", "holding", "alternative", "reconstructing", "reacquiring"};
    return n[int(s)];
}

struct RecoveryConfig {
    float holdSeconds = 0.20f;
    float halfLifeSeconds = 0.12f;
    float reconstructSeconds = 0.45f;
    float reacquireSeconds = 0.30f;
};

class JointRecovery {
public:
    void reset() { *this = JointRecovery{}; }
    RecoveryState state() const { return state_; }
    float confidence() const { return confidence_; }
    bool usesDevice() const { return state_ == RecoveryState::Tracking || state_ == RecoveryState::Alternative || state_ == RecoveryState::Reacquiring; }

    // `frame` is what a held pose moves with: the head for torso and arms, zero for planted feet.
    Vec3 update(const FusedJoint& f, const Vec3& estimate, float estimateConfidence, const Vec3& frame,
                const RecoveryConfig& c, float dt) {
        t_ += dt;
        if (f.hasPosition) {
            if (state_ == RecoveryState::Untracked || state_ == RecoveryState::Holding || state_ == RecoveryState::Reconstructing) {
                from_ = (state_ == RecoveryState::Untracked ? estimate : last_) - frame;
                fromConfidence_ = state_ == RecoveryState::Untracked ? estimateConfidence : confidence_;
                enter(RecoveryState::Reacquiring);
            } else if (state_ == RecoveryState::Tracking && f.source != source_) {
                enter(RecoveryState::Alternative);   // fusion blends the position across the handover
            }
            source_ = f.source;
            if (state_ == RecoveryState::Reacquiring) {
                const float k = smoothstep(0, 1, t_ / std::max(0.05f, c.reacquireSeconds));
                last_ = lerp(from_ + frame, f.position, k);
                confidence_ = fromConfidence_ + (f.confidence - fromConfidence_) * k;
                if (t_ >= c.reacquireSeconds) enter(RecoveryState::Tracking);
            } else {
                last_ = f.position; confidence_ = f.confidence;
                if (state_ == RecoveryState::Alternative && t_ > 0.5f) enter(RecoveryState::Tracking);
            }
            return last_;
        }
        if (usesDevice()) { from_ = last_ - frame; fromConfidence_ = confidence_; enter(RecoveryState::Holding); }
        if (state_ == RecoveryState::Holding) {
            confidence_ = fromConfidence_ * std::exp2(-t_ / std::max(0.01f, c.halfLifeSeconds));
            last_ = from_ + frame;
            if (t_ >= c.holdSeconds) { fromConfidence_ = confidence_; enter(RecoveryState::Reconstructing); }
            return last_;
        }
        if (state_ == RecoveryState::Reconstructing) {
            const float k = smoothstep(0, 1, t_ / std::max(0.05f, c.reconstructSeconds));
            confidence_ = fromConfidence_ + (estimateConfidence - fromConfidence_) * k;
            last_ = lerp(from_ + frame, estimate, k);
            if (t_ >= c.reconstructSeconds) enter(RecoveryState::Untracked);
            return last_;
        }
        confidence_ = estimateConfidence;
        last_ = estimate;
        return estimate;
    }

private:
    void enter(RecoveryState s) { state_ = s; t_ = 0; }
    RecoveryState state_ = RecoveryState::Untracked;
    TrackingSource source_ = TrackingSource::None;
    float t_ = 0, confidence_ = 0, fromConfidence_ = 0;
    Vec3 last_, from_;
};

}  // namespace kf
