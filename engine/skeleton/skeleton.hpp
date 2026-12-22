// KineForge - canonical skeletal data contract (schema: schemas/skeleton-frame.schema.json).
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <array>
#include <cstdint>
#include <string_view>

#include "mathematics/math.hpp"

namespace kf {

enum class Joint : uint8_t {
    Head = 0, Neck, UpperChest, Chest, Hips,
    LeftShoulder, LeftElbow, LeftHand,
    RightShoulder, RightElbow, RightHand,
    LeftKnee, LeftAnkle, LeftFoot,
    RightKnee, RightAnkle, RightFoot,
    Count
};
constexpr int kJointCount = static_cast<int>(Joint::Count);
constexpr int idx(Joint j) { return static_cast<int>(j); }

constexpr std::array<std::string_view, kJointCount> kJointNames = {
    "Head", "Neck", "UpperChest", "Chest", "Hips",
    "LeftShoulder", "LeftElbow", "LeftHand",
    "RightShoulder", "RightElbow", "RightHand",
    "LeftKnee", "LeftAnkle", "LeftFoot",
    "RightKnee", "RightAnkle", "RightFoot"};

inline std::string_view jointName(Joint j) { return kJointNames[idx(j)]; }
inline bool jointFromName(std::string_view n, Joint& out) {
    for (int i = 0; i < kJointCount; ++i)
        if (kJointNames[i] == n) { out = static_cast<Joint>(i); return true; }
    return false;
}

// Parent of each joint (Hips is root). Used for bone rendering and bone-length checks.
constexpr std::array<int, kJointCount> kParent = {
    idx(Joint::Neck), idx(Joint::UpperChest), idx(Joint::Chest), idx(Joint::Hips), -1,
    idx(Joint::UpperChest), idx(Joint::LeftShoulder), idx(Joint::LeftElbow),
    idx(Joint::UpperChest), idx(Joint::RightShoulder), idx(Joint::RightElbow),
    idx(Joint::Hips), idx(Joint::LeftKnee), idx(Joint::LeftAnkle),
    idx(Joint::Hips), idx(Joint::RightKnee), idx(Joint::RightAnkle)};

enum class TrackingSource : uint8_t {
    None = 0,
    Estimated = 1,       // derived by the estimator from other joints
    Hmd = 2,
    Controller = 3,
    PhysicalTracker = 4, // SteamVR tracker / Vive / Tundra etc.
    Imu = 5,             // network IMU (e.g. SlimeVR) - rotation-reliable
    Camera = 6,          // webcam pose landmarks
    Fused = 7,           // weighted blend of several sources
    Simulated = 8,       // clearly-labelled synthetic development input
    Predicted = 9,       // held or extrapolated briefly after input loss
    Reconstructed = 10   // blending from a lost device back to the kinematic estimate
};

constexpr std::string_view sourceName(TrackingSource s) {
    switch (s) {
        case TrackingSource::Estimated: return "Estimated";
        case TrackingSource::Hmd: return "HMD";
        case TrackingSource::Controller: return "Controller";
        case TrackingSource::PhysicalTracker: return "Tracker";
        case TrackingSource::Imu: return "IMU";
        case TrackingSource::Camera: return "Camera";
        case TrackingSource::Fused: return "Fused";
        case TrackingSource::Simulated: return "Simulated";
        case TrackingSource::Predicted: return "Predicted";
        case TrackingSource::Reconstructed: return "Reconstructed";
        default: return "None";
    }
}

struct JointState {
    Vec3 position;
    Quat rotation;
    float confidence = 0;            // 0..1
    TrackingSource source = TrackingSource::None;
    bool valid = false;
    uint64_t timestampNs = 0;        // monotonic (QueryPerformanceCounter-derived)
};

enum class BodyPose : uint8_t {
    Unknown = 0, Standing, Walking, Running, Crouching, Squatting, Kneeling,
    Sitting, CrossLegged, Reclining, LyingBack, LyingStomach, LyingLeft, LyingRight, Custom, Jumping
};

constexpr std::string_view poseName(BodyPose p) {
    constexpr std::string_view n[] = {"Unknown", "Standing", "Walking", "Running", "Crouching",
                                      "Squatting", "Kneeling", "Sitting", "CrossLegged", "Reclining",
                                      "LyingBack", "LyingStomach", "LyingLeft", "LyingRight", "Custom", "Jumping"};
    return n[static_cast<int>(p)];
}

struct SkeletonFrame {
    uint64_t frameIndex = 0;
    uint64_t timestampNs = 0;
    std::array<JointState, kJointCount> joints{};
    BodyPose pose = BodyPose::Unknown;
    float poseConfidence = 0;
    JointState& operator[](Joint j) { return joints[idx(j)]; }
    const JointState& operator[](Joint j) const { return joints[idx(j)]; }
};

}  // namespace kf
