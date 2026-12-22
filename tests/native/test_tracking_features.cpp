// SPDX-License-Identifier: Apache-2.0
#include <gtest/gtest.h>

#include <filesystem>
#include <fstream>
#include <random>
#include <sstream>

#include "core/pipeline.hpp"
#include "export/motion_export.hpp"
#include "inputs/simulation/simulator.hpp"
#include "outputs/vmc/vmc.hpp"
#include "quality/motion_quality.hpp"

using namespace kf;

namespace {
constexpr uint64_t kT0 = 10'000'000'000ull, kFrame = 11'111'111ull;
Observation tracker(Joint j, Vec3 p, uint64_t t, uint32_t id = 1, float conf = 0.95f) {
    Observation o; o.joint = j; o.position = p; o.timestampNs = t; o.deviceId = id; o.confidence = conf; return o;
}
EstimatorInput standing(uint64_t t) {
    EstimatorInput in; in.nowNs = t; in.head = {true, {{0, 1.6f, 0}, {}}, TrackingSource::Hmd, 1, t}; return in;
}
}  // namespace

// --------------------------------------------------------------- synchronization
TEST(ClockSync, EstimatesDriftThroughJitter) {
    ClockSync c;
    std::mt19937 rng(1);
    std::exponential_distribution<double> jitter(1.0 / 3e6);   // 3 ms mean extra delay
    double worst = 0;
    for (int i = 0; i < 90 * 60; ++i) {
        const double truth = 5e9 + i * 11.111e6;
        const double device = 777e9 + (truth - 5e9) * (1 - 100e-6);   // sender clock 100 ppm slow
        const double arrival = truth + 2e6 + jitter(rng);
        const uint64_t t = c.normalize(uint64_t(device), uint64_t(arrival));
        if (i > 90 * 20) worst = std::max(worst, std::fabs(double(t) - (truth + 2e6)));
    }
    EXPECT_NEAR(c.driftPpm(), 100, 25);
    EXPECT_LT(worst / 1e6, 1.0);          // raw arrival jitter exceeds 15 ms
    EXPECT_NEAR(c.extraLatencyMs(), 3.0, 1.5);
}
TEST(ClockSync, RestartsWhenTheDeviceClockJumps) {
    ClockSync c;
    c.normalize(1'000'000'000, 5'000'000'000);
    EXPECT_EQ(c.normalize(90'000'000'000, 5'011'000'000), 5'011'000'000u);
    EXPECT_EQ(c.resets(), 1);
}
TEST(SampleBuffer, SortsInterpolatesAndNeverExtrapolates) {
    SampleBuffer b;
    auto s = [](uint64_t t, float x) { TimedPose p; p.t = t; p.position = {x, 0, 0}; p.hasPosition = true; return p; };
    b.insert(s(100, 1)); b.insert(s(300, 3));
    EXPECT_EQ(b.insert(s(200, 2)), SampleBuffer::Insert::Reordered);
    EXPECT_EQ(b.insert(s(200, 2)), SampleBuffer::Insert::Duplicate);
    EXPECT_NEAR(b.at(250).position.x, 2.5f, 1e-5f);
    EXPECT_NEAR(b.at(900).position.x, 3, 1e-5f);
    EXPECT_NEAR(b.at(1).position.x, 1, 1e-5f);
    for (int i = 0; i < 40; ++i) b.insert(s(400 + i * 100, 1));
    EXPECT_EQ(b.size(), SampleBuffer::kCapacity);
    EXPECT_EQ(b.insert(s(50, 1)), SampleBuffer::Insert::TooOld);
}

// --------------------------------------------------------------- fusion
TEST(Fusion, SlowSourceIsInterpolatedSmoothly) {
    // 30 Hz camera of a joint moving at 1 m/s, engine at 90 Hz.
    auto worstStep = [](bool interpolate) {
        SensorFusion f; FusionConfig c; c.interpolate = interpolate; f.configure(c);
        std::array<FusedJoint, kJointCount> out{};
        float last = 0, worst = 0;
        for (int i = 0; i < 270; ++i) {
            const uint64_t t = kT0 + i * kFrame;
            if (i % 3 == 0) { auto o = tracker(Joint::Hips, {i / 90.0f, 1, 0}, t); o.source = TrackingSource::Camera; f.submit(o); }
            f.fuse(t, out);
            const float x = out[idx(Joint::Hips)].position.x;
            if (i > 90) worst = std::max(worst, std::fabs(x - last - 1 / 90.0f));
            last = x;
        }
        return worst;
    };
    EXPECT_GT(worstStep(false), 0.015f);
    EXPECT_LT(worstStep(true), 0.004f);
}
TEST(Fusion, RejectsGlitchesButAcceptsRealMoves) {
    SensorFusion f; f.configure({});
    std::array<FusedJoint, kJointCount> out{};
    uint64_t t = kT0;
    for (int i = 0; i < 30; ++i, t += kFrame) { f.submit(tracker(Joint::Hips, {0, 1, 0}, t)); f.fuse(t, out); }
    f.submit(tracker(Joint::Hips, {3, 1, 0}, t)); f.fuse(t, out); t += kFrame;
    EXPECT_NEAR(out[idx(Joint::Hips)].position.x, 0, 1e-4f);
    for (int i = 0; i < 40; ++i, t += kFrame) { f.submit(tracker(Joint::Hips, {2, 1, 0}, t)); f.fuse(t, out); }
    EXPECT_NEAR(out[idx(Joint::Hips)].position.x, 2, 1e-3f);
    EXPECT_GE(f.attribution(Joint::Hips)[0].glitches, 1u);
}
TEST(Fusion, HandoverBetweenSourcesIsContinuousAndAttributed) {
    SensorFusion f; f.configure({});
    std::array<FusedJoint, kJointCount> out{};
    float last = 0, worst = 0;
    for (int i = 0; i < 270; ++i) {
        const uint64_t t = kT0 + i * kFrame;
        if (i < 90 || i > 180) f.submit(tracker(Joint::Hips, {0, 1, 0}, t));
        auto cam = tracker(Joint::Hips, {0.2f, 1, 0}, t, 2, 0.8f); cam.source = TrackingSource::Camera; f.submit(cam);
        f.fuse(t, out);
        const float x = out[idx(Joint::Hips)].position.x;
        if (i) worst = std::max(worst, std::fabs(x - last));
        last = x;
        if (i == 80) {
            float sum = 0;
            for (const auto& s : f.attribution(Joint::Hips)) { sum += s.positionShare; if (s.source == TrackingSource::Camera) EXPECT_EQ(s.positionShare, 0); }
            EXPECT_NEAR(sum, 1, 1e-5f);
        }
        if (i == 170) EXPECT_NEAR(x, 0.2f, 1e-3f);
    }
    EXPECT_NEAR(last, 0, 1e-3f);
    EXPECT_LT(worst, 0.02f);   // a hard switch would step 0.2 m
}
TEST(Fusion, ImuYawDriftIsCorrectedByTracker) {
    SensorFusion f; f.configure({});
    std::array<FusedJoint, kJointCount> out{};
    uint64_t t = kT0;
    auto feed = [&](bool withTracker, float imuYaw) {
        Observation imu; imu.joint = Joint::Hips; imu.hasPosition = false; imu.source = TrackingSource::Imu; imu.deviceId = 7;
        imu.timestampNs = t; imu.rotation = yawRotation(imuYaw); f.submit(imu);
        if (withTracker) f.submit(tracker(Joint::Hips, {0, 1, 0}, t));
        f.fuse(t, out); t += kFrame;
    };
    for (int i = 0; i < 90 * 40; ++i) feed(true, 0.5f);
    for (int i = 0; i < 90; ++i) feed(false, 0.5f);
    EXPECT_NEAR(yawOf(out[idx(Joint::Hips)].rotation), 0, 0.03f);
    EXPECT_EQ(f.resetImuYaw(1.0f), 1);
    feed(false, 0.5f);
    EXPECT_NEAR(yawOf(out[idx(Joint::Hips)].rotation), 1.0f, 1e-3f);
}

// --------------------------------------------------------------- contact
TEST(FootContact, LocksAPlantedFootAndReleasesSmoothly) {
    FootContact c; ContactConfig cfg;
    std::mt19937 rng(2); std::normal_distribution<float> n(0, 0.001f);
    const float dt = 1 / 90.0f;
    FootContactResult r; Vec3 anchor, prev;
    float slide = 0, worst = 0;
    for (int i = 0; i < 180; ++i) {
        FootInput in; in.ankle = {n(rng) + i * 0.0002f, 0.066f, n(rng)}; in.toe = in.ankle + Vec3{0, -0.066f, -0.15f};
        r = c.update(in, cfg, dt);
        if (i == 60) anchor = r.ankle;
        if (i > 60) slide = std::max(slide, std::hypot(r.ankle.x - anchor.x, r.ankle.z - anchor.z));
    }
    EXPECT_EQ(r.state, ContactState::Flat); EXPECT_TRUE(r.locked); EXPECT_LT(slide, 1e-5f);
    prev = r.ankle;
    for (int i = 0; i < 40; ++i) {   // lift and step forward at 1.5 m/s
        FootInput in; in.ankle = {0.036f, 0.066f + std::min(0.12f, i * 0.02f), -i * 1.5f * dt}; in.toe = in.ankle;
        r = c.update(in, cfg, dt);
        worst = std::max(worst, distance(r.ankle, prev)); prev = r.ankle;
    }
    EXPECT_EQ(r.state, ContactState::Swing); EXPECT_FALSE(r.locked);
    EXPECT_LT(worst, 0.045f);
    EXPECT_NEAR(r.ankle.z, -39 * 1.5f * dt, 1e-4f);
}
TEST(FootContact, HeelToeAndLowConfidence) {
    ContactConfig cfg; const float dt = 1 / 90.0f;
    auto settle = [&](float ankleY, float toeY, float conf, BodyPose pose) {
        FootContact c; FootContactResult r;
        for (int i = 0; i < 60; ++i) { FootInput in; in.ankle = {0, ankleY, 0}; in.toe = {0, toeY, -0.15f}; in.toeObserved = true; in.confidence = conf; in.pose = pose; r = c.update(in, cfg, dt); }
        return r;
    };
    EXPECT_EQ(settle(0.066f, 0.12f, 1, BodyPose::Standing).state, ContactState::Heel);
    EXPECT_EQ(settle(0.20f, 0.0f, 1, BodyPose::Standing).state, ContactState::Toe);
    EXPECT_FALSE(settle(0.066f, 0, 0.1f, BodyPose::Standing).locked);
    EXPECT_FALSE(settle(0.066f, 0, 1, BodyPose::LyingBack).locked);
}

// --------------------------------------------------------------- anatomy
TEST(Anatomy, BoneLengthsHoldThroughEveryPose) {
    ProfileConfig prof; prof.estimation.smoothing = 0;
    Pipeline p; p.configure(prof);
    Simulator sim(1.7f);
    const auto& b = prof.body;
    for (int i = 0; i < int(Simulator::kCycleSeconds * 90); ++i) {
        EstimatorInput in; sim.sample(i / 90.0, kT0 + i * kFrame, in);
        ASSERT_TRUE(p.step(in, nullptr));
        const auto& f = p.frame();
        for (int s = 0; s < 2; ++s) {
            const Joint k = s ? Joint::RightKnee : Joint::LeftKnee, a = s ? Joint::RightAnkle : Joint::LeftAnkle;
            ASSERT_NEAR(distance(f[k].position, f[a].position), b.shin, 0.004f) << "frame " << i;
            ASSERT_TRUE(isFinite(f[k].position) && isFinite(f[a].rotation));
        }
    }
}
TEST(Anatomy, MeasuredJointsAreReportedNotMoved) {
    BodyProportions b = BodyProportions::reference();
    Positions p{};
    p[idx(Joint::Hips)] = {0, 0.9f, 0}; p[idx(Joint::Chest)] = {0, 1.15f, 0}; p[idx(Joint::UpperChest)] = {0, 1.28f, 0};
    p[idx(Joint::Neck)] = {0, 1.4f, 0};
    p[idx(Joint::LeftKnee)] = {-0.08f, 0.5f, 0}; p[idx(Joint::RightKnee)] = {0.08f, 0.5f, 0};
    p[idx(Joint::LeftAnkle)] = {-0.08f, -0.4f, 0}; p[idx(Joint::RightAnkle)] = {0.08f, 0.08f, 0};
    const Vec3 before = p[idx(Joint::LeftAnkle)];
    TorsoFrame t{{0, 1, 0}, {1, 0, 0}, {0, 0, -1}};
    AnatomyReport r = applyAnatomy(p, b, {}, (1u << idx(Joint::LeftAnkle)) | (1u << idx(Joint::LeftKnee)), t, {0, 0, -1});
    EXPECT_EQ(distance(before, p[idx(Joint::LeftAnkle)]), 0);
    EXPECT_TRUE(r.conflicts & (1u << idx(Joint::LeftAnkle)));
    EXPECT_GT(r.maxLengthError, 0.3f);
}
TEST(Anatomy, SegmentDistance) {
    EXPECT_NEAR(segmentDistance({0, 0, 0}, {1, 0, 0}, {0.5f, 1, -1}, {0.5f, 1, 1}), 1, 1e-5f);
    EXPECT_NEAR(segmentDistance({0, 0, 0}, {1, 0, 0}, {3, 0, 0}, {4, 0, 0}), 2, 1e-5f);
}

// --------------------------------------------------------------- recovery
TEST(Recovery, StagesAreVisibleBoundedAndSmooth) {
    ProfileConfig prof; prof.estimation.smoothing = 0;
    Pipeline p; p.configure(prof);
    const Joint J = Joint::Hips;
    Vec3 prev; float worst = 0; double staleUntil = 0;
    bool sawPredicted = false, sawReconstructed = false, sawEstimated = false;
    for (int i = 0; i < 450; ++i) {
        const uint64_t t = kT0 + i * kFrame;
        const bool on = i < 180 || i > 360;
        if (on) p.submit(tracker(J, {0.15f, 0.92f, 0}, t));
        EstimatorInput in = standing(t);
        ASSERT_TRUE(p.step(in, nullptr));
        const JointState& s = p.frame()[J];
        if (i > 90) worst = std::max(worst, distance(s.position, prev));
        prev = s.position;
        if (i == 170) { EXPECT_EQ(s.source, TrackingSource::PhysicalTracker); EXPECT_EQ(p.estimator().recovery(J), RecoveryState::Tracking); }
        if (i > 180 && i <= 360) {
            sawPredicted |= s.source == TrackingSource::Predicted;
            sawReconstructed |= s.source == TrackingSource::Reconstructed;
            sawEstimated |= s.source == TrackingSource::Estimated;
            if (s.source == TrackingSource::Predicted) staleUntil = (i - 180) / 90.0;
        }
    }
    EXPECT_TRUE(sawPredicted && sawReconstructed && sawEstimated);
    EXPECT_LT(staleUntil, 0.5);
    EXPECT_LT(worst, 0.015f);
    EXPECT_EQ(p.frame()[J].source, TrackingSource::PhysicalTracker);
}

// --------------------------------------------------------------- classification
TEST(Classifier, DetectsAJumpAndLanding) {
    ProfileConfig prof; Pipeline p; p.configure(prof);
    bool jumped = false;
    for (int i = 0; i < 270; ++i) {
        const float t = i / 90.0f - 1;
        const float h = t > 0 && t < 0.5f ? 2.45f * t - 4.9f * t * t : 0;   // ballistic, 31 cm
        EstimatorInput in = standing(kT0 + i * kFrame);
        in.head.pose.position.y = 0.936f * 1.7f + h;
        p.step(in, nullptr);
        jumped |= p.frame().pose == BodyPose::Jumping;
        if (i < 85) EXPECT_NE(p.frame().pose, BodyPose::Jumping);
    }
    EXPECT_TRUE(jumped);
    EXPECT_EQ(p.frame().pose, BodyPose::Standing);
}

// --------------------------------------------------------------- personalization
TEST(Personalization, LearnsOnlyWhenAskedAndRoundTrips) {
    auto run = [](bool learn) {
        ProfileConfig prof; prof.estimation.smoothing = 0; prof.personalizationLearning = learn; prof.personalizationEnabled = learn;
        Pipeline p; p.configure(prof);
        Vec3 base;
        for (int i = 0; i < 2000; ++i) {
            const uint64_t t = kT0 + i * kFrame;
            EstimatorInput in = standing(t);
            if (i == 300) base = p.frame()[Joint::Hips].position;
            if (i > 300 && i < 1500) p.submit(tracker(Joint::Hips, base + Vec3{0.05f, 0, 0}, t));
            p.step(in, nullptr);
        }
        return std::pair{p.frame()[Joint::Hips].position.x - base.x, p.estimator().personalization().toJson()};
    };
    const auto off = run(false), on = run(true);
    EXPECT_NEAR(off.first, 0, 0.003f);
    EXPECT_NEAR(on.first, 0.05f, 0.008f);
    Personalization m;
    EXPECT_TRUE(m.fromJson(on.second));
    EXPECT_EQ(m.toJson(), on.second);
    EXPECT_FALSE(m.fromJson(nlohmann::json::parse(R"({"format":"other"})")));
    EXPECT_EQ(m.samples(), 0u);
}

// --------------------------------------------------------------- quality
TEST(Quality, JitterMetricMatchesInjectedNoiseAndLowersScore) {
    auto measure = [](float sigma) {
        MotionQuality q; std::mt19937 rng(3); std::normal_distribution<float> n(0, sigma > 0 ? sigma : 1e-9f);
        SkeletonFrame f;
        for (int i = 0; i < 1800; ++i) {
            f.timestampNs = kT0 + i * kFrame;
            for (auto& j : f.joints) { j.valid = true; j.confidence = 0.9f; j.position = {i * 0.005f + n(rng), 1 + n(rng), n(rng)}; }
            QualityFrame qf; qf.frame = &f; qf.calibrated = true; q.add(qf);
        }
        return q.report();
    };
    const auto clean = measure(0), noisy = measure(0.002f);
    EXPECT_NEAR(noisy["metrics"]["positionJitterMm"].get<double>(), 2 * std::sqrt(3.0), 0.3);
    EXPECT_GT(clean["score"].get<double>(), noisy["score"].get<double>() + 10);
    EXPECT_TRUE(clean["components"]["latency"].is_null());
    MotionQuality empty; EXPECT_TRUE(empty.report()["score"].is_null());
}

// --------------------------------------------------------------- VMC and export
TEST(Vmc, HumanoidReconstructsTheSkeleton) {
    ProfileConfig prof; prof.estimation.smoothing = 0; Pipeline p; p.configure(prof);
    Simulator sim(1.7f); EstimatorInput in;
    for (int i = 0; i < 700; ++i) { sim.sample(i / 90.0, kT0 + i * kFrame, in); p.step(in, nullptr); }
    const auto bones = vmc::toHumanoid(p.frame(), prof.body);
    std::array<Transform, vmc::kBoneCount> w;
    for (int i = 0; i < vmc::kBoneCount; ++i) {
        const Transform l{bones[i].localPosition, bones[i].localRotation};
        w[i] = bones[i].parent < 0 ? l : w[bones[i].parent] * l;
    }
    EXPECT_LT(distance(w[13].position, p.frame()[Joint::LeftAnkle].position), 1e-3f);
    EXPECT_LT(distance(w[10].position, p.frame()[Joint::RightHand].position), 1e-3f);
    int ok = 0, boneMsgs = 0; size_t largest = 0;
    vmc::encodeFrame(p.frame(), prof.body, 1, true, [&](const uint8_t* d, size_t n) {
        largest = std::max(largest, n);
        EXPECT_TRUE(osc::parse({d, n}, [&](const osc::Message& m) {
            if (m.address == "/VMC/Ext/OK") ok += int(m.floats[0]);
            if (m.address == "/VMC/Ext/Bone/Pos") { ++boneMsgs; EXPECT_EQ(m.typeTags, ",sfffffff"); }
        }));
    });
    EXPECT_EQ(ok, 1); EXPECT_EQ(boneMsgs, vmc::kBoneCount); EXPECT_LE(largest, 1400u);
}
TEST(Export, WritesConsistentFiles) {
    namespace fs = std::filesystem;
    ProfileConfig prof; Pipeline p; p.configure(prof); Simulator sim(1.7f);
    const auto dir = fs::temp_directory_path();
    std::unique_ptr<MotionExporter> e[3]; const char* fmt[3] = {"bvh", "csv", "json"};
    fs::path files[3];
    for (int i = 0; i < 3; ++i) { files[i] = dir / (std::string("kf_export_test.") + fmt[i]); e[i] = MotionExporter::create(fmt[i], files[i].string(), prof.body, 90); ASSERT_TRUE(e[i]); }
    for (int i = 0; i < 90; ++i) { EstimatorInput in; sim.sample(i / 90.0, kT0 + i * kFrame, in); const bool ok = p.step(in, nullptr); for (auto& x : e) x->frame(p.frame(), ok); }
    for (auto& x : e) EXPECT_TRUE(x->finish());
    auto read = [](const fs::path& f) { std::ifstream s(f); std::stringstream b; b << s.rdbuf(); return b.str(); };
    const auto j = nlohmann::json::parse(read(files[2]));
    EXPECT_EQ(j["frames"].size(), 90u); EXPECT_EQ(j["frames"][0]["j"].size(), size_t(kJointCount));
    const std::string csv = read(files[1]);
    EXPECT_EQ(std::count(csv.begin(), csv.end(), '\n'), 1 + 90 * kJointCount);
    std::istringstream bvh(read(files[0])); std::string line; int channels = 0, rows = 0, values = 0; bool motion = false;
    while (std::getline(bvh, line)) {
        if (const auto c = line.find("CHANNELS "); c != std::string::npos) channels += std::stoi(line.substr(c + 9));
        if (motion && line.rfind("Frame", 0) != 0) { ++rows; std::istringstream v(line); double x; values = 0; while (v >> x) ++values; EXPECT_EQ(values, channels); }
        if (line == "MOTION") motion = true;
    }
    EXPECT_EQ(rows, 90); EXPECT_EQ(channels, 6 + 3 * (vmc::kBoneCount - 1));
    EXPECT_FALSE(MotionExporter::create("fbx", (dir / "x").string(), prof.body, 90));
    for (auto& f : files) fs::remove(f);
}

// --------------------------------------------------------------- compatibility
TEST(Compatibility, OldOscAddressesStillWorkAndTimetagsAreUsed) {
    NetworkInputDecoder d; NetworkInputConfig c; c.enabled = true; d.configure(c);
    uint8_t buf[256]; osc::Writer w(buf, sizeof buf);
    const float v[8] = {0, 1, 0, 1, 0, 0, 0, 0.9f};
    w.message("/fbs/joint/Hips", v);
    int n = d.decode({buf, w.size()}, kT0, [&](const Observation& o) { EXPECT_EQ(o.joint, Joint::Hips); EXPECT_EQ(o.timestampNs, kT0); });
    EXPECT_EQ(n, 1);
    auto bundle = [&](uint64_t senderNs) {
        w.clear(); w.beginBundle(); const size_t p = w.beginElement(); w.message("/kineforge/joint/Hips", v); w.endElement(p);
        const uint64_t tt = osc::nsToTimetag(senderNs);
        for (int i = 0; i < 8; ++i) buf[8 + i] = uint8_t(tt >> (56 - 8 * i));
    };
    uint64_t t1 = 0, t2 = 0;
    bundle(3'000'000'000); d.decode({buf, w.size()}, kT0, [&](const Observation& o) { t1 = o.timestampNs; });
    bundle(3'010'000'000); d.decode({buf, w.size()}, kT0 + 25'000'000, [&](const Observation& o) { t2 = o.timestampNs; });
    EXPECT_NEAR(double(t2 - t1), 10e6, 1e3);   // 10 ms apart at the sender, 25 ms at arrival
}
TEST(Compatibility, Version2ProfileKeepsDefaultsForNewSections) {
    auto j = nlohmann::json::parse(R"({"schemaVersion":2,"name":"Old"})");
    std::string warn;
    ProfileConfig p = profileFromJson(j, &warn);
    EXPECT_TRUE(warn.empty()); EXPECT_TRUE(p.estimation.contact.enabled); EXPECT_FALSE(p.vmcTarget.enabled); EXPECT_FALSE(p.personalizationLearning);
    p.estimation.contact.lockFeet = false; p.estimation.recovery.holdSeconds = 0.3f; p.vmcTarget.enabled = true; p.avatar = {{"name", "Test"}};
    ProfileConfig q = profileFromJson(profileToJson(p));
    EXPECT_FALSE(q.estimation.contact.lockFeet); EXPECT_NEAR(q.estimation.recovery.holdSeconds, 0.3f, 1e-6f);
    EXPECT_TRUE(q.vmcTarget.enabled); EXPECT_EQ(q.avatar["name"], "Test");
}
