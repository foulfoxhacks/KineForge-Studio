// SPDX-License-Identifier: Apache-2.0
#include "inputs/camera/camera_input.hpp"

#include <cstdio>

namespace kf {

namespace {
enum : int { kLEye = 2, kREye = 5, kLShoulder = 11, kRShoulder = 12, kLElbow = 13, kRElbow = 14,
             kLWrist = 15, kRWrist = 16, kLHip = 23, kRHip = 24, kLKnee = 25, kRKnee = 26,
             kLAnkle = 27, kRAnkle = 28, kLFoot = 31, kRFoot = 32 };
float vis(const shm::Landmark& l) { return std::min(l.visibility, l.presence > 0 ? l.presence : 1.0f); }
}  // namespace

int CameraInput::convert(const shm::CameraBlock& cam, const Vec3& hmdPos, uint64_t nowNs, Observation* out, int maxOut) const {
    if (!cfg_.enabled || !cfg_.aligned || cam.magic != shm::kCameraMagic || !cam.personDetected) return 0;
    if (cam.landmarkCount < shm::kLandmarks) return 0;
    double age = nowNs > cam.timestampNs ? (nowNs - cam.timestampNs) * 1e-9 : 0;
    if (age > cfg_.maxAgeSeconds) return 0;

    const auto* L = cam.landmarks;
    if (vis(L[kLEye]) < 0.3f || vis(L[kREye]) < 0.3f) return 0;
    Vec3 anchor = (toCameraFrame(L[kLEye]) + toCameraFrame(L[kREye])) * 0.5f;
    auto toVr = [&](const Vec3& c) { return hmdPos + rotate(cfg_.alignment, (c - anchor) * cfg_.scale); };
    float ageFactor = 1.0f - float(age / cfg_.maxAgeSeconds) * 0.5f;

    int n = 0;
    auto emit = [&](Joint j, Vec3 camPos, float conf) {
        if (n >= maxOut || conf < cfg_.minVisibility) return;
        Observation o;
        o.joint = j; o.position = toVr(camPos); o.hasPosition = true; o.hasRotation = false;
        o.confidence = conf * ageFactor; o.source = TrackingSource::Camera;
        o.timestampNs = cam.timestampNs; o.deviceId = 0xCA000000u | cam.cameraIndex;
        out[n++] = o;
    };
    auto P = [&](int i) { return toCameraFrame(L[i]); };
    if (cfg_.useHips) emit(Joint::Hips, (P(kLHip) + P(kRHip)) * 0.5f, std::min(vis(L[kLHip]), vis(L[kRHip])));
    if (cfg_.useChest) {
        Vec3 sh = (P(kLShoulder) + P(kRShoulder)) * 0.5f, hp = (P(kLHip) + P(kRHip)) * 0.5f;
        emit(Joint::Chest, lerp(sh, hp, 0.3f), std::min({vis(L[kLShoulder]), vis(L[kRShoulder]), vis(L[kLHip]), vis(L[kRHip])}) * 0.9f);
    }
    if (cfg_.useKnees) { emit(Joint::LeftKnee, P(kLKnee), vis(L[kLKnee])); emit(Joint::RightKnee, P(kRKnee), vis(L[kRKnee])); }
    if (cfg_.useFeet) {
        emit(Joint::LeftAnkle, P(kLAnkle), vis(L[kLAnkle])); emit(Joint::RightAnkle, P(kRAnkle), vis(L[kRAnkle]));
        emit(Joint::LeftFoot, P(kLFoot), vis(L[kLFoot])); emit(Joint::RightFoot, P(kRFoot), vis(L[kRFoot]));
    }
    if (cfg_.useElbows) { emit(Joint::LeftElbow, P(kLElbow), vis(L[kLElbow])); emit(Joint::RightElbow, P(kRElbow), vis(L[kRElbow])); }
    return n;
}

void CameraInput::alignFacing(float hmdYaw) {
    cfg_.alignment = yawRotation(hmdYaw + kPi);
    cfg_.aligned = true;
}

void CameraInput::addAlignmentSample(const shm::CameraBlock& cam, const Vec3& hmd, const Vec3& lh, const Vec3& rh) {
    if (!cam.personDetected || src_.size() > 600) return;
    const auto* L = cam.landmarks;
    if (vis(L[kLWrist]) < 0.7f || vis(L[kRWrist]) < 0.7f) return;
    Vec3 anchor = (toCameraFrame(L[kLEye]) + toCameraFrame(L[kREye])) * 0.5f;
    src_.push_back({0, 0, 0}); dst_.push_back({0, 0, 0});
    src_.push_back(toCameraFrame(L[kLWrist]) - anchor); dst_.push_back(lh - hmd);
    src_.push_back(toCameraFrame(L[kRWrist]) - anchor); dst_.push_back(rh - hmd);
}

CalibrationResult CameraInput::solveAlignment() {
    if (src_.size() < 60) return {false, "Need more samples: move both controllers around in view of the camera."};
    RigidAlignment a = alignPointSets(src_, dst_, true);
    src_.clear(); dst_.clear();
    if (!a.ok) return {false, "Alignment failed (degenerate samples)."};
    if (a.rmsError > 0.12f) {
        char b[120]; std::snprintf(b, sizeof b, "Alignment error too high (%.0f cm). Try better lighting / full body in view.", a.rmsError * 100);
        return {false, b};
    }
    cfg_.alignment = a.rotation;
    cfg_.scale = std::clamp(a.scale, 0.7f, 1.4f);
    cfg_.aligned = true;
    char b[120]; std::snprintf(b, sizeof b, "Camera aligned: RMS error %.1f cm, scale %.2f.", a.rmsError * 100, cfg_.scale);
    return {true, b};
}

}  // namespace kf
