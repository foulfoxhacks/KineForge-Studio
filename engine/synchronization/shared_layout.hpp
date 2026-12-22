// KineForge - shared-memory layouts (IPC protocol v1, see schemas/ipc-protocol.md).
// Every field has a fixed byte offset; the C# desktop and the Python camera host read the
// same offsets. Writers use a seqlock: seq is odd while writing, even when consistent.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstring>

namespace kf::shm {

constexpr const wchar_t* kPoseName = L"Local\\KineForge.Pose.v1";
constexpr const wchar_t* kCameraName = L"Local\\KineForge.Vision.v1";
constexpr uint32_t kPoseMagic = 0x5053464B;    // "KFSP"
constexpr uint32_t kCameraMagic = 0x4353464B;  // "KFSC"
constexpr uint32_t kVersion = 1;
constexpr size_t kPoseSize = 1024;
constexpr size_t kCameraSize = 1024;
constexpr int kMaxJoints = 17;
constexpr int kLandmarks = 33;

#pragma pack(push, 4)
struct JointRecord {          // 36 bytes
    float px, py, pz;
    float qw, qx, qy, qz;
    float confidence;
    uint8_t source;
    uint8_t valid;
    uint16_t reserved;
};

enum EngineState : uint32_t { Stopped = 0, Running = 1, Simulation = 2, Replay = 3, NoInput = 4 };
enum PoseFlags : uint32_t { FlagSimulated = 1, FlagHmdValid = 2, FlagCalibrated = 4, FlagCameraActive = 8, FlagOpenVr = 16 };

struct PoseBlock {
    uint32_t magic;            // 0
    uint32_t version;          // 4
    uint32_t seq;              // 8   seqlock
    uint32_t jointCount;       // 12
    uint64_t frameIndex;       // 16
    uint64_t timestampNs;      // 24
    uint32_t engineState;      // 32
    uint32_t pose;             // 36
    float poseConfidence;      // 40
    float engineHz;            // 44
    float estimateMs;          // 48
    float pipelineLatencyMs;   // 52  input sample -> publish
    uint32_t flags;            // 56
    uint32_t steamvrMask;      // 60  bit i = publish joint i as a SteamVR tracker
    uint64_t heartbeatNs;      // 64
    float oscPacketsPerSec;    // 72
    uint32_t lostJoints;       // 76
    uint32_t driverHeartbeat;  // 80  incremented by the SteamVR driver
    uint32_t driverTrackers;   // 84  trackers the driver has registered
    float rawFromStandingPos[3];   // 88  OpenVR standing universe -> raw driver space
    float rawFromStandingRot[4];   // 100 (w, x, y, z)
    uint32_t rawTransformValid;    // 116
    uint8_t reserved[8];           // 120..127
    JointRecord joints[kMaxJoints];  // 128 .. 740
};

struct Landmark { float x, y, z, visibility, presence; };   // 20 bytes

struct CameraBlock {
    uint32_t magic;            // 0
    uint32_t version;          // 4
    uint32_t seq;              // 8
    uint32_t landmarkCount;    // 12
    uint64_t frameIndex;       // 16
    uint64_t timestampNs;      // 24  QueryPerformanceCounter clock in ns (perf_counter_ns)
    float fps;                 // 32
    float inferenceMs;         // 36
    uint32_t personDetected;   // 40
    uint32_t cameraIndex;      // 44
    uint32_t width;            // 48
    uint32_t height;           // 52
    uint32_t status;           // 56  0 idle, 1 running, 2 error, 3 no camera
    uint32_t reserved0;        // 60
    Landmark landmarks[kLandmarks];   // 64 .. 724  MediaPipe world landmarks (meters)
};
#pragma pack(pop)

static_assert(sizeof(JointRecord) == 36);
static_assert(offsetof(PoseBlock, joints) == 128);
static_assert(sizeof(PoseBlock) <= kPoseSize);
static_assert(offsetof(CameraBlock, landmarks) == 64);
static_assert(sizeof(CameraBlock) <= kCameraSize);

inline uint32_t loadSeq(const volatile uint32_t* p) {
    return std::atomic_ref<uint32_t>(*const_cast<uint32_t*>(p)).load(std::memory_order_acquire);
}
inline void storeSeq(volatile uint32_t* p, uint32_t v) {
    std::atomic_ref<uint32_t>(*const_cast<uint32_t*>(p)).store(v, std::memory_order_release);
}

// Seqlock helpers for a single writer.
template <typename Block, typename Fn>
void writeLocked(Block* b, Fn&& fn) {
    uint32_t s = loadSeq(&b->seq);
    storeSeq(&b->seq, s + 1);
    std::atomic_thread_fence(std::memory_order_release);
    fn(*b);
    std::atomic_thread_fence(std::memory_order_release);
    storeSeq(&b->seq, s + 2);
}

// Copies a consistent snapshot; returns false if the writer kept it busy.
template <typename Block>
bool readLocked(const Block* b, Block& out, int retries = 8) {
    for (int i = 0; i < retries; ++i) {
        uint32_t s1 = loadSeq(&b->seq);
        if (s1 & 1) continue;
        std::atomic_thread_fence(std::memory_order_acquire);
        std::memcpy(&out, const_cast<const Block*>(b), sizeof(Block));
        std::atomic_thread_fence(std::memory_order_acquire);
        if (loadSeq(&b->seq) == s1) return true;
    }
    return false;
}

}  // namespace kf::shm
