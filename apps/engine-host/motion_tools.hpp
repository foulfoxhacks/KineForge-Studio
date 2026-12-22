// KineForge Motion Studio - offline processing of recordings (no devices, no real-time loop).
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <functional>
#include <string>

#include "core/config.hpp"
#include "diagnostics/replay.hpp"

namespace kf::motion {

// Sidecar next to a recording: "<file>.json". Holds the profile used, so that a replay is
// reproduced with the same settings, plus markers. Recordings without one (made before
// KineForge) use the active profile.
std::string sidecarPath(const std::string& recording);
nlohmann::json loadSidecar(const std::string& recording);   // {} when absent or invalid
bool saveSidecar(const std::string& recording, const nlohmann::json& j);
// Settings to replay `recording` with.
ProfileConfig profileFor(const nlohmann::json& sidecar, const ProfileConfig& fallback);
void configure(Estimator& e, const ProfileConfig& p, const nlohmann::json& sidecar);

using FrameFn = std::function<void(const EstimatorInput&, const SkeletonFrame&, const Estimator&, bool ok)>;
// Runs every frame through a fresh estimator. False if the file cannot be opened.
bool process(const std::string& recording, const ProfileConfig& fallback, const FrameFn& fn);

nlohmann::json analyze(const std::string& recording, const ProfileConfig& fallback);
nlohmann::json exportMotion(const std::string& recording, const std::string& format, const std::string& out, const ProfileConfig& fallback);

}  // namespace kf::motion
