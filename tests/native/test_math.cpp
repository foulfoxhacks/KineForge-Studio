// SPDX-License-Identifier: Apache-2.0
#include <gtest/gtest.h>

#include "mathematics/math.hpp"
#include "outputs/vrchat-osc/vrchat_osc.hpp"

using namespace kf;

static void expectNear(const Vec3& a, const Vec3& b, float eps = 1e-4f) {
    EXPECT_NEAR(a.x, b.x, eps); EXPECT_NEAR(a.y, b.y, eps); EXPECT_NEAR(a.z, b.z, eps);
}
static void expectSameRotation(const Quat& a, const Quat& b, float epsRad = 1e-3f) {
    EXPECT_LT(angleBetween(a, b), epsRad);
}

TEST(Math, QuaternionNormalization) {
    Quat q = normalize(Quat{2, 0, 0, 0});
    EXPECT_FLOAT_EQ(q.w, 1);
    Quat r = normalize(Quat{1, 2, 3, 4});
    EXPECT_NEAR(qlength(r), 1.0f, 1e-6f);
    Quat bad = normalize(Quat{0, 0, 0, 0});
    EXPECT_FLOAT_EQ(bad.w, 1);   // degenerate -> identity, never NaN
    Quat nan = normalize(Quat{NAN, 0, 0, 0});
    EXPECT_TRUE(isFinite(nan));
}

TEST(Math, RotateAxis) {
    Quat q = fromAxisAngle({0, 1, 0}, kPi / 2);
    expectNear(rotate(q, {0, 0, -1}), {-1, 0, 0});   // yaw +90 turns forward (-Z) to the left (-X)
    expectNear(rotate(conjugate(q), rotate(q, {0.3f, 0.5f, -0.2f})), {0.3f, 0.5f, -0.2f});
}

TEST(Math, TransformComposition) {
    Transform a{{1, 2, 3}, fromAxisAngle({0, 1, 0}, 0.7f)};
    Transform b{{-0.5f, 0.2f, 0.1f}, fromAxisAngle({1, 0, 0}, -0.3f)};
    Vec3 p{0.2f, -0.4f, 0.9f};
    expectNear((a * b).apply(p), a.apply(b.apply(p)));
    expectNear((a * a.inverse()).position, {0, 0, 0});
    expectSameRotation((a * a.inverse()).rotation, Quat::identity());
}

TEST(Math, LookRotationAndFromTo) {
    Vec3 f = normalize(Vec3{1, 0.2f, -1});
    Quat q = lookRotation(f, {0, 1, 0});
    expectNear(rotate(q, {0, 0, -1}), f);
    EXPECT_GT(rotate(q, {0, 1, 0}).y, 0.9f);
    Quat ft = fromTo({0, 1, 0}, {1, 0, 0});
    expectNear(rotate(ft, {0, 1, 0}), {1, 0, 0});
    Quat opp = fromTo({0, 1, 0}, {0, -1, 0});
    expectNear(rotate(opp, {0, 1, 0}), {0, -1, 0});
}

TEST(Math, SlerpContinuityAcrossHemisphere) {
    Quat a = fromAxisAngle({0, 1, 0}, 0.1f);
    Quat b = fromAxisAngle({0, 1, 0}, 0.3f);
    Quat bNeg{-b.w, -b.x, -b.y, -b.z};   // same rotation, opposite sign
    Quat m1 = slerp(a, b, 0.5f), m2 = slerp(a, bNeg, 0.5f);
    expectSameRotation(m1, m2);
    expectSameRotation(m1, fromAxisAngle({0, 1, 0}, 0.2f));
    // Rotation continuity: a stream with sign flips stays continuous after alignment.
    Quat prev = a;
    for (int i = 0; i < 100; ++i) {
        Quat q = fromAxisAngle({0.2f, 1, 0.1f}, i * 0.05f);
        if (i % 2) q = {-q.w, -q.x, -q.y, -q.z};
        Quat al = alignHemisphere(q, prev);
        EXPECT_GE(qdot(al, prev), 0);
        prev = al;
    }
}

TEST(CoordinateConversion, UnityPositionMirror) {
    expectNear(vrchat::toUnityPosition({1, 2, 3}), {1, 2, -3});
    // Forward in canonical (-Z) is forward in Unity (+Z).
    expectNear(vrchat::toUnityPosition({0, 0, -1}), {0, 0, 1});
}

TEST(CoordinateConversion, UnityRotationMatchesMirroredVectors) {
    // For every rotation R and vector v: M(R v) == R_unity (M v). Never a blind negation.
    for (int i = 0; i < 50; ++i) {
        Vec3 axis = normalize(Vec3{std::sin(i * 1.3f), std::cos(i * 0.7f), std::sin(i * 2.1f + 1)});
        Quat q = fromAxisAngle(axis, i * 0.13f - 3.0f);
        Quat u = vrchat::toUnityRotation(q);
        Vec3 v{0.3f, -0.8f, 0.5f};
        expectNear(vrchat::toUnityPosition(rotate(q, v)), rotate(u, vrchat::toUnityPosition(v)));
    }
}

TEST(CoordinateConversion, UnityEulerRoundTrip) {
    for (float x : {-60.f, -10.f, 0.f, 25.f, 80.f})
        for (float y : {-170.f, -90.f, 0.f, 45.f, 135.f})
            for (float z : {-120.f, 0.f, 30.f}) {
                Quat q = vrchat::unityQuatFromEuler({x, y, z});
                Vec3 e = vrchat::unityEulerZXY(q);
                expectSameRotation(vrchat::unityQuatFromEuler(e), q, 2e-3f);
                expectNear(e, {x, y, z}, 0.05f);
            }
}

TEST(CoordinateConversion, YawTurnAppearsAsUnityYaw) {
    // Turning left by 90 deg (canonical +Y rotation) is -90 yaw in Unity (left-handed).
    Quat left = fromAxisAngle({0, 1, 0}, kPi / 2);
    Vec3 e = vrchat::unityEulerZXY(vrchat::toUnityRotation(left));
    EXPECT_NEAR(e.y, -90.0f, 0.01f);
    EXPECT_NEAR(e.x, 0.0f, 0.01f);
    EXPECT_NEAR(e.z, 0.0f, 0.01f);
}
