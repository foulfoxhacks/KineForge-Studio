// SPDX-License-Identifier: Apache-2.0
#include "personalization/personalization.hpp"

namespace kf {

namespace { constexpr const char* kParts[2] = {"Hips", "Chest"}; }

void Personalization::learn(BodyPose pose, int part, const Vec3& r) {
    if (!learning || int(pose) >= kPoses || !isFinite(r) || length(r) > 0.30f) return;   // far off = not a proportions error
    Entry& e = entries_[int(pose)][part];
    e.samples = std::min<uint32_t>(e.samples + 1, 1'000'000);
    e.offset = lerp(e.offset, r, 1.0f / float(std::min<uint32_t>(e.samples, 5400)));     // mean, then ~1 min memory
}

Vec3 Personalization::correction(BodyPose pose, int part, float dt) {
    Vec3 target;
    if (enabled && int(pose) < kPoses) {
        const Entry& e = entries_[int(pose)][part];
        if (e.samples >= kMinSamples) {
            const float l = length(e.offset);
            target = l > kMaxOffset ? e.offset * (kMaxOffset / l) : e.offset;
        }
    }
    shown_[part] = lerp(shown_[part], target, clamp01(dt * 3));
    return shown_[part];
}

uint32_t Personalization::samples() const {
    uint32_t n = 0;
    for (const auto& p : entries_) for (const auto& e : p) n += e.samples;
    return n;
}

nlohmann::json Personalization::toJson() const {
    nlohmann::json poses = nlohmann::json::object();
    for (int p = 0; p < kPoses; ++p)
        for (int k = 0; k < 2; ++k)
            if (const Entry& e = entries_[p][k]; e.samples)
                poses[std::string(poseName(BodyPose(p)))][kParts[k]] = {{"offset", {e.offset.x, e.offset.y, e.offset.z}}, {"samples", e.samples}};
    return {{"format", "kineforge-personalization"}, {"version", kVersion}, {"poses", poses}};
}

bool Personalization::fromJson(const nlohmann::json& j) {
    reset();
    try {
        if (j.value("format", "") != "kineforge-personalization" || j.value("version", 0) != kVersion) return false;
        for (int p = 0; p < kPoses; ++p) {
            auto it = j.at("poses").find(std::string(poseName(BodyPose(p))));
            if (it == j.at("poses").end()) continue;
            for (int k = 0; k < 2; ++k) {
                auto e = it->find(kParts[k]);
                if (e == it->end()) continue;
                const auto& o = e->at("offset");
                const Vec3 v{o.at(0).get<float>(), o.at(1).get<float>(), o.at(2).get<float>()};
                if (!isFinite(v) || length(v) > 0.30f) { reset(); return false; }
                entries_[p][k] = {v, e->at("samples").get<uint32_t>()};
            }
        }
        return true;
    } catch (const nlohmann::json::exception&) { reset(); return false; }
}

}  // namespace kf
