// SPDX-License-Identifier: Apache-2.0
#include "core/config.hpp"

namespace kf {

using nlohmann::json;

namespace {
const char* kModeNames[] = {"auto", "estimate", "tracker", "camera", "disabled"};
const char* kPoseModes[] = {"auto", "standing", "sitting", "lying"};
const char* kHeightSources[] = {"reference", "user", "measured"};

template <typename T>
void get(const json& j, const char* key, T& out, std::string* warn) {
    auto it = j.find(key);
    if (it == j.end()) return;
    try { out = it->template get<T>(); }
    catch (...) { if (warn) *warn += std::string("invalid value for '") + key + "'; "; }
}
void getRange(const json& j, const char* key, float& out, float lo, float hi, std::string* warn) {
    float v = out;
    get(j, key, v, warn);
    if (v < lo || v > hi || !std::isfinite(v)) {
        if (warn && j.contains(key)) *warn += std::string("'") + key + "' out of range; ";
        return;
    }
    out = v;
}
int indexOf(const char* const* names, int n, const std::string& s, int def) {
    for (int i = 0; i < n; ++i) if (s == names[i]) return i;
    return def;
}
}  // namespace

int migrateProfile(json& j) {
    int v = j.value("schemaVersion", 0);
    if (v < 1) {
        // v0 (pre-release prototypes): flat keys.
        if (j.contains("smoothing")) j["estimation"]["smoothing"] = j["smoothing"];
        if (j.contains("height")) { j["body"]["height"] = j["height"]; j["body"]["heightSource"] = "user"; }
        if (j.contains("oscPort")) j["outputs"]["vrchatOsc"]["port"] = j["oscPort"];
        for (const char* k : {"smoothing", "height", "oscPort"}) j.erase(k);
    }
    if (v < 2) {
        // v1 -> v2: "feet" output flag replaced by explicit tracker slots.
        auto& vr = j["outputs"]["vrchatOsc"];
        if (vr.is_object() && vr.contains("feet") && !vr.contains("slots")) {
            bool feet = vr["feet"].get<bool>();
            vr["slots"] = json::array({{{"enabled", true}, {"joint", "Hips"}},
                                       {{"enabled", feet}, {"joint", "LeftAnkle"}},
                                       {{"enabled", feet}, {"joint", "RightAnkle"}}});
            vr.erase("feet");
        }
    }
    // v2 -> v3 only adds sections (contact, constraints, recovery, sync, vmc, personalization,
    // avatar); a missing section means "defaults", so nothing has to be rewritten.
    j["schemaVersion"] = kProfileSchemaVersion;
    return v;
}

ProfileConfig profileFromJson(json j, std::string* w) {
    ProfileConfig p;
    if (!j.is_object()) { if (w) *w += "profile is not an object; "; return p; }
    migrateProfile(j);
    get(j, "name", p.name, w);

    if (auto b = j.find("body"); b != j.end() && b->is_object()) {
        float h = p.body.height;
        getRange(*b, "height", h, 1.0f, 2.4f, w);
        std::string src = "reference";
        get(*b, "heightSource", src, w);
        getRange(*b, "armScale", p.body.armScale, 0.7f, 1.3f, w);
        getRange(*b, "legScale", p.body.legScale, 0.7f, 1.3f, w);
        getRange(*b, "torsoScale", p.body.torsoScale, 0.7f, 1.3f, w);
        getRange(*b, "shoulderScale", p.body.shoulderScale, 0.7f, 1.3f, w);
        getRange(*b, "hipScale", p.body.hipScale, 0.7f, 1.3f, w);
        p.body.deriveFromHeight(h);
        p.body.heightSource = static_cast<HeightSource>(indexOf(kHeightSources, 3, src, 0));
    }
    if (auto e = j.find("estimation"); e != j.end() && e->is_object()) {
        auto& c = p.estimation;
        getRange(*e, "smoothing", c.smoothing, 0, 1, w);
        getRange(*e, "predictionMs", c.predictionMs, 0, 50, w);
        getRange(*e, "bodyYawDeadzoneDeg", c.bodyYawDeadzoneDeg, 0, 90, w);
        getRange(*e, "leanCounterbalance", c.leanCounterbalance, 0, 1, w);
        getRange(*e, "stepThreshold", c.stepThreshold, 0.05f, 0.6f, w);
        getRange(*e, "stepDuration", c.stepDuration, 0.1f, 1.0f, w);
        getRange(*e, "stepHeight", c.stepHeight, 0, 0.3f, w);
        getRange(*e, "floorOffset", c.floorOffset, -0.5f, 0.5f, w);
        getRange(*e, "seatHeight", c.seatHeight, 0.2f, 0.9f, w);
        getRange(*e, "transitionSeconds", c.transitionSeconds, 0.05f, 2.0f, w);
        get(*e, "estimateElbows", c.estimateElbows, w);
        getRange(*e, "kneeStability", c.kneeStability, 0, 1, w);
    }
    if (auto s = j.find("contact"); s != j.end() && s->is_object()) {
        auto& c = p.estimation.contact;
        get(*s, "enabled", c.enabled, w);
        get(*s, "lockFeet", c.lockFeet, w);
        getRange(*s, "contactHeight", c.contactHeight, 0.005f, 0.2f, w);
        getRange(*s, "releaseHeight", c.releaseHeight, 0.01f, 0.4f, w);
        getRange(*s, "contactSpeed", c.contactSpeed, 0.02f, 2, w);
        getRange(*s, "releaseSpeed", c.releaseSpeed, 0.05f, 4, w);
        getRange(*s, "dwellSeconds", c.dwellSeconds, 0, 1, w);
        getRange(*s, "releaseDistance", c.releaseDistance, 0.01f, 0.4f, w);
        getRange(*s, "releaseSeconds", c.releaseSeconds, 0.02f, 1, w);
        getRange(*s, "minConfidence", c.minConfidence, 0, 1, w);
        // The release thresholds must not be tighter than the contact ones, or contact flickers.
        c.releaseHeight = std::max(c.releaseHeight, c.contactHeight);
        c.releaseSpeed = std::max(c.releaseSpeed, c.contactSpeed);
    }
    if (auto s = j.find("constraints"); s != j.end() && s->is_object()) {
        auto& c = p.estimation.anatomy;
        get(*s, "enabled", c.enabled, w);
        getRange(*s, "kneeMaxFlexionDeg", c.kneeMaxFlexionDeg, 60, 175, w);
        getRange(*s, "elbowMaxFlexionDeg", c.elbowMaxFlexionDeg, 60, 175, w);
        getRange(*s, "spineMaxBendDeg", c.spineMaxBendDeg, 5, 90, w);
        getRange(*s, "hipFlexionDeg", c.hipFlexionDeg, 45, 170, w);
        getRange(*s, "hipExtensionDeg", c.hipExtensionDeg, 0, 90, w);
        getRange(*s, "hipAbductionDeg", c.hipAbductionDeg, 10, 90, w);
        getRange(*s, "shoulderGirdle", c.shoulderGirdle, 0, 0.12f, w);
        get(*s, "detectSelfIntersection", c.detectSelfIntersection, w);
    }
    if (auto s = j.find("recovery"); s != j.end() && s->is_object()) {
        auto& c = p.estimation.recovery;
        getRange(*s, "holdSeconds", c.holdSeconds, 0, 1, w);          // bounded: a stale pose is never shown for long
        getRange(*s, "halfLifeSeconds", c.halfLifeSeconds, 0.02f, 1, w);
        getRange(*s, "reconstructSeconds", c.reconstructSeconds, 0.05f, 3, w);
        getRange(*s, "reacquireSeconds", c.reacquireSeconds, 0.05f, 3, w);
    }
    if (auto s = j.find("sync"); s != j.end() && s->is_object()) {
        get(*s, "interpolate", p.fusion.interpolate, w);
        getRange(*s, "maxBufferMs", p.fusion.maxBufferMs, 0, 100, w);
        getRange(*s, "handoverSeconds", p.fusion.handoverSeconds, 0, 2, w);
        getRange(*s, "maxSpeed", p.fusion.maxSpeed, 2, 50, w);
        getRange(*s, "imuDriftSeconds", p.fusion.imuDriftSeconds, 0, 120, w);
    }
    if (auto s = j.find("personalization"); s != j.end() && s->is_object()) {
        get(*s, "enabled", p.personalizationEnabled, w);
        get(*s, "learning", p.personalizationLearning, w);
    }
    if (auto s = j.find("avatar"); s != j.end() && s->is_object()) p.avatar = *s;
    if (auto ps = j.find("pose"); ps != j.end() && ps->is_object()) {
        std::string m = "auto";
        get(*ps, "mode", m, w);
        p.pose.mode = static_cast<PoseMode>(indexOf(kPoseModes, 4, m, 0));
        get(*ps, "allowAutoSitting", p.pose.allowAutoSitting, w);
        getRange(*ps, "dwellSeconds", p.pose.dwellSeconds, 0.05f, 3.0f, w);
        if (auto cp = ps->find("customPoses"); cp != ps->end() && cp->is_array()) {
            for (const auto& c : *cp) {
                if (p.pose.customPoses.size() >= 16) break;
                CustomPose x;
                get(c, "name", x.name, w);
                getRange(c, "minHeightRatio", x.minHeightRatio, 0, 2, w);
                getRange(c, "maxHeightRatio", x.maxHeightRatio, 0, 2, w);
                getRange(c, "minPitchDeg", x.minPitchDeg, -90, 90, w);
                getRange(c, "maxPitchDeg", x.maxPitchDeg, -90, 90, w);
                getRange(c, "minRollDeg", x.minRollDeg, -180, 180, w);
                getRange(c, "maxRollDeg", x.maxRollDeg, -180, 180, w);
                std::string layout = "Standing";
                get(c, "layout", layout, w);
                for (int i = 1; i < int(BodyPose::Custom); ++i) if (poseName(BodyPose(i)) == layout) x.layout = BodyPose(i);
                p.pose.customPoses.push_back(x);
            }
        }
    }
    if (auto f = j.find("fusion"); f != j.end() && f->is_object()) {
        getRange(*f, "trackerWeight", p.fusion.trackerWeight, 0.1f, 100, w);
        getRange(*f, "imuWeight", p.fusion.imuWeight, 0.1f, 100, w);
        getRange(*f, "cameraWeight", p.fusion.cameraWeight, 0.1f, 100, w);
        getRange(*f, "timeoutSeconds", p.fusion.timeoutSeconds, 0.02f, 2.0f, w);
        if (auto jm = f->find("jointModes"); jm != f->end() && jm->is_object()) {
            for (auto it = jm->begin(); it != jm->end(); ++it) {
                Joint jt;
                if (!jointFromName(it.key(), jt) || !it->is_string()) continue;
                p.fusion.mode[idx(jt)] = static_cast<JointSourceMode>(indexOf(kModeNames, 5, it->get<std::string>(), 0));
            }
        }
    }
    if (auto o = j.find("outputs"); o != j.end() && o->is_object()) {
        if (auto v = o->find("vrchatOsc"); v != o->end() && v->is_object()) {
            get(*v, "enabled", p.vrchatTarget.enabled, w);
            get(*v, "host", p.vrchatTarget.host, w);
            get(*v, "port", p.vrchatTarget.port, w);
            getRange(*v, "rateHz", p.vrchatTarget.rateHz, 1, 240, w);
            get(*v, "sendHeadReference", p.vrchat.sendHeadReference, w);
            get(*v, "useBundle", p.vrchat.useBundle, w);
            getRange(*v, "minConfidence", p.vrchat.minConfidence, 0, 1, w);
            if (auto s = v->find("slots"); s != v->end() && s->is_array()) {
                for (int i = 0; i < 8; ++i) p.vrchat.slots[i].enabled = false;
                for (size_t i = 0; i < s->size() && i < 8; ++i) {
                    const auto& e = (*s)[i];
                    get(e, "enabled", p.vrchat.slots[i].enabled, w);
                    std::string jn;
                    get(e, "joint", jn, w);
                    Joint jt = Joint::Hips;
                    if (jointFromName(jn, jt)) p.vrchat.slots[i].joint = jt;
                }
            }
        }
        if (auto g = o->find("genericOsc"); g != o->end() && g->is_object()) {
            get(*g, "enabled", p.genericTarget.enabled, w);
            get(*g, "host", p.genericTarget.host, w);
            get(*g, "port", p.genericTarget.port, w);
            getRange(*g, "rateHz", p.genericTarget.rateHz, 1, 240, w);
        }
        if (auto g = o->find("vmc"); g != o->end() && g->is_object()) {
            get(*g, "enabled", p.vmcTarget.enabled, w);
            get(*g, "host", p.vmcTarget.host, w);
            get(*g, "port", p.vmcTarget.port, w);
            getRange(*g, "rateHz", p.vmcTarget.rateHz, 1, 240, w);
        }
        if (auto s = o->find("steamvr"); s != o->end() && s->is_object()) {
            get(*s, "enabled", p.steamvrEnabled, w);
            if (auto js = s->find("joints"); js != s->end() && js->is_array()) {
                p.steamvrMask = 0;
                for (const auto& n : *js) {
                    Joint jt = Joint::Hips;
                    if (n.is_string() && jointFromName(n.get<std::string>(), jt)) p.steamvrMask |= 1u << idx(jt);
                }
            }
        }
    }
    if (auto in = j.find("inputs"); in != j.end() && in->is_object()) {
        if (auto ov = in->find("openvr"); ov != in->end() && ov->is_object()) {
            get(*ov, "enabled", p.openvrEnabled, w);
            get(*ov, "useTrackers", p.openvrUseTrackers, w);
            if (auto ta = ov->find("trackerAssignments"); ta != ov->end() && ta->is_object())
                for (auto it = ta->begin(); it != ta->end(); ++it)
                    if (it->is_string()) p.trackerAssignments[it.key()] = it->get<std::string>();
            if (auto to = ov->find("trackerOffsets"); to != ov->end() && to->is_object())
                for (auto it = to->begin(); it != to->end(); ++it) {
                    if (!it->is_array() || it->size() != 7) continue;
                    auto f = [&](int i) { return (*it)[i].get<float>(); };
                    Transform t{{f(0), f(1), f(2)}, normalize(Quat{f(3), f(4), f(5), f(6)})};
                    if (isFinite(t.position) && length(t.position) < 1.0f) p.trackerOffsets[it.key()] = t;
                }
        }
        if (auto c = in->find("camera"); c != in->end() && c->is_object()) {
            get(*c, "enabled", p.camera.enabled, w);
            get(*c, "aligned", p.camera.aligned, w);
            getRange(*c, "scale", p.camera.scale, 0.5f, 2.0f, w);
            getRange(*c, "minVisibility", p.camera.minVisibility, 0, 1, w);
            get(*c, "useHips", p.camera.useHips, w);
            get(*c, "useKnees", p.camera.useKnees, w);
            get(*c, "useFeet", p.camera.useFeet, w);
            get(*c, "useElbows", p.camera.useElbows, w);
            get(*c, "useChest", p.camera.useChest, w);
            if (auto a = c->find("alignment"); a != c->end() && a->is_array() && a->size() == 4)
                p.camera.alignment = normalize(Quat{(*a)[0].get<float>(), (*a)[1].get<float>(), (*a)[2].get<float>(), (*a)[3].get<float>()});
        }
        if (auto n = in->find("network"); n != in->end() && n->is_object()) {
            get(*n, "enabled", p.network.enabled, w);
            get(*n, "port", p.network.port, w);
            std::string src = "tracker";
            get(*n, "vrchatFormatSource", src, w);
            p.network.vrchatFormatSource = src == "imu" ? TrackingSource::Imu : TrackingSource::PhysicalTracker;
        }
    }
    if (auto e = j.find("engine"); e != j.end() && e->is_object()) getRange(*e, "rateHz", p.engineRateHz, 30, 144, w);
    return p;
}

json profileToJson(const ProfileConfig& p) {
    json j;
    j["schemaVersion"] = kProfileSchemaVersion;
    j["name"] = p.name;
    const auto& b = p.body;
    j["body"] = {{"height", b.height}, {"heightSource", kHeightSources[int(b.heightSource)]},
                 {"armScale", b.armScale}, {"legScale", b.legScale}, {"torsoScale", b.torsoScale},
                 {"shoulderScale", b.shoulderScale}, {"hipScale", b.hipScale}};
    const auto& e = p.estimation;
    j["estimation"] = {{"smoothing", e.smoothing}, {"predictionMs", e.predictionMs},
                       {"bodyYawDeadzoneDeg", e.bodyYawDeadzoneDeg}, {"leanCounterbalance", e.leanCounterbalance},
                       {"stepThreshold", e.stepThreshold}, {"stepDuration", e.stepDuration}, {"stepHeight", e.stepHeight},
                       {"floorOffset", e.floorOffset}, {"seatHeight", e.seatHeight},
                       {"transitionSeconds", e.transitionSeconds}, {"estimateElbows", e.estimateElbows},
                       {"kneeStability", e.kneeStability}};
    const auto& ct = e.contact;
    j["contact"] = {{"enabled", ct.enabled}, {"lockFeet", ct.lockFeet}, {"contactHeight", ct.contactHeight}, {"releaseHeight", ct.releaseHeight},
                    {"contactSpeed", ct.contactSpeed}, {"releaseSpeed", ct.releaseSpeed}, {"dwellSeconds", ct.dwellSeconds},
                    {"releaseDistance", ct.releaseDistance}, {"releaseSeconds", ct.releaseSeconds}, {"minConfidence", ct.minConfidence}};
    const auto& an = e.anatomy;
    j["constraints"] = {{"enabled", an.enabled}, {"kneeMaxFlexionDeg", an.kneeMaxFlexionDeg}, {"elbowMaxFlexionDeg", an.elbowMaxFlexionDeg},
                        {"spineMaxBendDeg", an.spineMaxBendDeg}, {"hipFlexionDeg", an.hipFlexionDeg}, {"hipExtensionDeg", an.hipExtensionDeg},
                        {"hipAbductionDeg", an.hipAbductionDeg}, {"shoulderGirdle", an.shoulderGirdle},
                        {"detectSelfIntersection", an.detectSelfIntersection}};
    const auto& rc = e.recovery;
    j["recovery"] = {{"holdSeconds", rc.holdSeconds}, {"halfLifeSeconds", rc.halfLifeSeconds},
                     {"reconstructSeconds", rc.reconstructSeconds}, {"reacquireSeconds", rc.reacquireSeconds}};
    j["sync"] = {{"interpolate", p.fusion.interpolate}, {"maxBufferMs", p.fusion.maxBufferMs}, {"handoverSeconds", p.fusion.handoverSeconds},
                 {"maxSpeed", p.fusion.maxSpeed}, {"imuDriftSeconds", p.fusion.imuDriftSeconds}};
    j["personalization"] = {{"enabled", p.personalizationEnabled}, {"learning", p.personalizationLearning}};
    if (p.avatar.is_object()) j["avatar"] = p.avatar;
    json cps = json::array();
    for (const auto& c : p.pose.customPoses)
        cps.push_back({{"name", c.name}, {"minHeightRatio", c.minHeightRatio}, {"maxHeightRatio", c.maxHeightRatio},
                       {"minPitchDeg", c.minPitchDeg}, {"maxPitchDeg", c.maxPitchDeg}, {"minRollDeg", c.minRollDeg},
                       {"maxRollDeg", c.maxRollDeg}, {"layout", std::string(poseName(c.layout))}});
    j["pose"] = {{"mode", kPoseModes[int(p.pose.mode)]}, {"allowAutoSitting", p.pose.allowAutoSitting},
                 {"dwellSeconds", p.pose.dwellSeconds}, {"customPoses", cps}};
    json modes = json::object();
    for (int i = 0; i < kJointCount; ++i) modes[std::string(kJointNames[i])] = kModeNames[int(p.fusion.mode[i])];
    j["fusion"] = {{"trackerWeight", p.fusion.trackerWeight}, {"imuWeight", p.fusion.imuWeight},
                   {"cameraWeight", p.fusion.cameraWeight}, {"timeoutSeconds", p.fusion.timeoutSeconds}, {"jointModes", modes}};
    json slots = json::array();
    for (const auto& s : p.vrchat.slots) slots.push_back({{"enabled", s.enabled}, {"joint", std::string(jointName(s.joint))}});
    json svr = json::array();
    for (int i = 0; i < kJointCount; ++i) if (p.steamvrMask & (1u << i)) svr.push_back(std::string(kJointNames[i]));
    j["outputs"] = {
        {"vrchatOsc", {{"enabled", p.vrchatTarget.enabled}, {"host", p.vrchatTarget.host}, {"port", p.vrchatTarget.port},
                       {"rateHz", p.vrchatTarget.rateHz}, {"sendHeadReference", p.vrchat.sendHeadReference},
                       {"useBundle", p.vrchat.useBundle}, {"minConfidence", p.vrchat.minConfidence}, {"slots", slots}}},
        {"genericOsc", {{"enabled", p.genericTarget.enabled}, {"host", p.genericTarget.host}, {"port", p.genericTarget.port}, {"rateHz", p.genericTarget.rateHz}}},
        {"vmc", {{"enabled", p.vmcTarget.enabled}, {"host", p.vmcTarget.host}, {"port", p.vmcTarget.port}, {"rateHz", p.vmcTarget.rateHz}}},
        {"steamvr", {{"enabled", p.steamvrEnabled}, {"joints", svr}}}};
    const auto& c = p.camera;
    json offsets = json::object();
    for (const auto& [serial, t] : p.trackerOffsets)
        offsets[serial] = {t.position.x, t.position.y, t.position.z, t.rotation.w, t.rotation.x, t.rotation.y, t.rotation.z};
    j["inputs"] = {
        {"openvr", {{"enabled", p.openvrEnabled}, {"useTrackers", p.openvrUseTrackers}, {"trackerAssignments", p.trackerAssignments}, {"trackerOffsets", offsets}}},
        {"camera", {{"enabled", c.enabled}, {"aligned", c.aligned}, {"scale", c.scale}, {"minVisibility", c.minVisibility},
                    {"useHips", c.useHips}, {"useKnees", c.useKnees}, {"useFeet", c.useFeet}, {"useElbows", c.useElbows},
                    {"useChest", c.useChest}, {"alignment", {c.alignment.w, c.alignment.x, c.alignment.y, c.alignment.z}}}},
        {"network", {{"enabled", p.network.enabled}, {"port", p.network.port},
                     {"vrchatFormatSource", p.network.vrchatFormatSource == TrackingSource::Imu ? "imu" : "tracker"}}}};
    j["engine"] = {{"rateHz", p.engineRateHz}};
    return j;
}

}  // namespace kf
