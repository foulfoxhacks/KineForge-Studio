// KineForge Engine - optional, local personalization (off by default; docs/personalization.md).
// While a physical tracker measures the hips or chest, the average difference between the
// measurement and the kinematic estimate is learned per pose. The estimate is then corrected by
// it when no tracker is present. The model is a few numbers in one JSON file on this computer.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <array>
#include <string>
#include <type_traits>

#include <nlohmann/json.hpp>

#include "skeleton/skeleton.hpp"

namespace kf {

class Personalization {
public:
    static constexpr int kVersion = 1;
    static constexpr int kPoses = 16;
    static constexpr uint32_t kMinSamples = 450;   // 5 s at 90 Hz before anything is applied
    static constexpr float kMaxOffset = 0.10f;     // m

    bool enabled = false;    // apply what was learned
    bool learning = false;   // keep learning while trackers are present

    void reset() { entries_ = {}; shown_ = {}; }
    // `residual` = measured - estimated, in the body heading frame.
    void learn(BodyPose pose, int part, const Vec3& residual);
    // Correction to add to the estimate (heading frame); fades when the pose changes.
    Vec3 correction(BodyPose pose, int part, float dt);
    uint32_t samples() const;

    nlohmann::json toJson() const;
    // Returns false (and leaves the model empty) for foreign or invalid documents.
    bool fromJson(const nlohmann::json& j);

private:
    struct Entry { Vec3 offset; uint32_t samples = 0; };
    static_assert(std::is_trivially_copyable_v<Entry>);
    std::array<std::array<Entry, 2>, kPoses> entries_{};   // [pose][0 = hips, 1 = chest]
    std::array<Vec3, 2> shown_{};
};

}  // namespace kf
