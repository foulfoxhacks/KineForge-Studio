// SPDX-License-Identifier: Apache-2.0
#include "core/pipeline.hpp"

namespace kf {

void Pipeline::configure(const ProfileConfig& p) {
    profile_ = p;
    fusion_.configure(p.fusion);
    estimator_.configure(p.estimation, p.body, p.pose);
    estimator_.personalization().enabled = p.personalizationEnabled;
    estimator_.personalization().learning = p.personalizationLearning;
    camera_.configure(p.camera);
    network_.configure(p.network);
}

void Pipeline::reset() {
    estimator_.reset();
    fusion_.clear();
    frameIndex_ = 0;
}

int Pipeline::submitNetworkPacket(std::span<const uint8_t> data, uint64_t nowNs) {
    if (!profile_.network.enabled) return 0;
    return network_.decode(data, nowNs, [&](const Observation& o) { fusion_.submit(o); });
}

bool Pipeline::step(EstimatorInput& in, const shm::CameraBlock* cam) {
    camObs_ = 0;
    if (cam && in.head.valid) {
        Observation obs[16];
        camObs_ = camera_.convert(*cam, in.head.pose.position, in.nowNs, obs, 16);
        for (int i = 0; i < camObs_; ++i) fusion_.submit(obs[i]);
    }
    fusion_.fuse(in.nowNs, in.fused);
    bool ok = estimator_.update(in, frame_);
    frame_.frameIndex = ++frameIndex_;
    for (int j = 0; j < kJointCount; ++j)
        if (profile_.fusion.mode[j] == JointSourceMode::Disabled) frame_.joints[j].valid = false;
    return ok;
}

}  // namespace kf
