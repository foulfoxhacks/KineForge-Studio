// KineForge - body pose classification with temporal hysteresis.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <string>
#include <vector>

#include "skeleton/skeleton.hpp"

namespace kf {

// Features computed once per frame from the inputs available.
struct PoseFeatures {
    float headHeightRatio = 1;   // HMD eye height / calibrated standing eye height
    float headPitchDeg = 0;      // + = looking up
    float headRollDeg = 0;
    Vec3 headForward{0, 0, -1};  // world-space HMD forward
    Vec3 headUp{0, 1, 0};
    Vec3 headRight{1, 0, 0};
    float horizontalSpeed = 0;   // m/s, smoothed head horizontal speed
    float verticalSpeed = 0;     // m/s, + = up
    // Optional observed heights (meters above floor) from trackers or camera; < 0 = unknown.
    float hipHeight = -1, leftKneeHeight = -1, rightKneeHeight = -1;
    float stillSeconds = 0;      // time the head has been nearly stationary
};

// A user-defined pose: matched before the built-in rules when every range holds.
struct CustomPose {
    std::string name;
    float minHeightRatio = 0, maxHeightRatio = 2;
    float minPitchDeg = -90, maxPitchDeg = 90;
    float minRollDeg = -180, maxRollDeg = 180;
    BodyPose layout = BodyPose::Standing;   // which body layout the estimator uses
};

enum class PoseMode : uint8_t { Auto = 0, ForceStanding, ForceSitting, ForceLying };

struct ClassifierConfig {
    float dwellSeconds = 0.35f;        // candidate must persist this long before switching
    float hysteresis = 0.04f;          // height-ratio margin when leaving the current pose
    float walkSpeed = 0.35f, runSpeed = 2.0f;
    float jumpSpeed = 0.9f;            // m/s upward head speed that starts a jump
    float sitStillSeconds = 1.5f;      // auto-detected sitting requires stillness
    bool allowAutoSitting = true;
    PoseMode mode = PoseMode::Auto;
    std::vector<CustomPose> customPoses;
};

class PoseClassifier {
public:
    struct Result {
        BodyPose pose = BodyPose::Standing;
        BodyPose layout = BodyPose::Standing;  // custom poses map to a built-in layout
        float confidence = 0.5f;
        int customIndex = -1;
        float secondsInPose = 0;
    };
    void configure(const ClassifierConfig& c) { cfg_ = c; }
    const ClassifierConfig& config() const { return cfg_; }
    Result update(const PoseFeatures& f, float dt);
    // Instantaneous classification without hysteresis (exposed for tests and diagnostics).
    BodyPose classifyRaw(const PoseFeatures& f, BodyPose current, float* confidence, int* customIndex) const;
    void reset() { cur_ = {}; candidate_ = BodyPose::Standing; candidateTime_ = 0; }

private:
    ClassifierConfig cfg_;
    Result cur_;
    BodyPose candidate_ = BodyPose::Standing;
    int candidateCustom_ = -1;
    float candidateTime_ = 0;
};

}  // namespace kf
