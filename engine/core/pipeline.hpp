// KineForge - tracking pipeline: device observations -> fusion -> estimation -> frame.
// Platform-neutral; the engine host owns all I/O (OpenVR, sockets, shared memory).
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include "core/config.hpp"
#include "inputs/camera/camera_input.hpp"
#include "inputs/network/network_input.hpp"

namespace kf {

class Pipeline {
public:
    void configure(const ProfileConfig& p);
    const ProfileConfig& profile() const { return profile_; }
    ProfileConfig& mutableProfile() { return profile_; }

    void submit(const Observation& o) { fusion_.submit(o); }
    // Decodes a network (OSC) packet into observations.
    int submitNetworkPacket(std::span<const uint8_t> data, uint64_t nowNs);

    // Runs one tracking step. `in` carries head and hands; fused joints are filled here.
    // `cam` may be null. Returns false when no valid output could be produced.
    bool step(EstimatorInput& in, const shm::CameraBlock* cam);

    const SkeletonFrame& frame() const { return frame_; }
    const Estimator& estimator() const { return estimator_; }
    Estimator& estimator() { return estimator_; }
    SensorFusion& fusion() { return fusion_; }
    CameraInput& camera() { return camera_; }
    const SensorFusion& fusion() const { return fusion_; }
    const NetworkInputDecoder& network() const { return network_; }
    int cameraObservationsLastStep() const { return camObs_; }
    void reset();

private:
    ProfileConfig profile_;
    SensorFusion fusion_;
    Estimator estimator_;
    CameraInput camera_;
    NetworkInputDecoder network_;
    SkeletonFrame frame_;
    uint64_t frameIndex_ = 0;
    int camObs_ = 0;
};

}  // namespace kf
