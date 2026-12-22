// KineForge - full-body estimation from HMD, controllers and any fused device data.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <array>

#include "classification/pose_classifier.hpp"
#include "constraints/anatomy.hpp"
#include "contact/foot_contact.hpp"
#include "filtering/filters.hpp"
#include "personalization/personalization.hpp"
#include "recovery/joint_recovery.hpp"
#include "sensor-fusion/fusion.hpp"
#include "skeleton/body.hpp"
#include "skeleton/skeleton.hpp"

namespace kf {

struct DevicePose {
    bool valid = false;
    Transform pose;            // canonical frame
    TrackingSource source = TrackingSource::None;
    float confidence = 0;
    uint64_t timestampNs = 0;
};

struct EstimatorInput {
    uint64_t nowNs = 0;
    DevicePose head;           // HMD eye-center pose
    DevicePose leftHand, rightHand;  // controller grip poses
    std::array<FusedJoint, kJointCount> fused{};  // per-joint device data (trackers/IMU/camera)
};

struct EstimatorConfig {
    float smoothing = 0.35f;           // 0..1
    float predictionMs = 0.0f;         // forward prediction on output, 0..50
    float maxStalePredictionMs = 120;  // input loss: extrapolate at most this long
    float bodyYawDeadzoneDeg = 30;     // head can turn this far before the hips follow
    float bodyYawFollow = 3.0f;        // 1/s
    float controllerYawWeight = 0.35f; // controllers' share in body heading
    float leanCounterbalance = 0.55f;  // hip moves back when leaning forward
    float stepThreshold = 0.22f;       // m (scaled by leg length) before a foot steps
    float stepDuration = 0.28f;        // s
    float stepHeight = 0.07f;          // m
    float floorOffset = 0.0f;          // m added to all floor contacts (floor calibration)
    float seatHeight = 0.45f;          // m, chair height used for sitting layout
    float transitionSeconds = 0.45f;   // pose-layout blend time
    bool estimateElbows = true;
    Vec3 controllerToWrist{0.0f, -0.015f, 0.09f};  // grip -> wrist offset (controller local)
    float kneeStability = 0.6f;        // 0 = knees follow the hint instantly, 1 = very steady
    ContactConfig contact;
    AnatomyConfig anatomy;
    RecoveryConfig recovery;
};

// Intermediate skeletons of the last frame, for the Studio overlays and diagnostics.
struct EstimatorStages {
    Positions estimate{};      // kinematic estimate before device data
    Positions constrained{};   // after devices, contact, IK and anatomy; before filtering
    Positions predicted{};     // final pose extrapolated by predictedMs
    static constexpr float predictedMs = 50;
};

class Estimator {
public:
    void configure(const EstimatorConfig& c, const BodyProportions& b, const ClassifierConfig& cc);
    const EstimatorConfig& config() const { return cfg_; }
    const BodyProportions& body() const { return body_; }

    // Produce a full skeleton. Allocation-free. Returns false when no HMD has ever been seen
    // or the HMD was lost for longer than maxStalePredictionMs (output then marked invalid).
    bool update(const EstimatorInput& in, SkeletonFrame& out);
    void reset();

    const PoseClassifier::Result& poseResult() const { return poseRes_; }
    const PoseFeatures& features() const { return feat_; }
    const EstimatorStages& stages() const { return stages_; }
    const FootContactResult& contact(int foot) const { return contact_[foot]; }
    const AnatomyReport& anatomy() const { return anatomy_; }
    Personalization& personalization() { return personal_; }
    const Personalization& personalization() const { return personal_; }
    RecoveryState recovery(Joint j) const { return recovery_[idx(j)].state(); }

private:
    void computeFeatures(const EstimatorInput& in, float dt);
    void layoutStanding(const Transform& head, float dt, std::array<Vec3, kJointCount>& p);
    void layoutSitting(const Transform& head, std::array<Vec3, kJointCount>& p, bool crossLegged);
    void layoutKneeling(const Transform& head, std::array<Vec3, kJointCount>& p);
    void layoutLying(const Transform& head, std::array<Vec3, kJointCount>& p, BodyPose pose);
    void layoutReclining(const Transform& head, std::array<Vec3, kJointCount>& p);
    void solveSpine(std::array<Vec3, kJointCount>& p, const Vec3& neck, const Vec3& hips, const Vec3& bendDir);
    void solveArms(const EstimatorInput& in, std::array<Vec3, kJointCount>& p);
    void solveLegs(std::array<Vec3, kJointCount>& p, const Vec3& kneeHint, float dt);
    TorsoFrame torsoFrame(const std::array<Vec3, kJointCount>& p, const Vec3& kneeHint) const;
    void computeRotations(const std::array<Vec3, kJointCount>& p, SkeletonFrame& out, const Transform& head);
    float floorY() const { return cfg_.floorOffset; }

    EstimatorConfig cfg_;
    BodyProportions body_ = BodyProportions::reference();
    PoseClassifier classifier_;
    PoseClassifier::Result poseRes_;
    PoseFeatures feat_;

    // Temporal state (fixed size).
    bool haveHead_ = false;
    uint64_t lastNs_ = 0, lastHeadNs_ = 0;
    Transform lastHead_;
    Vec3 headVel_;
    float speedSmoothed_ = 0, stillTime_ = 0;
    float bodyYaw_ = 0;
    bool yawInit_ = false;

    struct Foot { Vec3 planted, from, to; float t = 1; float yaw = 0; bool stepping = false; };
    Foot feet_[2];
    bool feetInit_ = false;

    BodyPose prevLayout_ = BodyPose::Standing;
    float layoutBlend_ = 1;
    std::array<Vec3, kJointCount> prevPositions_{};
    bool havePrev_ = false;

    std::array<TrackingSource, kJointCount> lastSource_{};
    std::array<JointRecovery, kJointCount> recovery_{};
    std::array<float, kJointCount> rotWeight_{};      // share of device rotation, ramps both ways
    std::array<Quat, kJointCount> deviceRotation_{};  // last device rotation, kept while fading out
    FootContact footContact_[2];
    FootContactResult contact_[2];
    AnatomyReport anatomy_;
    EstimatorStages stages_;
    Personalization personal_;         // survives reset(): it describes the user, not the session
    Vec3 kneeDir_[2];
    bool kneeInit_ = false;
    std::array<OneEuroVec3, kJointCount> posFilter_{};
    std::array<OneEuroQuat, kJointCount> rotFilter_{};
};

}  // namespace kf
