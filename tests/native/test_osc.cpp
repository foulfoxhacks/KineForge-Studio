// SPDX-License-Identifier: Apache-2.0
#include <gtest/gtest.h>

#include <vector>

#include "inputs/network/network_input.hpp"
#include "outputs/vrchat-osc/vrchat_osc.hpp"

using namespace kf;

TEST(Osc, MessageByteLayoutMatchesSpec) {
    uint8_t buf[128];
    osc::Writer w(buf, sizeof buf);
    const float v[3] = {1.0f, -2.5f, 0.0f};
    ASSERT_TRUE(w.message("/tracking/trackers/1/position", v));
    // "/tracking/trackers/1/position" = 29 chars -> padded to 32; ",fff" -> 8; 3 floats -> 12
    ASSERT_EQ(w.size(), 52u);
    EXPECT_EQ(std::string(reinterpret_cast<char*>(buf)), "/tracking/trackers/1/position");
    EXPECT_EQ(buf[29], 0); EXPECT_EQ(buf[31], 0);
    EXPECT_EQ(std::string(reinterpret_cast<char*>(buf + 32)), ",fff");
    // 1.0f big-endian = 3F 80 00 00 ; -2.5f = C0 20 00 00
    EXPECT_EQ(buf[40], 0x3F); EXPECT_EQ(buf[41], 0x80); EXPECT_EQ(buf[42], 0); EXPECT_EQ(buf[43], 0);
    EXPECT_EQ(buf[44], 0xC0); EXPECT_EQ(buf[45], 0x20);
}

TEST(Osc, AddressOfMultipleOfFourGetsFullPad) {
    uint8_t buf[64];
    osc::Writer w(buf, sizeof buf);
    ASSERT_TRUE(w.messageInt("/abc", 7));   // 4 chars -> needs 4 NULs
    EXPECT_EQ(w.size(), 8u + 4u + 4u);
}

TEST(Osc, ParseRoundTripAndBundles) {
    uint8_t buf[512];
    osc::Writer w(buf, sizeof buf);
    w.beginBundle();
    const float a[3] = {0.1f, 0.2f, 0.3f};
    size_t p = w.beginElement(); w.message("/a/b", a); w.endElement(p);
    p = w.beginElement(); w.messageString("/s", "hello"); w.endElement(p);
    std::vector<osc::Message> got;
    ASSERT_TRUE(osc::parse({buf, w.size()}, [&](const osc::Message& m) { got.push_back(m); }));
    ASSERT_EQ(got.size(), 2u);
    EXPECT_EQ(got[0].address, "/a/b");
    ASSERT_EQ(got[0].floats.size(), 3u);
    EXPECT_FLOAT_EQ(got[0].floats[2], 0.3f);
    EXPECT_EQ(got[1].strings.at(0), "hello");
}

TEST(Osc, RejectsMalformed) {
    const uint8_t junk[] = {'/', 'x', 0, 0, ',', 'f', 0, 0, 1, 2};   // truncated float
    EXPECT_FALSE(osc::parse({junk, sizeof junk}, [](const osc::Message&) {}));
    const uint8_t noslash[] = {'x', 0, 0, 0};
    EXPECT_FALSE(osc::parse({noslash, sizeof noslash}, [](const osc::Message&) {}));
    uint8_t big[16] = {'#', 'b', 'u', 'n', 'd', 'l', 'e', 0, 0, 0, 0, 0, 0, 0, 0, 1};
    EXPECT_TRUE(osc::parse({big, sizeof big}, [](const osc::Message&) {}));   // empty bundle ok
    EXPECT_FALSE(osc::parse({big, 15}, [](const osc::Message&) {}));
}

TEST(Osc, WriterNeverOverflows) {
    uint8_t buf[20];
    osc::Writer w(buf, sizeof buf);
    const float v[3] = {1, 2, 3};
    EXPECT_FALSE(w.message("/tracking/trackers/1/position", v));
    EXPECT_TRUE(w.overflowed());
    EXPECT_LE(w.size(), sizeof buf);
}

TEST(VrchatOsc, EncodesEnabledSlotsWithConversion) {
    SkeletonFrame f;
    for (auto& j : f.joints) { j.valid = true; j.confidence = 0.9f; }
    f[Joint::Hips].position = {0.1f, 0.9f, 0.25f};
    f[Joint::Hips].rotation = fromAxisAngle({0, 1, 0}, kPi / 2);
    vrchat::Config c = vrchat::Config::defaults();
    std::vector<std::vector<uint8_t>> packets;
    int n = vrchat::encodeFrame(f, c, [&](const uint8_t* d, size_t s) { packets.emplace_back(d, d + s); });
    EXPECT_EQ(n, 6);   // hips + 2 feet, position + rotation each
    ASSERT_EQ(packets.size(), 6u);
    osc::Message m;
    ASSERT_TRUE(osc::parse(packets[0], [&](const osc::Message& x) { m = x; }));
    EXPECT_EQ(m.address, "/tracking/trackers/1/position");
    EXPECT_FLOAT_EQ(m.floats[0], 0.1f);
    EXPECT_FLOAT_EQ(m.floats[2], -0.25f);   // Z mirrored for Unity
    ASSERT_TRUE(osc::parse(packets[1], [&](const osc::Message& x) { m = x; }));
    EXPECT_EQ(m.address, "/tracking/trackers/1/rotation");
    EXPECT_NEAR(m.floats[1], -90.0f, 0.01f);
}

TEST(VrchatOsc, SkipsLowConfidenceAndInvalid) {
    SkeletonFrame f;
    f[Joint::Hips] = {{0, 1, 0}, {}, 0.05f, TrackingSource::Estimated, true, 0};
    f[Joint::LeftAnkle].valid = false;
    f[Joint::RightAnkle] = {{0, 0.1f, 0}, {}, 0.9f, TrackingSource::Estimated, true, 0};
    int packets = 0;
    int n = vrchat::encodeFrame(f, vrchat::Config::defaults(), [&](const uint8_t*, size_t) { ++packets; });
    EXPECT_EQ(n, 2);
    EXPECT_EQ(packets, 2);
}

TEST(VrchatOsc, BundleModeSendsOnePacket) {
    SkeletonFrame f;
    for (auto& j : f.joints) { j.valid = true; j.confidence = 1; }
    vrchat::Config c = vrchat::Config::defaults();
    c.useBundle = true; c.sendHeadReference = true;
    int packets = 0, msgs = 0;
    std::vector<uint8_t> last;
    vrchat::encodeFrame(f, c, [&](const uint8_t* d, size_t s) { ++packets; last.assign(d, d + s); });
    EXPECT_EQ(packets, 1);
    ASSERT_TRUE(osc::parse(last, [&](const osc::Message&) { ++msgs; }));
    EXPECT_EQ(msgs, 8);
}

TEST(NetworkInput, DecodesVrchatFormatFromSlimeVrStyleSender) {
    // Round trip: our own VRChat encoder feeds the network decoder (same wire format SlimeVR uses).
    SkeletonFrame f;
    for (auto& j : f.joints) { j.valid = true; j.confidence = 1; }
    f[Joint::Hips].position = {0.2f, 1.0f, -0.4f};
    f[Joint::Hips].rotation = normalize(fromAxisAngle({0, 1, 0}, 0.5f) * fromAxisAngle({1, 0, 0}, 0.2f));
    NetworkInputDecoder dec;
    dec.configure({true});
    std::vector<Observation> obs;
    vrchat::encodeFrame(f, vrchat::Config::defaults(), [&](const uint8_t* d, size_t s) {
        dec.decode({d, s}, 5, [&](const Observation& o) { obs.push_back(o); });
    });
    ASSERT_FALSE(obs.empty());
    const Observation* hip = nullptr;
    for (auto& o : obs) if (o.joint == Joint::Hips && o.hasRotation) hip = &o;
    ASSERT_NE(hip, nullptr);
    EXPECT_NEAR(hip->position.z, -0.4f, 1e-5f);
    EXPECT_LT(angleBetween(hip->rotation, f[Joint::Hips].rotation), 1e-3f);
}

TEST(NetworkInput, NativeImuIsRotationOnly) {
    uint8_t buf[128];
    osc::Writer w(buf, sizeof buf);
    const float q[5] = {1, 0, 0, 0, 0.7f};
    w.message("/kineforge/imu/LeftKnee", q);
    NetworkInputDecoder dec;
    std::vector<Observation> obs;
    dec.decode({buf, w.size()}, 1, [&](const Observation& o) { obs.push_back(o); });
    ASSERT_EQ(obs.size(), 1u);
    EXPECT_FALSE(obs[0].hasPosition);
    EXPECT_EQ(obs[0].source, TrackingSource::Imu);
    EXPECT_FLOAT_EQ(obs[0].confidence, 0.7f);
}
