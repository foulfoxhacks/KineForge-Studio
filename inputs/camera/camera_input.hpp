// KineForge - converts MediaPipe Pose world landmarks (from KineForge.Vision via shared
// memory) into per-joint observations in the canonical VR frame.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <vector>

#include "calibration/calibration.hpp"
#include "engine/synchronization/shared_layout.hpp"
#include "sensor-fusion/fusion.hpp"

namespace kf {

struct CameraInputConfig {
    bool enabled = false;
    float minVisibility = 0.55f;
    float maxAgeSeconds = 0.20f;   // drop frames older than this (camera stalls never block)
    Quat alignment;                // camera frame -> VR frame rotation
    float scale = 1.0f;
    bool aligned = false;
    bool useHips = true, useKnees = true, useFeet = true, useElbows = false, useChest = true;
};

class CameraInput {
public:
    void configure(const CameraInputConfig& c) { cfg_ = c; }
    const CameraInputConfig& config() const { return cfg_; }

    // MediaPipe world landmark -> camera frame (x image-right, y up, z toward camera).
    static Vec3 toCameraFrame(const shm::Landmark& l) { return {l.x, -l.y, -l.z}; }

    // Produce observations anchored at the HMD (MediaPipe world coordinates are hip-centred,
    // so absolute placement comes from aligning the eyes landmark with the HMD).
    int convert(const shm::CameraBlock& cam, const Vec3& hmdPos, uint64_t nowNs, Observation* out, int maxOut) const;

    // Simple alignment: user faces the camera; aligns camera forward with HMD heading.
    void alignFacing(float hmdYaw);
    // Precise alignment: collect (camera, VR) point pairs relative to the head, then solve
    // rotation + scale with Horn's method.
    void addAlignmentSample(const shm::CameraBlock& cam, const Vec3& hmd, const Vec3& leftHand, const Vec3& rightHand);
    CalibrationResult solveAlignment();
    size_t alignmentSamples() const { return src_.size(); }

private:
    CameraInputConfig cfg_;
    std::vector<Vec3> src_, dst_;
};

}  // namespace kf
