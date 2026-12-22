// SPDX-License-Identifier: Apache-2.0
#include <gtest/gtest.h>

#include <cstring>
#include <filesystem>
#include <fstream>
#include <vector>

#include "core/pipeline.hpp"
#include "diagnostics/replay.hpp"
#include "inputs/simulation/simulator.hpp"

using namespace kf;

TEST(Profile, RoundTripPreservesValues) {
    ProfileConfig p;
    p.name = "Test";
    p.body.deriveFromHeight(1.82f);
    p.body.heightSource = HeightSource::UserEntered;
    p.estimation.smoothing = 0.6f;
    p.vrchat.slots[4].enabled = true;
    p.steamvrMask = 1u << idx(Joint::Chest);
    p.fusion.mode[idx(Joint::LeftKnee)] = JointSourceMode::PreferCamera;
    p.pose.customPoses.push_back({"Lean", 0.8f, 1.0f, -70, -30, -180, 180, BodyPose::Crouching});
    p.trackerAssignments["LHR-1234"] = "Hips";
    ProfileConfig q = profileFromJson(profileToJson(p));
    EXPECT_EQ(q.name, "Test");
    EXPECT_NEAR(q.body.height, 1.82f, 1e-5f);
    EXPECT_EQ(q.body.heightSource, HeightSource::UserEntered);
    EXPECT_NEAR(q.estimation.smoothing, 0.6f, 1e-6f);
    EXPECT_TRUE(q.vrchat.slots[4].enabled);
    EXPECT_EQ(q.steamvrMask, 1u << idx(Joint::Chest));
    EXPECT_EQ(q.fusion.mode[idx(Joint::LeftKnee)], JointSourceMode::PreferCamera);
    ASSERT_EQ(q.pose.customPoses.size(), 1u);
    EXPECT_EQ(q.pose.customPoses[0].layout, BodyPose::Crouching);
    EXPECT_EQ(q.trackerAssignments.at("LHR-1234"), "Hips");
}

TEST(Profile, MigratesVersion0And1) {
    auto j = nlohmann::json::parse(R"({"name":"Old","smoothing":0.8,"height":1.6,"oscPort":9001,
                                       "outputs":{"vrchatOsc":{"feet":false}}})");
    int from = migrateProfile(j);
    EXPECT_EQ(from, 0);
    EXPECT_EQ(j["schemaVersion"], kProfileSchemaVersion);
    ProfileConfig p = profileFromJson(j);
    EXPECT_NEAR(p.estimation.smoothing, 0.8f, 1e-6f);
    EXPECT_NEAR(p.body.height, 1.6f, 1e-6f);
    EXPECT_EQ(p.body.heightSource, HeightSource::UserEntered);
    EXPECT_EQ(p.vrchatTarget.port, 9001);
    EXPECT_TRUE(p.vrchat.slots[0].enabled);
    EXPECT_FALSE(p.vrchat.slots[1].enabled);
}

TEST(Profile, InvalidValuesKeepDefaultsWithWarnings) {
    auto j = nlohmann::json::parse(R"({"schemaVersion":2,"body":{"height":9},"estimation":{"smoothing":"x"}})");
    std::string warn;
    ProfileConfig p = profileFromJson(j, &warn);
    EXPECT_NEAR(p.body.height, 1.70f, 1e-6f);
    EXPECT_FALSE(warn.empty());
}

TEST(Profile, BundledProfilesParse) {
    namespace fs = std::filesystem;
    fs::path dir = fs::path(KF_SOURCE_DIR) / "profiles";
    int count = 0;
    for (const auto& e : fs::directory_iterator(dir)) {
        if (e.path().extension() != ".json") continue;
        std::ifstream f(e.path());
        auto j = nlohmann::json::parse(f);
        std::string warn;
        ProfileConfig p = profileFromJson(j, &warn);
        EXPECT_TRUE(warn.empty()) << e.path() << ": " << warn;
        EXPECT_FALSE(p.name.empty());
        ++count;
    }
    EXPECT_GE(count, 8);
}

TEST(Replay, DeterministicReproduction) {
    namespace fs = std::filesystem;
    fs::path file = fs::temp_directory_path() / "kf_replay_test.kfrec";
    ProfileConfig prof;
    prof.estimation.smoothing = 0.4f;
    prof.estimation.predictionMs = 10;
    Simulator sim(1.7f);
    std::vector<SkeletonFrame> first;
    {
        Pipeline p; p.configure(prof);
        ReplayWriter w;
        ASSERT_TRUE(w.open(file.string()));
        for (int i = 0; i < 900; ++i) {
            EstimatorInput in;
            sim.sample(i / 90.0, 1'000'000'000ull + i * 11'111'111ull, in);
            // Record exactly what the estimator consumed (fusion output included).
            p.step(in, nullptr);
            w.write(in);
            first.push_back(p.frame());
        }
    }
    Estimator est;
    est.configure(prof.estimation, prof.body, prof.pose);
    ReplayReader r;
    ASSERT_TRUE(r.open(file.string()));
    EstimatorInput in;
    size_t i = 0;
    SkeletonFrame f;
    while (r.next(in)) {
        est.update(in, f);
        ASSERT_LT(i, first.size());
        for (int j = 0; j < kJointCount; ++j)
            ASSERT_EQ(std::memcmp(&f.joints[j].position, &first[i].joints[j].position, sizeof(Vec3)), 0) << "frame " << i;
        ++i;
    }
    EXPECT_EQ(i, first.size());
    r.close();
    fs::remove(file);
}

TEST(Pipeline, NetworkTrackerOverridesEstimate) {
    ProfileConfig prof;
    prof.network.enabled = true;
    prof.estimation.smoothing = 0;
    Pipeline p; p.configure(prof);
    uint64_t now = 1'000'000'000;
    for (int i = 0; i < 120; ++i, now += 11'111'111) {
        uint8_t buf[128];
        osc::Writer w(buf, sizeof buf);
        const float v[8] = {0.1f, 0.95f, 0.05f, 1, 0, 0, 0, 0.95f};
        w.message("/kineforge/joint/Hips", v);
        p.submitNetworkPacket({buf, w.size()}, now);
        EstimatorInput in;
        in.nowNs = now;
        in.head = {true, {{0, 1.6f, 0}, {}}, TrackingSource::Hmd, 1, now};
        ASSERT_TRUE(p.step(in, nullptr));
    }
    EXPECT_EQ(p.frame()[Joint::Hips].source, TrackingSource::PhysicalTracker);
    EXPECT_NEAR(p.frame()[Joint::Hips].position.x, 0.1f, 1e-3f);
}

TEST(Pipeline, EstimatePerformanceBudget) {
    ProfileConfig prof;
    Pipeline p; p.configure(prof);
    Simulator sim(1.7f);
    auto t0 = std::chrono::steady_clock::now();
    const int N = 9000;
    for (int i = 0; i < N; ++i) {
        EstimatorInput in;
        sim.sample(i / 90.0, 1'000'000'000ull + i * 11'111'111ull, in);
        p.step(in, nullptr);
    }
    double us = std::chrono::duration<double, std::micro>(std::chrono::steady_clock::now() - t0).count() / N;
    std::printf("[ perf ] pipeline step: %.2f us average over %d frames\n", us, N);
    EXPECT_LT(us, 10000.0);   // < 10 ms target (measured value is printed above)
}
