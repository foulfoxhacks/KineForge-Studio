// KineForge Engine - ground contact detection and foot locking for one foot.
// Contact needs a low AND slow foot for a short dwell; it ends on height, speed or distance.
// While locked the foot is pinned to its anchor; on release the correction fades out, so the
// output never jumps. Low-confidence feet are never locked.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include "mathematics/math.hpp"
#include "skeleton/skeleton.hpp"

namespace kf {

enum class ContactState : uint8_t { Swing = 0, Heel, Toe, Flat };
constexpr const char* contactName(ContactState s) {
    constexpr const char* n[] = {"swing", "heel", "toe", "flat"};
    return n[int(s)];
}

struct ContactConfig {
    bool enabled = true;
    bool lockFeet = true;
    float contactHeight = 0.045f;    // m above the calibrated floor
    float releaseHeight = 0.080f;
    float contactSpeed = 0.20f;      // m/s
    float releaseSpeed = 0.60f;
    float dwellSeconds = 0.06f;
    float releaseDistance = 0.09f;   // m the measured foot may drift from the anchor
    float releaseSeconds = 0.12f;    // fade-out of the lock correction
    float minConfidence = 0.35f;
};

struct FootInput {
    Vec3 ankle, toe;
    bool toeObserved = false;        // heel/toe contact is only told apart with a measured toe
    float confidence = 1;
    float floorY = 0, ankleHeight = 0.066f;
    BodyPose pose = BodyPose::Standing;
};

struct FootContactResult {
    Vec3 ankle, toe;
    ContactState state = ContactState::Swing;
    bool locked = false;
    float speed = 0;                 // m/s, filtered
    float correction = 0;            // m the lock moved the foot this frame
};

class FootContact {
public:
    void reset() { *this = FootContact{}; }

    FootContactResult update(const FootInput& in, const ContactConfig& base, float dt) {
        FootContactResult r{in.ankle, in.toe, ContactState::Swing, false, 0, 0};
        const ContactConfig c = adapt(base, in.pose);
        if (init_ && dt > 0) {
            const Vec3 v = (in.ankle - last_) / dt;
            vel_ = lerp(vel_, v, clamp01(dt * 25));
        }
        last_ = in.ankle; init_ = true;
        r.speed = length(vel_);

        const float heel = in.ankle.y - in.ankleHeight - in.floorY;
        const float toe = in.toeObserved ? in.toe.y - in.floorY : heel;
        const float limit = state_ == ContactState::Swing ? c.contactHeight : c.releaseHeight;
        const bool heelLow = heel < limit, toeLow = toe < limit;
        const bool usable = c.enabled && !isLying(in.pose) && in.confidence >= c.minConfidence;
        const bool slow = r.speed < (state_ == ContactState::Swing ? c.contactSpeed : c.releaseSpeed);

        if (usable && slow && (heelLow || toeLow)) {
            dwell_ += dt;
            if (state_ != ContactState::Swing || dwell_ >= c.dwellSeconds)
                state_ = heelLow && toeLow ? ContactState::Flat : heelLow ? ContactState::Heel : ContactState::Toe;
        } else {
            state_ = ContactState::Swing; dwell_ = 0;
        }
        r.state = state_;

        const bool wantLock = c.lockFeet && state_ == ContactState::Flat;
        if (wantLock && !locked_) {
            // Anchor where the foot currently *appears*, so an unfinished release does not pop.
            const Vec3 shown = in.ankle + correction_ * fade();
            anchor_ = {shown.x, in.ankle.y, shown.z}; toeOffset_ = in.toe - in.ankle;
            locked_ = true;
        }
        if (locked_) {
            const Vec3 drift{anchor_.x - in.ankle.x, 0, anchor_.z - in.ankle.z};
            if (!wantLock || length(drift) > c.releaseDistance) {
                locked_ = false; releaseT_ = 0; releaseSeconds_ = c.releaseSeconds;
                correction_ = drift;
                if (state_ == ContactState::Flat) { state_ = ContactState::Swing; dwell_ = 0; }
            } else {
                anchor_.y += (in.ankle.y - anchor_.y) * clamp01(dt * 6);   // settle vertically
                r.ankle = anchor_;
                r.toe = anchor_ + toeOffset_;
                r.locked = true;
                r.correction = length(drift);
                return r;
            }
        }
        if (releaseT_ < 1) {
            releaseT_ = std::min(1.0f, releaseT_ + dt / std::max(0.01f, releaseSeconds_));
            const Vec3 d = correction_ * fade();
            r.ankle += d; r.toe += d;
            r.correction = length(d);
        }
        return r;
    }

private:
    static bool isLying(BodyPose p) {
        return p == BodyPose::LyingBack || p == BodyPose::LyingStomach || p == BodyPose::LyingLeft || p == BodyPose::LyingRight;
    }
    // Same detector, different expectations: contacts are short when running and long when seated.
    static ContactConfig adapt(ContactConfig c, BodyPose p) {
        switch (p) {
            case BodyPose::Walking: c.contactSpeed *= 1.5f; c.dwellSeconds *= 0.5f; break;
            case BodyPose::Running: c.contactSpeed *= 2.0f; c.releaseSpeed *= 1.5f; c.dwellSeconds *= 0.25f; c.releaseSeconds *= 0.6f; break;
            case BodyPose::Jumping: c.contactHeight *= 0.5f; c.releaseHeight *= 0.6f; break;
            case BodyPose::Crouching: case BodyPose::Squatting: c.contactHeight *= 1.3f; c.releaseHeight *= 1.3f; break;
            case BodyPose::Sitting: case BodyPose::CrossLegged: case BodyPose::Reclining: c.dwellSeconds *= 2.0f; c.releaseDistance *= 1.4f; break;
            default: break;
        }
        return c;
    }
    float fade() const { return releaseT_ < 1 ? 1 - smoothstep(0, 1, releaseT_) : 0; }

    bool init_ = false, locked_ = false;
    ContactState state_ = ContactState::Swing;
    Vec3 last_, vel_, anchor_, toeOffset_, correction_;
    float dwell_ = 0, releaseT_ = 1, releaseSeconds_ = 0.12f;
};

}  // namespace kf
