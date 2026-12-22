// SPDX-License-Identifier: Apache-2.0
#include "classification/pose_classifier.hpp"

namespace kf {

namespace {
bool isLying(BodyPose p) {
    return p == BodyPose::LyingBack || p == BodyPose::LyingStomach || p == BodyPose::LyingLeft ||
           p == BodyPose::LyingRight;
}
bool isUpright(BodyPose p) {
    return p == BodyPose::Standing || p == BodyPose::Walking || p == BodyPose::Running || p == BodyPose::Jumping;
}
}  // namespace

BodyPose PoseClassifier::classifyRaw(const PoseFeatures& f, BodyPose cur, float* conf, int* customIndex) const {
    *customIndex = -1;
    switch (cfg_.mode) {
        case PoseMode::ForceStanding: *conf = 1; return f.horizontalSpeed > cfg_.walkSpeed ? BodyPose::Walking : BodyPose::Standing;
        case PoseMode::ForceSitting: *conf = 1; return BodyPose::Sitting;
        case PoseMode::ForceLying: break;  // still choose which side below
        default: break;
    }
    for (size_t i = 0; i < cfg_.customPoses.size(); ++i) {
        const auto& c = cfg_.customPoses[i];
        if (f.headHeightRatio >= c.minHeightRatio && f.headHeightRatio <= c.maxHeightRatio &&
            f.headPitchDeg >= c.minPitchDeg && f.headPitchDeg <= c.maxPitchDeg &&
            f.headRollDeg >= c.minRollDeg && f.headRollDeg <= c.maxRollDeg) {
            *customIndex = static_cast<int>(i);
            *conf = 0.7f;
            return BodyPose::Custom;
        }
    }

    // Margin makes it harder to leave the current class than to stay (hysteresis).
    const float m = cfg_.hysteresis;
    auto below = [&](float thr, bool currentlyBelow) { return f.headHeightRatio < thr + (currentlyBelow ? m : -m) * 0.5f; };
    const float r = f.headHeightRatio;

    // Lying: head near the floor, or forced.
    bool lyingNow = isLying(cur);
    if (cfg_.mode == PoseMode::ForceLying || below(0.30f, lyingNow)) {
        *conf = cfg_.mode == PoseMode::ForceLying ? 1.0f : 0.8f;
        if (f.headForward.y > 0.45f) return BodyPose::LyingBack;      // face to the ceiling
        if (f.headForward.y < -0.45f) return BodyPose::LyingStomach;  // face to the floor
        // On a side: the ear that points up tells which side is down.
        return f.headRight.y > 0 ? BodyPose::LyingLeft : BodyPose::LyingRight;
    }

    // Jumping: head above standing height and moving up fast; lasts until it comes back down.
    // The time limit keeps a wrong height calibration from being mistaken for an endless jump.
    if (r > 1.03f && (f.verticalSpeed > cfg_.jumpSpeed || (cur == BodyPose::Jumping && cur_.secondsInPose < 1.0f))) {
        *conf = 0.7f;
        return BodyPose::Jumping;
    }

    // Kneeling is only distinguishable with knee observations (trackers/camera).
    bool kneesKnown = f.leftKneeHeight >= 0 && f.rightKneeHeight >= 0;
    bool kneesOnFloor = kneesKnown && f.leftKneeHeight < 0.15f && f.rightKneeHeight < 0.15f;

    if (r < 0.58f + (cur == BodyPose::Reclining || cur == BodyPose::CrossLegged ? m : 0)) {
        if (f.headPitchDeg > 25.0f) { *conf = 0.6f; return BodyPose::Reclining; }
        if (kneesOnFloor && f.hipHeight >= 0 && f.hipHeight > 0.35f) { *conf = 0.8f; return BodyPose::Kneeling; }
        if (r < 0.48f) { *conf = 0.55f; return BodyPose::CrossLegged; }
    }

    bool sittingNow = cur == BodyPose::Sitting;
    if (cfg_.allowAutoSitting && r > 0.55f && r < 0.80f + (sittingNow ? m : 0) &&
        (sittingNow || f.stillSeconds > cfg_.sitStillSeconds) && f.horizontalSpeed < cfg_.walkSpeed) {
        if (!(f.hipHeight >= 0 && f.hipHeight < 0.25f) && !kneesOnFloor) {
            *conf = sittingNow ? 0.65f : 0.5f;
            return BodyPose::Sitting;
        }
    }
    if (kneesOnFloor && r < 0.75f) { *conf = 0.8f; return BodyPose::Kneeling; }
    if (below(0.70f, cur == BodyPose::Squatting || cur == BodyPose::Kneeling)) { *conf = 0.6f; return BodyPose::Squatting; }
    if (below(0.90f, !isUpright(cur))) { *conf = 0.65f; return BodyPose::Crouching; }

    if (f.horizontalSpeed > cfg_.runSpeed) { *conf = 0.7f; return BodyPose::Running; }
    if (f.horizontalSpeed > cfg_.walkSpeed * (cur == BodyPose::Walking ? 0.7f : 1.0f)) { *conf = 0.75f; return BodyPose::Walking; }
    *conf = 0.85f;
    return BodyPose::Standing;
}

PoseClassifier::Result PoseClassifier::update(const PoseFeatures& f, float dt) {
    float conf = 0;
    int custom = -1;
    BodyPose raw = classifyRaw(f, cur_.pose, &conf, &custom);
    cur_.secondsInPose += dt;

    if (raw == cur_.pose && custom == cur_.customIndex) {
        candidate_ = raw; candidateTime_ = 0;
        cur_.confidence += (conf - cur_.confidence) * clamp01(dt * 4);
        return cur_;
    }
    if (raw != candidate_ || custom != candidateCustom_) {
        candidate_ = raw; candidateCustom_ = custom; candidateTime_ = 0;
    }
    candidateTime_ += dt;
    // Walking/standing toggle quickly; large body-layout changes need the full dwell time.
    float dwell = (isUpright(raw) && isUpright(cur_.pose)) ? cfg_.dwellSeconds * 0.5f : cfg_.dwellSeconds;
    if (raw == BodyPose::Jumping || cur_.pose == BodyPose::Jumping) dwell = 0;   // a jump is over before any dwell
    if (candidateTime_ >= dwell) {
        cur_.pose = raw;
        cur_.customIndex = custom;
        cur_.layout = custom >= 0 ? cfg_.customPoses[custom].layout : raw == BodyPose::Jumping ? BodyPose::Standing : raw;
        cur_.confidence = conf * 0.8f;
        cur_.secondsInPose = 0;
        candidateTime_ = 0;
    }
    return cur_;
}

}  // namespace kf
