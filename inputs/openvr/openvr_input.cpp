// SPDX-License-Identifier: Apache-2.0
#include "inputs/openvr/openvr_input.hpp"

#include <openvr.h>

namespace kf {

namespace {
Transform fromMatrix(const vr::HmdMatrix34_t& m) {
    // OpenVR tracking space is right-handed, Y-up, -Z forward, meters: identical to canonical.
    float m00 = m.m[0][0], m01 = m.m[0][1], m02 = m.m[0][2];
    float m10 = m.m[1][0], m11 = m.m[1][1], m12 = m.m[1][2];
    float m20 = m.m[2][0], m21 = m.m[2][1], m22 = m.m[2][2];
    Quat q;
    float tr = m00 + m11 + m22;
    if (tr > 0) {
        float s = std::sqrt(tr + 1.0f) * 2;
        q = {0.25f * s, (m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s};
    } else if (m00 > m11 && m00 > m22) {
        float s = std::sqrt(1 + m00 - m11 - m22) * 2;
        q = {(m21 - m12) / s, 0.25f * s, (m01 + m10) / s, (m02 + m20) / s};
    } else if (m11 > m22) {
        float s = std::sqrt(1 + m11 - m00 - m22) * 2;
        q = {(m02 - m20) / s, (m01 + m10) / s, 0.25f * s, (m12 + m21) / s};
    } else {
        float s = std::sqrt(1 + m22 - m00 - m11) * 2;
        q = {(m10 - m01) / s, (m02 + m20) / s, (m12 + m21) / s, 0.25f * s};
    }
    return {{m.m[0][3], m.m[1][3], m.m[2][3]}, normalize(q)};
}

std::string stringProp(uint32_t i, vr::ETrackedDeviceProperty p) {
    char buf[256] = {};
    vr::ETrackedPropertyError err;
    vr::VRSystem()->GetStringTrackedDeviceProperty(i, p, buf, sizeof buf, &err);
    return err == vr::TrackedProp_Success ? std::string(buf) : std::string();
}

const char* className(vr::ETrackedDeviceClass c) {
    switch (c) {
        case vr::TrackedDeviceClass_HMD: return "HMD";
        case vr::TrackedDeviceClass_Controller: return "Controller";
        case vr::TrackedDeviceClass_GenericTracker: return "Tracker";
        case vr::TrackedDeviceClass_TrackingReference: return "Base station";
        default: return "Other";
    }
}

// SteamVR "Manage Trackers" roles -> KineForge joints.
const char* jointForTrackerRole(const std::string& role) {
    static const std::pair<const char*, const char*> map[] = {
        {"TrackerRole_Waist", "Hips"}, {"TrackerRole_Chest", "Chest"},
        {"TrackerRole_LeftFoot", "LeftAnkle"}, {"TrackerRole_RightFoot", "RightAnkle"},
        {"TrackerRole_LeftKnee", "LeftKnee"}, {"TrackerRole_RightKnee", "RightKnee"},
        {"TrackerRole_LeftElbow", "LeftElbow"}, {"TrackerRole_RightElbow", "RightElbow"},
        {"TrackerRole_LeftShoulder", "LeftShoulder"}, {"TrackerRole_RightShoulder", "RightShoulder"}};
    for (auto& [r, j] : map) if (role == r) return j;
    return nullptr;
}
}  // namespace

OpenVrInput::~OpenVrInput() { shutdown(); }

void OpenVrInput::shutdown() {
    if (connected_) {
        vr::VR_Shutdown();
        connected_ = false;
    }
}

bool OpenVrInput::tryConnect(uint64_t nowNs) {
    if (connected_) return true;
    if (nowNs < nextAttemptNs_) return false;
    nextAttemptNs_ = nowNs + 3'000'000'000ull;   // retry every 3 s
    runtimeInstalled_ = vr::VR_IsRuntimeInstalled();
    if (!runtimeInstalled_) { lastError_ = "SteamVR runtime not installed"; return false; }
    vr::EVRInitError err = vr::VRInitError_None;
    vr::VR_Init(&err, vr::VRApplication_Background);
    if (err != vr::VRInitError_None) {
        lastError_ = err == vr::VRInitError_Init_NoServerForBackgroundApp ? "SteamVR is not running"
                                                                          : vr::VR_GetVRInitErrorAsEnglishDescription(err);
        return false;
    }
    connected_ = true;
    lastError_.clear();
    hmdPresent_ = vr::VRSystem()->IsTrackedDeviceConnected(vr::k_unTrackedDeviceIndex_Hmd);
    devices_.clear();
    for (uint32_t i = 0; i < vr::k_unMaxTrackedDeviceCount; ++i)
        if (vr::VRSystem()->GetTrackedDeviceClass(i) != vr::TrackedDeviceClass_Invalid) refreshDevice(i, nowNs);
    return true;
}

void OpenVrInput::refreshDevice(uint32_t i, uint64_t nowNs) {
    auto cls = vr::VRSystem()->GetTrackedDeviceClass(i);
    OpenVrDeviceInfo* d = nullptr;
    for (auto& x : devices_) if (x.index == i) d = &x;
    if (cls == vr::TrackedDeviceClass_Invalid) {
        if (d) d->connected = false;
        return;
    }
    if (!d) { devices_.push_back({}); d = &devices_.back(); d->index = i; }
    d->serial = stringProp(i, vr::Prop_SerialNumber_String);
    d->model = stringProp(i, vr::Prop_ModelNumber_String);
    d->deviceClass = className(cls);
    d->isOwnVirtual = d->serial.rfind("KF-", 0) == 0;   // never read back our own virtual trackers
    d->connected = vr::VRSystem()->IsTrackedDeviceConnected(i);
    auto role = vr::VRSystem()->GetControllerRoleForTrackedDeviceIndex(i);
    d->role = role == vr::TrackedControllerRole_LeftHand ? "Left hand" : role == vr::TrackedControllerRole_RightHand ? "Right hand" : "";
    if (cls == vr::TrackedDeviceClass_GenericTracker) {
        // Role from SteamVR's tracker bindings: section "trackers", key "/devices/<driver>/<serial>".
        std::string driver = stringProp(i, vr::Prop_TrackingSystemName_String);
        char buf[128] = {};
        vr::EVRSettingsError se;
        std::string key = "/devices/" + driver + "/" + d->serial;
        vr::VRSettings()->GetString("trackers", key.c_str(), buf, sizeof buf, &se);
        d->trackerRole = se == vr::VRSettingsError_None ? buf : "";
    }
    vr::ETrackedPropertyError pe;
    float bat = vr::VRSystem()->GetFloatTrackedDeviceProperty(i, vr::Prop_DeviceBatteryPercentage_Float, &pe);
    d->battery = pe == vr::TrackedProp_Success ? bat : -1;
    d->lastUpdateNs = nowNs;
}

void OpenVrInput::handleEvents() {
    vr::VREvent_t ev;
    while (connected_ && vr::VRSystem()->PollNextEvent(&ev, sizeof ev)) {
        switch (ev.eventType) {
            case vr::VREvent_Quit:
            case vr::VREvent_DriverRequestedQuit:
                vr::VRSystem()->AcknowledgeQuit_Exiting();
                shutdown();
                lastError_ = "SteamVR quit";
                return;
            case vr::VREvent_TrackedDeviceActivated:
            case vr::VREvent_TrackedDeviceDeactivated:
            case vr::VREvent_TrackedDeviceRoleChanged:
            case vr::VREvent_TrackedDeviceUpdated:
                refreshDevice(ev.trackedDeviceIndex, 0);
                break;
            default: break;
        }
    }
}

void OpenVrInput::pollInternal(uint64_t nowNs, EstimatorInput& in) {
    handleEvents();
    if (!connected_) return;
    vr::TrackedDevicePose_t poses[vr::k_unMaxTrackedDeviceCount];
    vr::VRSystem()->GetDeviceToAbsoluteTrackingPose(vr::TrackingUniverseStanding, 0.0f, poses, vr::k_unMaxTrackedDeviceCount);
    hmdPresent_ = poses[0].bDeviceIsConnected;
    auto toDevice = [&](uint32_t i, TrackingSource src) {
        DevicePose d;
        if (i >= vr::k_unMaxTrackedDeviceCount) return d;
        const auto& p = poses[i];
        d.valid = p.bPoseIsValid && p.bDeviceIsConnected;
        if (!d.valid) return d;
        d.pose = fromMatrix(p.mDeviceToAbsoluteTracking);
        d.source = src;
        d.confidence = p.eTrackingResult == vr::TrackingResult_Running_OK ? 1.0f : 0.4f;
        d.timestampNs = nowNs;
        return d;
    };
    in.head = toDevice(vr::k_unTrackedDeviceIndex_Hmd, TrackingSource::Hmd);
    in.leftHand = toDevice(vr::VRSystem()->GetTrackedDeviceIndexForControllerRole(vr::TrackedControllerRole_LeftHand), TrackingSource::Controller);
    in.rightHand = toDevice(vr::VRSystem()->GetTrackedDeviceIndexForControllerRole(vr::TrackedControllerRole_RightHand), TrackingSource::Controller);
    for (auto& d : devices_) {
        if (d.index >= vr::k_unMaxTrackedDeviceCount) continue;
        const auto& p = poses[d.index];
        d.connected = p.bDeviceIsConnected;
        d.poseValid = p.bPoseIsValid;
        if (p.bPoseIsValid) { d.position = fromMatrix(p.mDeviceToAbsoluteTracking).position; d.lastUpdateNs = nowNs; }
        if (d.deviceClass == "Tracker" && !d.isOwnVirtual && p.bPoseIsValid)
            trackerPoses_[d.serial] = fromMatrix(p.mDeviceToAbsoluteTracking);
    }
}

std::vector<Observation> OpenVrInput::pollTrackers(uint64_t nowNs, const ProfileConfig& prof) {
    std::vector<Observation> out;
    out.reserve(8);
    vr::TrackedDevicePose_t poses[vr::k_unMaxTrackedDeviceCount];
    vr::VRSystem()->GetDeviceToAbsoluteTrackingPose(vr::TrackingUniverseStanding, 0.0f, poses, vr::k_unMaxTrackedDeviceCount);
    for (auto& d : devices_) {
        if (d.deviceClass != "Tracker" || d.isOwnVirtual) continue;
        std::string jointName;
        if (auto it = prof.trackerAssignments.find(d.serial); it != prof.trackerAssignments.end()) jointName = it->second;
        else if (const char* j = jointForTrackerRole(d.trackerRole)) jointName = j;
        d.assignedJoint = jointName;
        Joint joint = Joint::Hips;
        if (jointName.empty() || !jointFromName(jointName, joint)) continue;
        const auto& p = poses[d.index];
        if (!p.bPoseIsValid || !p.bDeviceIsConnected) continue;
        Transform t = fromMatrix(p.mDeviceToAbsoluteTracking);
        if (auto off = prof.trackerOffsets.find(d.serial); off != prof.trackerOffsets.end()) t = t * off->second;
        Observation o;
        o.joint = joint; o.position = t.position; o.rotation = t.rotation;
        o.confidence = p.eTrackingResult == vr::TrackingResult_Running_OK ? 0.95f : 0.4f;
        o.source = TrackingSource::PhysicalTracker; o.timestampNs = nowNs; o.deviceId = d.index;
        out.push_back(o);
    }
    return out;
}

bool OpenVrInput::rawFromStanding(Transform& out) const {
    if (!connected_) return false;
    // standingFromRaw = GetRawZeroPoseToStandingAbsoluteTrackingPose(); we need its inverse.
    Transform standingFromRaw = fromMatrix(vr::VRSystem()->GetRawZeroPoseToStandingAbsoluteTrackingPose());
    out = standingFromRaw.inverse();
    return true;
}

bool OpenVrInput::trackerPose(const std::string& serial, Transform& out) const {
    auto it = trackerPoses_.find(serial);
    if (it == trackerPoses_.end()) return false;
    out = it->second;
    return true;
}

}  // namespace kf
