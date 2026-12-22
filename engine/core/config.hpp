// KineForge - profile configuration (schemas/profile.schema.json), JSON load/save and
// versioned migration.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <map>
#include <string>

#include <nlohmann/json.hpp>

#include "estimation/estimator.hpp"
#include "inputs/camera/camera_input.hpp"
#include "inputs/network/network_input.hpp"
#include "outputs/vrchat-osc/vrchat_osc.hpp"

namespace kf {

constexpr int kProfileSchemaVersion = 3;

struct OscTarget {
    bool enabled = false;
    std::string host = "127.0.0.1";
    int port = 9000;
    float rateHz = 60;
};

struct ProfileConfig {
    std::string name = "Default";
    BodyProportions body = BodyProportions::reference();
    EstimatorConfig estimation;
    ClassifierConfig pose;
    FusionConfig fusion;
    CameraInputConfig camera;
    NetworkInputConfig network;
    vrchat::Config vrchat = vrchat::Config::defaults();
    OscTarget vrchatTarget{true, "127.0.0.1", 9000, 60};
    OscTarget genericTarget{false, "127.0.0.1", 9020, 90};
    OscTarget vmcTarget{false, "127.0.0.1", 39539, 60};   // Virtual Motion Capture protocol
    bool personalizationEnabled = false, personalizationLearning = false;
    nlohmann::json avatar;   // KineForge Avatar Profile reference, carried through unchanged
    bool steamvrEnabled = false;
    uint32_t steamvrMask = (1u << idx(Joint::Hips)) | (1u << idx(Joint::LeftAnkle)) | (1u << idx(Joint::RightAnkle));
    bool openvrEnabled = true;
    bool openvrUseTrackers = true;
    std::map<std::string, std::string> trackerAssignments;   // device serial -> joint name
    std::map<std::string, Transform> trackerOffsets;         // device serial -> tracker-to-joint offset
    float engineRateHz = 90;
};

// Upgrades older documents in place. Returns the version the document had.
int migrateProfile(nlohmann::json& j);
// Parses (after migration) with validation; unknown/invalid fields keep defaults and are
// reported in `warnings`.
ProfileConfig profileFromJson(nlohmann::json j, std::string* warnings = nullptr);
nlohmann::json profileToJson(const ProfileConfig& p);

}  // namespace kf
