// SPDX-License-Identifier: Apache-2.0
#include <gtest/gtest.h>

#include <vector>

#include "inverse-kinematics/ik.hpp"

using namespace kf;

TEST(TwoBoneIK, PreservesBoneLengthsAndReachesTarget) {
    Vec3 root{0, 1, 0};
    for (int i = 0; i < 40; ++i) {
        Vec3 target{std::sin(i * 0.4f) * 0.3f, 0.3f + 0.01f * i, std::cos(i * 0.9f) * 0.3f};
        TwoBoneResult r = solveTwoBone(root, target, root + Vec3{0, 0, -1}, 0.42f, 0.42f);
        EXPECT_NEAR(distance(root, r.mid), 0.42f, 1e-4f);
        EXPECT_NEAR(distance(r.mid, r.end), 0.42f, 1e-4f);
        if (r.reached) EXPECT_LT(distance(r.end, target), 1e-4f);
    }
}

TEST(TwoBoneIK, BendsTowardPole) {
    Vec3 root{0, 1, 0}, target{0, 0.3f, 0};
    TwoBoneResult fwd = solveTwoBone(root, target, {0, 0.6f, -1}, 0.45f, 0.45f);
    EXPECT_LT(fwd.mid.z, -0.1f);   // knee forward (-Z)
    TwoBoneResult back = solveTwoBone(root, target, {0, 0.6f, 1}, 0.45f, 0.45f);
    EXPECT_GT(back.mid.z, 0.1f);
}

TEST(TwoBoneIK, ClampsUnreachableTarget) {
    TwoBoneResult r = solveTwoBone({0, 1, 0}, {0, -5, 0}, {0, 0, -1}, 0.4f, 0.4f);
    EXPECT_FALSE(r.reached);
    EXPECT_NEAR(distance(Vec3{0, 1, 0}, r.end), 0.8f, 1e-3f);
    EXPECT_TRUE(isFinite(r.mid));
}

TEST(TwoBoneIK, DegeneratePoleIsDeterministic) {
    TwoBoneResult r = solveTwoBone({0, 1, 0}, {0, 0.4f, 0}, {0, 0.2f, 0}, 0.4f, 0.4f);
    EXPECT_TRUE(isFinite(r.mid));
    EXPECT_NEAR(distance(Vec3{0, 1, 0}, r.mid), 0.4f, 1e-4f);
}

TEST(Fabrik, ConvergesAndPreservesLengths) {
    std::vector<Vec3> pts = {{0, 0, 0}, {0, 0.2f, 0}, {0, 0.4f, 0}, {0, 0.6f, 0}};
    const float lens[] = {0.2f, 0.2f, 0.2f};
    Vec3 target{0.2f, 0.45f, 0.1f};
    float err = solveFabrik(pts, lens, target);
    EXPECT_LT(err, 1e-3f);
    for (int i = 0; i < 3; ++i) EXPECT_NEAR(distance(pts[i], pts[i + 1]), lens[i], 1e-4f);
    EXPECT_NEAR(pts[0].y, 0, 1e-6f);   // root fixed
}

TEST(Fabrik, UnreachableStretchesStraight) {
    std::vector<Vec3> pts = {{0, 0, 0}, {0, 0.2f, 0}, {0, 0.4f, 0}};
    const float lens[] = {0.2f, 0.2f};
    float err = solveFabrik(pts, lens, {0, 2, 0});
    EXPECT_NEAR(err, 1.6f, 1e-4f);
    EXPECT_NEAR(pts[2].y, 0.4f, 1e-4f);
}

TEST(Hinge, EnforcesSide) {
    Vec3 m = enforceHingeSide({0, 1, 0}, {0, 0.5f, 0.2f}, {0, 0, 0}, {0, 0, -1});
    EXPECT_LT(m.z, 0);
}
