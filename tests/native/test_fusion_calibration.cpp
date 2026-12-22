// SPDX-License-Identifier: Apache-2.0
#include <gtest/gtest.h>

#include <vector>

#include "calibration/calibration.hpp"
#include "inputs/camera/camera_input.hpp"
#include "sensor-fusion/fusion.hpp"

using namespace kf;

namespace {
Observation obs(Joint j, Vec3 p, TrackingSource s, float conf, uint64_t ts, uint32_t dev) {
    Observation o; o.joint = j; o.position = p; o.source = s; o.confidence = conf; o.timestampNs = ts; o.deviceId = dev;
    return o;
}
}  // namespace

TEST(Fusion, PhysicalTrackerTakesPrecedenceOverCamera) {
    SensorFusion f;
    f.submit(obs(Joint::Hips, {0, 1, 0}, TrackingSource::PhysicalTracker, 0.95f, 1000, 1));
    f.submit(obs(Joint::Hips, {0.5f, 1, 0}, TrackingSource::Camera, 0.9f, 1000, 2));
    std::array<FusedJoint, kJointCount> out{};
    f.fuse(1000, out);
    EXPECT_TRUE(out[idx(Joint::Hips)].hasPosition);
    EXPECT_NEAR(out[idx(Joint::Hips)].position.x, 0.0f, 1e-6f);
}

TEST(Fusion, ConfidenceWeightedBlendOfCameras) {
    SensorFusion f;
    f.submit(obs(Joint::LeftKnee, {0, 0.5f, 0}, TrackingSource::Camera, 0.9f, 1000, 1));
    f.submit(obs(Joint::LeftKnee, {0.3f, 0.5f, 0}, TrackingSource::Camera, 0.3f, 1000, 2));
    std::array<FusedJoint, kJointCount> out{};
    f.fuse(1000, out);
    EXPECT_NEAR(out[idx(Joint::LeftKnee)].position.x, 0.3f * 0.3f / 1.2f, 1e-5f);
    EXPECT_EQ(out[idx(Joint::LeftKnee)].source, TrackingSource::Fused);
}

TEST(Fusion, ImuNeverProvidesPosition) {
    SensorFusion f;
    Observation o = obs(Joint::LeftAnkle, {9, 9, 9}, TrackingSource::Imu, 0.9f, 10, 3);
    o.rotation = fromAxisAngle({0, 1, 0}, 0.4f);
    f.submit(o);
    std::array<FusedJoint, kJointCount> out{};
    f.fuse(10, out);
    EXPECT_FALSE(out[idx(Joint::LeftAnkle)].hasPosition);
    EXPECT_TRUE(out[idx(Joint::LeftAnkle)].hasRotation);
}

TEST(Fusion, TimeoutMarksLost) {
    SensorFusion f;
    f.submit(obs(Joint::Hips, {0, 1, 0}, TrackingSource::PhysicalTracker, 0.95f, 0, 1));
    std::array<FusedJoint, kJointCount> out{};
    f.fuse(100'000'000, out);
    EXPECT_TRUE(out[idx(Joint::Hips)].hasPosition);
    f.fuse(400'000'000, out);
    EXPECT_FALSE(out[idx(Joint::Hips)].hasPosition);
    EXPECT_TRUE(out[idx(Joint::Hips)].lost);
    EXPECT_EQ(f.lostCount(), 1);
}

TEST(Fusion, PerJointModeEstimateOnly) {
    SensorFusion f;
    FusionConfig c; c.mode[idx(Joint::Hips)] = JointSourceMode::EstimateOnly;
    f.configure(c);
    f.submit(obs(Joint::Hips, {0, 1, 0}, TrackingSource::PhysicalTracker, 0.95f, 0, 1));
    std::array<FusedJoint, kJointCount> out{};
    f.fuse(0, out);
    EXPECT_FALSE(out[idx(Joint::Hips)].hasPosition);
}

TEST(Fusion, BoundedSlotsEvictStalest) {
    SensorFusion f;
    for (uint32_t d = 0; d < 20; ++d) f.submit(obs(Joint::Chest, {float(d), 1, 0}, TrackingSource::Camera, 0.9f, d * 1000, d));
    std::array<FusedJoint, kJointCount> out{};
    f.fuse(20000, out);
    EXPECT_TRUE(out[idx(Joint::Chest)].hasPosition);
    EXPECT_GT(out[idx(Joint::Chest)].position.x, 13.0f);   // only the newest 6 remain
}

TEST(Calibration, StandingHeightFromHmd) {
    StandingCalibrator c;
    for (int i = 0; i < 60; ++i) c.addSample({0, 1.638f + 0.002f * std::sin(i * 0.3f), 0}, Quat::identity(), 0);
    BodyProportions b;
    float yaw = 1;
    auto r = c.finish(b, &yaw);
    ASSERT_TRUE(r.ok) << r.message;
    EXPECT_NEAR(b.height, 1.75f, 0.005f);
    EXPECT_EQ(b.heightSource, HeightSource::Measured);
    EXPECT_NEAR(yaw, 0.0f, 1e-4f);
}

TEST(Calibration, StandingRejectsMovement) {
    StandingCalibrator c;
    for (int i = 0; i < 60; ++i) c.addSample({0, 1.5f + 0.002f * i, 0}, Quat::identity(), 0);
    BodyProportions b;
    EXPECT_FALSE(c.finish(b, nullptr).ok);
}

TEST(Calibration, FloorAndValidation) {
    float off = 0;
    EXPECT_TRUE(calibrateFloor({0, 0.07f, 0}, 0.05f, &off).ok);
    EXPECT_NEAR(off, 0.02f, 1e-6f);
    EXPECT_FALSE(calibrateFloor({0, 1.2f, 0}, 0.05f, &off).ok);
    BodyProportions b = BodyProportions::reference();
    EXPECT_TRUE(validateBody(b).ok);
    b.height = 3.0f;
    EXPECT_FALSE(validateBody(b).ok);
}

TEST(Calibration, HornAlignmentRecoversRigidTransform) {
    Quat R = normalize(fromAxisAngle({0.3f, 1, 0.2f}, 1.1f));
    Vec3 T{0.4f, -0.2f, 1.5f};
    std::vector<Vec3> src, dst;
    for (int i = 0; i < 30; ++i) {
        Vec3 p{std::sin(i * 0.7f), std::cos(i * 1.3f) * 0.5f, std::sin(i * 0.2f + 2)};
        src.push_back(p);
        dst.push_back(rotate(R, p * 1.1f) + T);
    }
    RigidAlignment a = alignPointSets(src, dst, true);
    ASSERT_TRUE(a.ok);
    EXPECT_LT(angleBetween(a.rotation, R), 1e-3f);
    EXPECT_NEAR(a.scale, 1.1f, 1e-3f);
    EXPECT_LT(a.rmsError, 1e-4f);
}

TEST(CameraInput, FacingAlignmentMapsLandmarksIntoVr) {
    CameraInput cam;
    CameraInputConfig c; c.enabled = true;
    cam.configure(c);
    cam.alignFacing(0.0f);   // user faces camera while HMD looks down -Z
    shm::CameraBlock b{};
    b.magic = shm::kCameraMagic; b.landmarkCount = 33; b.personDetected = 1; b.timestampNs = 1000;
    for (auto& l : b.landmarks) { l = {0, 0, 0, 0.99f, 0.99f}; }
    // MediaPipe world coords: y down. Eyes 0.65 m above hip centre, left hip on image right (+x).
    b.landmarks[2] = {0.03f, -0.65f, 0, 0.99f, 0.99f};
    b.landmarks[5] = {-0.03f, -0.65f, 0, 0.99f, 0.99f};
    b.landmarks[23] = {0.1f, 0, 0, 0.99f, 0.99f};    // left hip
    b.landmarks[24] = {-0.1f, 0, 0, 0.99f, 0.99f};
    b.landmarks[27] = {0.1f, 0.85f, 0, 0.99f, 0.99f}; // left ankle
    Observation out[16];
    int n = cam.convert(b, {0, 1.6f, 0}, 2000, out, 16);
    ASSERT_GT(n, 0);
    const Observation* hip = nullptr; const Observation* la = nullptr;
    for (int i = 0; i < n; ++i) { if (out[i].joint == Joint::Hips) hip = &out[i]; if (out[i].joint == Joint::LeftAnkle) la = &out[i]; }
    ASSERT_TRUE(hip && la);
    EXPECT_NEAR(hip->position.y, 1.6f - 0.65f, 1e-4f);
    EXPECT_LT(la->position.x, 0.0f);   // subject's left is -X in VR when facing -Z
    EXPECT_NEAR(la->position.y, 1.6f - 0.65f - 0.85f, 1e-4f);
    EXPECT_EQ(hip->source, TrackingSource::Camera);
}

TEST(CameraInput, StaleFramesAreIgnored) {
    CameraInput cam;
    CameraInputConfig c; c.enabled = true; c.aligned = true;
    cam.configure(c);
    shm::CameraBlock b{};
    b.magic = shm::kCameraMagic; b.landmarkCount = 33; b.personDetected = 1; b.timestampNs = 0;
    for (auto& l : b.landmarks) l = {0, 0, 0, 1, 1};
    Observation out[16];
    EXPECT_EQ(cam.convert(b, {0, 1.6f, 0}, 1'000'000'000, out, 16), 0);
}
