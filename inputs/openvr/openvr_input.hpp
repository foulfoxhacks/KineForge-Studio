// KineForge - OpenVR (SteamVR) device input: HMD, controllers and physical trackers.
// Runs as a *background* application: it never launches SteamVR, it attaches when SteamVR is
// already running and detaches cleanly when SteamVR quits.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <map>
#include <string>
#include <vector>

#include "core/config.hpp"
#include "estimation/estimator.hpp"

namespace kf {

struct OpenVrDeviceInfo {
    uint32_t index = 0;
    std::string serial, model, deviceClass, role, trackerRole;
    bool connected = false, poseValid = false, isOwnVirtual = false;
    std::string assignedJoint;
    float battery = -1;
    Vec3 position;
    uint64_t lastUpdateNs = 0;
};

class OpenVrInput {
public:
    ~OpenVrInput();
    // Attempts to attach (rate-limited internally). Returns true when connected.
    bool tryConnect(uint64_t nowNs);
    bool connected() const { return connected_; }
    bool runtimeInstalled() const { return runtimeInstalled_; }
    bool hmdPresent() const { return hmdPresent_; }
    const std::string& lastError() const { return lastError_; }

    // Polls poses. Fills head/hands; physical trackers become Observations via `submit`.
    template <typename Submit>
    void poll(uint64_t nowNs, const ProfileConfig& prof, EstimatorInput& in, Submit&& submit);

    const std::vector<OpenVrDeviceInfo>& devices() const { return devices_; }
    // Standing-universe -> raw driver space (for the SteamVR driver output).
    bool rawFromStanding(Transform& out) const;
    // Latest raw tracker poses by serial (for tracker-offset calibration).
    bool trackerPose(const std::string& serial, Transform& out) const;
    void shutdown();

private:
    void refreshDevice(uint32_t i, uint64_t nowNs);
    void handleEvents();
    std::vector<Observation> pollTrackers(uint64_t nowNs, const ProfileConfig& prof);
    void pollInternal(uint64_t nowNs, EstimatorInput& in);
    bool connected_ = false, runtimeInstalled_ = false, hmdPresent_ = false;
    uint64_t nextAttemptNs_ = 0;
    std::string lastError_;
    std::vector<OpenVrDeviceInfo> devices_;
    std::map<std::string, Transform> trackerPoses_;
};

template <typename Submit>
void OpenVrInput::poll(uint64_t nowNs, const ProfileConfig& prof, EstimatorInput& in, Submit&& submit) {
    if (!connected_) return;
    pollInternal(nowNs, in);
    if (!connected_ || !prof.openvrUseTrackers) return;
    for (const Observation& o : pollTrackers(nowNs, prof)) submit(o);
}

}  // namespace kf
