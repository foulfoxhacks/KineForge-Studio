// KineForge - SteamVR driver (driver_kineforge.dll).
// Reads the engine's pose shared memory and exposes selected joints as virtual generic
// trackers ("KF-<Joint>"). It never publishes simulated data: the engine clears
// steamvrMask unless it is tracking live, and stale data (engine stopped/crashed) is reported
// as an invalid pose within 250 ms.
// SPDX-License-Identifier: Apache-2.0
#include <windows.h>

#include <openvr_driver.h>

#include <array>
#include <cstdio>
#include <cstring>
#include <memory>
#include <string>

#include "engine/synchronization/shared_layout.hpp"
#include "mathematics/math.hpp"

#if defined(_WIN32)
#define HMD_DLL_EXPORT extern "C" __declspec(dllexport)
#else
#define HMD_DLL_EXPORT extern "C" __attribute__((visibility("default")))
#endif

using namespace vr;

namespace {

constexpr const char* kJointNames[kf::shm::kMaxJoints] = {
    "Head", "Neck", "UpperChest", "Chest", "Hips", "LeftShoulder", "LeftElbow", "LeftHand",
    "RightShoulder", "RightElbow", "RightHand", "LeftKnee", "LeftAnkle", "LeftFoot",
    "RightKnee", "RightAnkle", "RightFoot"};

uint64_t qpcNs() {
    static LARGE_INTEGER f = [] { LARGE_INTEGER x; QueryPerformanceFrequency(&x); return x; }();
    LARGE_INTEGER c;
    QueryPerformanceCounter(&c);
    return uint64_t(c.QuadPart / f.QuadPart) * 1'000'000'000ull + uint64_t((c.QuadPart % f.QuadPart) * 1'000'000'000ull / f.QuadPart);
}

void log(const char* fmt, ...) {
    char buf[512];
    va_list ap;
    va_start(ap, fmt);
    std::vsnprintf(buf, sizeof buf, fmt, ap);
    va_end(ap);
    if (VRDriverLog()) VRDriverLog()->Log(buf);
}

DriverPose_t invalidPose() {
    DriverPose_t p{};
    p.qWorldFromDriverRotation.w = 1;
    p.qDriverFromHeadRotation.w = 1;
    p.qRotation.w = 1;
    p.poseIsValid = false;
    p.result = TrackingResult_Running_OutOfRange;
    p.deviceIsConnected = true;
    return p;
}

class VirtualTracker : public ITrackedDeviceServerDriver {
public:
    explicit VirtualTracker(int joint) : joint_(joint), serial_(std::string("KF-") + kJointNames[joint]) {}
    const std::string& serial() const { return serial_; }
    int joint() const { return joint_; }
    uint32_t id() const { return id_; }

    EVRInitError Activate(uint32_t id) override {
        id_ = id;
        PropertyContainerHandle_t c = VRProperties()->TrackedDeviceToPropertyContainer(id);
        VRProperties()->SetStringProperty(c, Prop_ModelNumber_String, "KineForge Virtual Tracker");
        VRProperties()->SetStringProperty(c, Prop_ManufacturerName_String, "KineForge");
        VRProperties()->SetStringProperty(c, Prop_TrackingSystemName_String, "kineforge");
        VRProperties()->SetStringProperty(c, Prop_SerialNumber_String, serial_.c_str());
        VRProperties()->SetStringProperty(c, Prop_RenderModelName_String, "{htc}vr_tracker_vive_1_0");
        VRProperties()->SetStringProperty(c, Prop_ControllerType_String, "kineforge_tracker");
        VRProperties()->SetStringProperty(c, Prop_InputProfilePath_String, "{kineforge}/input/kineforge_tracker_profile.json");
        VRProperties()->SetInt32Property(c, Prop_ControllerRoleHint_Int32, TrackedControllerRole_OptOut);
        VRProperties()->SetBoolProperty(c, Prop_DeviceProvidesBatteryStatus_Bool, false);
        VRProperties()->SetBoolProperty(c, Prop_NeverTracked_Bool, false);
        log("[KineForge] Activated %s as device %u", serial_.c_str(), id);
        return VRInitError_None;
    }
    void Deactivate() override { id_ = k_unTrackedDeviceIndexInvalid; }
    void EnterStandby() override {}
    void* GetComponent(const char*) override { return nullptr; }
    void DebugRequest(const char*, char* resp, uint32_t size) override { if (size) resp[0] = 0; }
    DriverPose_t GetPose() override { return pose_; }

    void update(const DriverPose_t& p) {
        pose_ = p;
        if (id_ != k_unTrackedDeviceIndexInvalid) VRServerDriverHost()->TrackedDevicePoseUpdated(id_, pose_, sizeof(DriverPose_t));
    }

private:
    int joint_;
    std::string serial_;
    uint32_t id_ = k_unTrackedDeviceIndexInvalid;
    DriverPose_t pose_ = invalidPose();
};

class Provider : public IServerTrackedDeviceProvider {
public:
    EVRInitError Init(IVRDriverContext* ctx) override {
        VR_INIT_SERVER_DRIVER_CONTEXT(ctx);
        log("[KineForge] KineForge driver loaded (IPC v%u)", kf::shm::kVersion);
        openMapping();
        return VRInitError_None;
    }
    void Cleanup() override {
        if (view_) UnmapViewOfFile(view_);
        if (map_) CloseHandle(map_);
        view_ = nullptr; map_ = nullptr;
        VR_CLEANUP_SERVER_DRIVER_CONTEXT();
    }
    const char* const* GetInterfaceVersions() override { return k_InterfaceVersions; }
    bool ShouldBlockStandbyMode() override { return false; }
    void EnterStandby() override {}
    void LeaveStandby() override {}

    void RunFrame() override {
        uint64_t now = qpcNs();
        if (!view_) {
            if (now > nextOpenNs_) { openMapping(); nextOpenNs_ = now + 1'000'000'000ull; }
            markAllInvalid();
            return;
        }
        kf::shm::PoseBlock b;
        if (!kf::shm::readLocked(view_, b) || b.magic != kf::shm::kPoseMagic || b.version != kf::shm::kVersion) {
            markAllInvalid();
            return;
        }
        std::atomic_ref<uint32_t>(view_->driverHeartbeat).fetch_add(1, std::memory_order_relaxed);
        uint64_t hb = std::atomic_ref<uint64_t>(view_->heartbeatNs).load(std::memory_order_acquire);
        bool engineAlive = hb && now > hb ? (now - hb) < 250'000'000ull : hb != 0;
        bool frameFresh = b.timestampNs && now > b.timestampNs && (now - b.timestampNs) < 250'000'000ull;
        bool live = engineAlive && frameFresh && b.engineState == kf::shm::Running && b.rawTransformValid;

        kf::Transform rawFromStanding{{b.rawFromStandingPos[0], b.rawFromStandingPos[1], b.rawFromStandingPos[2]},
                                       {b.rawFromStandingRot[0], b.rawFromStandingRot[1], b.rawFromStandingRot[2], b.rawFromStandingRot[3]}};
        uint32_t registered = 0;
        for (int j = 0; j < kf::shm::kMaxJoints; ++j) {
            bool wanted = (b.steamvrMask >> j) & 1u;
            if (wanted && !trackers_[j]) {
                // Devices cannot be removed from SteamVR at runtime: add once, then report
                // disconnected/invalid when no longer wanted.
                trackers_[j] = std::make_unique<VirtualTracker>(j);
                if (!VRServerDriverHost()->TrackedDeviceAdded(trackers_[j]->serial().c_str(), TrackedDeviceClass_GenericTracker, trackers_[j].get()))
                    log("[KineForge] TrackedDeviceAdded failed for %s", trackers_[j]->serial().c_str());
            }
            if (!trackers_[j]) continue;
            ++registered;
            const auto& r = b.joints[j];
            DriverPose_t p = invalidPose();
            if (wanted && live && r.valid) {
                kf::Transform standing{{r.px, r.py, r.pz}, kf::normalize(kf::Quat{r.qw, r.qx, r.qy, r.qz})};
                kf::Transform raw = rawFromStanding * standing;   // driver poses live in raw space
                p.vecPosition[0] = raw.position.x; p.vecPosition[1] = raw.position.y; p.vecPosition[2] = raw.position.z;
                p.qRotation.w = raw.rotation.w; p.qRotation.x = raw.rotation.x; p.qRotation.y = raw.rotation.y; p.qRotation.z = raw.rotation.z;
                p.poseIsValid = true;
                p.result = TrackingResult_Running_OK;
                p.poseTimeOffset = -double(now - b.timestampNs) / 1e9;
            }
            p.deviceIsConnected = wanted;
            trackers_[j]->update(p);
        }
        view_->driverTrackers = registered;
    }

private:
    void openMapping() {
        map_ = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, kf::shm::kPoseName);
        if (!map_) return;
        view_ = static_cast<kf::shm::PoseBlock*>(MapViewOfFile(map_, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, kf::shm::kPoseSize));
        if (!view_) { CloseHandle(map_); map_ = nullptr; return; }
        log("[KineForge] Connected to engine shared memory");
    }
    void markAllInvalid() {
        for (auto& t : trackers_) if (t) t->update(invalidPose());
    }
    HANDLE map_ = nullptr;
    kf::shm::PoseBlock* view_ = nullptr;
    uint64_t nextOpenNs_ = 0;
    std::array<std::unique_ptr<VirtualTracker>, kf::shm::kMaxJoints> trackers_;
};

Provider g_provider;

}  // namespace

HMD_DLL_EXPORT void* HmdDriverFactory(const char* iface, int* rc) {
    if (std::strcmp(iface, IServerTrackedDeviceProvider_Version) == 0) return &g_provider;
    if (rc) *rc = VRInitError_Init_InterfaceNotFound;
    return nullptr;
}
