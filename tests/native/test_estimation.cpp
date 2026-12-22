// SPDX-License-Identifier: Apache-2.0
#include <gtest/gtest.h>

#include "estimation/estimator.hpp"
#include "inputs/simulation/simulator.hpp"

using namespace kf;

namespace {
constexpr uint64_t kStepNs = 11'111'111;   // 90 Hz

struct Rig {
    Estimator est;
    BodyProportions body;
    uint64_t now = 1'000'000'000;
    SkeletonFrame frame;
    explicit Rig(float smoothing = 0.0f, float height = 1.75f) {
        body.deriveFromHeight(height);
        body.heightSource = HeightSource::UserEntered;
        EstimatorConfig c;
        c.smoothing = smoothing;
        est.configure(c, body, ClassifierConfig{});
    }
    bool step(const EstimatorInput& base) {
        EstimatorInput in = base;
        in.nowNs = now;
        if (in.head.valid) in.head.timestampNs = now;
        now += kStepNs;
        return est.update(in, frame);
    }
    EstimatorInput headOnly(const Vec3& pos, const Quat& rot) const {
        EstimatorInput in;
        in.head = {true, {pos, rot}, TrackingSource::Hmd, 1.0f, now};
        return in;
    }
    void runSim(Simulator& sim, double seconds, double t0 = 0) {
        for (int i = 0; i < int(seconds * 90); ++i) {
            EstimatorInput in;
            sim.sample(t0 + i / 90.0, now, in);
            step(in);
        }
    }
};

void expectBoneLengths(const SkeletonFrame& f, const BodyProportions& b, float tol = 0.01f) {
    auto d = [&](Joint a, Joint c) { return distance(f[a].position, f[c].position); };
    EXPECT_NEAR(d(Joint::LeftKnee, Joint::LeftAnkle), b.shin, tol);
    EXPECT_NEAR(d(Joint::RightKnee, Joint::RightAnkle), b.shin, tol);
    EXPECT_NEAR(d(Joint::LeftShoulder, Joint::LeftElbow), b.upperArm, tol);
    EXPECT_NEAR(d(Joint::Hips, Joint::Chest), b.chestToHips, tol);
    EXPECT_NEAR(d(Joint::Chest, Joint::UpperChest), b.upperChestToChest, tol);
}
void expectAllFinite(const SkeletonFrame& f) {
    for (const auto& j : f.joints) { EXPECT_TRUE(isFinite(j.position)); EXPECT_TRUE(isFinite(j.rotation)); }
}
}  // namespace

TEST(Estimation, StandingProducesPlausibleBody) {
    Rig r;
    auto in = r.headOnly({0, r.body.eyeHeight, 0}, Quat::identity());
    for (int i = 0; i < 90; ++i) ASSERT_TRUE(r.step(in));
    const auto& f = r.frame;
    EXPECT_EQ(f.pose, BodyPose::Standing);
    expectAllFinite(f);
    expectBoneLengths(f, r.body);
    EXPECT_NEAR(f[Joint::LeftAnkle].position.y, r.body.ankleHeight, 0.02f);
    EXPECT_NEAR(f[Joint::RightAnkle].position.y, r.body.ankleHeight, 0.02f);
    EXPECT_LT(f[Joint::LeftAnkle].position.x, f[Joint::RightAnkle].position.x);   // left is -X
    EXPECT_GT(f[Joint::Hips].position.y, 0.45f * r.body.height);
    EXPECT_LT(f[Joint::Hips].position.y, f[Joint::Chest].position.y);
    // Hips face the HMD heading (-Z).
    Vec3 hipFwd = rotate(f[Joint::Hips].rotation, {0, 0, -1});
    EXPECT_LT(hipFwd.z, -0.9f);
    for (Joint j : {Joint::Hips, Joint::LeftKnee, Joint::LeftAnkle}) {
        EXPECT_EQ(f[j].source, TrackingSource::Estimated);
        EXPECT_GT(f[j].confidence, 0.2f);
    }
}

TEST(Estimation, CrouchingBendsKneesForward) {
    Rig r;
    auto stand = r.headOnly({0, r.body.eyeHeight, 0}, Quat::identity());
    for (int i = 0; i < 60; ++i) r.step(stand);
    auto crouch = r.headOnly({0, r.body.eyeHeight * 0.78f, 0}, fromAxisAngle({1, 0, 0}, -0.2f));
    for (int i = 0; i < 120; ++i) r.step(crouch);
    const auto& f = r.frame;
    EXPECT_EQ(f.pose, BodyPose::Crouching);
    EXPECT_LT(f[Joint::LeftKnee].position.z, f[Joint::LeftAnkle].position.z);    // knee ahead of ankle
    EXPECT_GT(f[Joint::Hips].position.z, f[Joint::Neck].position.z - 0.02f);      // hips counterbalance back
    expectBoneLengths(f, r.body);
}

TEST(Estimation, SittingRaisesThighsForward) {
    Rig r;
    ClassifierConfig cc; cc.mode = PoseMode::ForceSitting;
    EstimatorConfig c; c.smoothing = 0;
    r.est.configure(c, r.body, cc);
    auto sit = r.headOnly({0, r.body.eyeHeight * 0.72f, 0}, Quat::identity());
    for (int i = 0; i < 120; ++i) r.step(sit);
    const auto& f = r.frame;
    EXPECT_EQ(f.pose, BodyPose::Sitting);
    EXPECT_LT(f[Joint::LeftKnee].position.z, f[Joint::Hips].position.z - 0.25f);  // thighs forward
    EXPECT_NEAR(f[Joint::LeftKnee].position.y, f[Joint::Hips].position.y, 0.15f);  // roughly horizontal
    expectBoneLengths(f, r.body);
}

TEST(Estimation, AutoSittingNeedsStillness) {
    Rig r;
    auto sit = r.headOnly({0, r.body.eyeHeight * 0.70f, 0}, Quat::identity());
    for (int i = 0; i < 300; ++i) r.step(sit);
    EXPECT_EQ(r.frame.pose, BodyPose::Sitting);
}

TEST(Estimation, KneelingWithKneeObservations) {
    Rig r;
    auto in = r.headOnly({0, r.body.eyeHeight * 0.68f, 0}, Quat::identity());
    for (int k = 0; k < 2; ++k) {
        FusedJoint& kj = in.fused[idx(k == 0 ? Joint::LeftKnee : Joint::RightKnee)];
        kj.hasPosition = true; kj.position = {k == 0 ? -0.1f : 0.1f, 0.06f, -0.1f};
        kj.confidence = 0.9f; kj.source = TrackingSource::PhysicalTracker;
    }
    FusedJoint& hip = in.fused[idx(Joint::Hips)];
    hip.hasPosition = true; hip.position = {0, 0.62f, 0.05f}; hip.confidence = 0.9f; hip.source = TrackingSource::PhysicalTracker;
    for (int i = 0; i < 150; ++i) r.step(in);
    EXPECT_EQ(r.frame.pose, BodyPose::Kneeling);
    EXPECT_EQ(r.frame[Joint::Hips].source, TrackingSource::PhysicalTracker);
    EXPECT_NEAR(r.frame[Joint::Hips].position.y, 0.62f, 0.01f);
}

TEST(Estimation, LyingOnBackLaysBodyFlat) {
    Rig r;
    Quat faceUp = fromAxisAngle({1, 0, 0}, kPi / 2 - 0.1f);
    auto lie = r.headOnly({0, 0.2f, 0}, faceUp);
    for (int i = 0; i < 150; ++i) r.step(lie);
    const auto& f = r.frame;
    EXPECT_EQ(f.pose, BodyPose::LyingBack);
    for (Joint j : {Joint::Hips, Joint::Chest, Joint::LeftKnee, Joint::LeftAnkle}) EXPECT_LT(f[j].position.y, 0.35f);
    // Body extends away from the top of the head; head up points +Z here, so body goes -Z.
    EXPECT_LT(f[Joint::Hips].position.z, -0.3f);
    expectAllFinite(f);
}

TEST(Estimation, LyingSidesAndStomach) {
    struct Case { Quat q; BodyPose expect; };
    Quat faceDown = fromAxisAngle({1, 0, 0}, -kPi / 2 + 0.1f);
    Quat leftSide = fromAxisAngle({0, 0, 1}, kPi / 2) * fromAxisAngle({1, 0, 0}, 0.0f);
    Quat rightSide = fromAxisAngle({0, 0, 1}, -kPi / 2);
    for (const Case& c : {Case{faceDown, BodyPose::LyingStomach}, Case{leftSide, BodyPose::LyingLeft}, Case{rightSide, BodyPose::LyingRight}}) {
        Rig r;
        auto in = r.headOnly({0, 0.18f, 0}, c.q);
        for (int i = 0; i < 120; ++i) r.step(in);
        EXPECT_EQ(r.frame.pose, c.expect) << poseName(c.expect);
    }
}

TEST(Estimation, WalkingStepsFeetAndClassifies) {
    Rig r(0.3f);
    Simulator sim(1.75f);
    sim.setScript(SimScript::Walking);
    float minFootSep = 1e9f, maxTravel = 0;
    Vec3 startL;
    for (int i = 0; i < 90 * 4; ++i) {
        EstimatorInput in;
        sim.sample(i / 90.0, r.now, in);
        in.head.source = TrackingSource::Hmd;
        r.step(in);
        if (i == 90) startL = r.frame[Joint::LeftAnkle].position;
        if (i > 90) {
            maxTravel = std::max(maxTravel, distance(startL, r.frame[Joint::LeftAnkle].position));
            minFootSep = std::min(minFootSep, distance(r.frame[Joint::LeftAnkle].position, r.frame[Joint::RightAnkle].position));
        }
    }
    EXPECT_EQ(r.frame.pose, BodyPose::Walking);
    EXPECT_GT(maxTravel, 0.5f);      // feet actually move with the body
    EXPECT_GT(minFootSep, 0.03f);    // feet never collapse into each other
    expectAllFinite(r.frame);
}

TEST(Estimation, PartialTrackerLossFallsBackSmoothly) {
    Rig r;
    auto in = r.headOnly({0, r.body.eyeHeight, 0}, Quat::identity());
    FusedJoint& hip = in.fused[idx(Joint::Hips)];
    hip.hasPosition = true; hip.position = {0.05f, 0.95f, 0.02f}; hip.confidence = 0.95f; hip.source = TrackingSource::PhysicalTracker;
    for (int i = 0; i < 90; ++i) r.step(in);
    EXPECT_EQ(r.frame[Joint::Hips].source, TrackingSource::PhysicalTracker);
    Vec3 tracked = r.frame[Joint::Hips].position;
    // Tracker lost: output must not jump on the first frame, and must become an estimate.
    hip.hasPosition = false;
    r.step(in);
    EXPECT_LT(distance(r.frame[Joint::Hips].position, tracked), 0.03f);
    // The held pose is labelled as a prediction, never as live tracker data...
    EXPECT_EQ(r.frame[Joint::Hips].source, TrackingSource::Predicted);
    for (int i = 0; i < 90; ++i) r.step(in);
    // ...and has become a plain estimate within a second.
    EXPECT_EQ(r.frame[Joint::Hips].source, TrackingSource::Estimated);
    // Reacquisition: blends back in, no single-frame jump.
    hip.hasPosition = true;
    Vec3 before = r.frame[Joint::Hips].position;
    r.step(in);
    EXPECT_LT(distance(r.frame[Joint::Hips].position, before), 0.03f);
    for (int i = 0; i < 60; ++i) r.step(in);
    EXPECT_LT(distance(r.frame[Joint::Hips].position, hip.position), 0.01f);
}

TEST(Estimation, HmdLossPredictsBrieflyThenInvalidates) {
    Rig r;
    auto in = r.headOnly({0, r.body.eyeHeight, 0}, Quat::identity());
    for (int i = 0; i < 30; ++i) ASSERT_TRUE(r.step(in));
    in.head.valid = false;
    ASSERT_TRUE(r.step(in));
    EXPECT_EQ(r.frame[Joint::Head].source, TrackingSource::Predicted);
    for (int i = 0; i < 20; ++i) r.step(in);   // > 120 ms
    EXPECT_FALSE(r.step(in));
    EXPECT_FALSE(r.frame[Joint::Hips].valid);
}

TEST(Estimation, NoHeadEverMeansNoOutput) {
    Rig r;
    EstimatorInput in;
    EXPECT_FALSE(r.step(in));
    for (const auto& j : r.frame.joints) EXPECT_FALSE(j.valid);
}

TEST(Estimation, FullSimulationCycleStaysFinite) {
    Rig r(0.35f);
    Simulator sim(1.75f);
    std::array<int, 16> seen{};
    for (int i = 0; i < int(Simulator::kCycleSeconds * 90); ++i) {
        EstimatorInput in;
        sim.sample(i / 90.0, r.now, in);
        ASSERT_TRUE(r.step(in));
        seen[int(r.frame.pose)]++;
        for (const auto& j : r.frame.joints) ASSERT_TRUE(isFinite(j.position));
    }
    EXPECT_GT(seen[int(BodyPose::Walking)], 0);
    EXPECT_GT(seen[int(BodyPose::Crouching)] + seen[int(BodyPose::Squatting)], 0);
    EXPECT_GT(seen[int(BodyPose::LyingBack)], 0);
}

TEST(Classifier, HysteresisPreventsFlicker) {
    PoseClassifier c;
    ClassifierConfig cfg; cfg.allowAutoSitting = false;
    c.configure(cfg);
    PoseFeatures f;
    int switches = 0;
    BodyPose last = BodyPose::Standing;
    for (int i = 0; i < 900; ++i) {
        f.headHeightRatio = 0.90f + 0.012f * std::sin(i * 0.7f);   // noise around threshold
        auto r = c.update(f, 1 / 90.0f);
        if (r.pose != last) { ++switches; last = r.pose; }
    }
    EXPECT_LE(switches, 1);
}

TEST(Classifier, CustomPoseMatchesFirst) {
    PoseClassifier c;
    ClassifierConfig cfg;
    cfg.customPoses.push_back({"Leaning", 0.85f, 1.1f, -80, -40, -180, 180, BodyPose::Crouching});
    c.configure(cfg);
    PoseFeatures f; f.headHeightRatio = 0.95f; f.headPitchDeg = -60;
    PoseClassifier::Result r;
    for (int i = 0; i < 60; ++i) r = c.update(f, 1 / 90.0f);
    EXPECT_EQ(r.pose, BodyPose::Custom);
    EXPECT_EQ(r.layout, BodyPose::Crouching);
    EXPECT_EQ(r.customIndex, 0);
}
