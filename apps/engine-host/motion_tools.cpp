// SPDX-License-Identifier: Apache-2.0
#include "motion_tools.hpp"

#include <fstream>

#include "export/motion_export.hpp"
#include "quality/motion_quality.hpp"

namespace kf::motion {

using nlohmann::json;

std::string sidecarPath(const std::string& r) { return r + ".json"; }

json loadSidecar(const std::string& r) {
    std::ifstream f(sidecarPath(r));
    if (!f) return json::object();
    json j = json::parse(f, nullptr, false);
    return j.is_object() && j.value("format", "") == "kineforge-recording" ? j : json::object();
}
bool saveSidecar(const std::string& r, const json& j) {
    std::ofstream f(sidecarPath(r));
    f << j.dump(2);
    return bool(f.flush());
}
ProfileConfig profileFor(const json& s, const ProfileConfig& fallback) {
    auto it = s.find("profile");
    return it != s.end() && it->is_object() ? profileFromJson(*it) : fallback;
}
void configure(Estimator& e, const ProfileConfig& p, const json& s) {
    e.configure(p.estimation, p.body, p.pose);
    auto& m = e.personalization();
    m.reset();
    if (auto it = s.find("personalization"); it != s.end()) m.fromJson(*it);
    m.enabled = p.personalizationEnabled;
    m.learning = p.personalizationLearning;
    e.reset();
}

bool process(const std::string& file, const ProfileConfig& fallback, const FrameFn& fn) {
    ReplayReader r;
    if (!r.open(file)) return false;
    const json s = loadSidecar(file);
    auto est = std::make_unique<Estimator>();
    configure(*est, profileFor(s, fallback), s);
    EstimatorInput in;
    SkeletonFrame f;
    while (r.next(in)) {
        const bool ok = est->update(in, f);
        ++f.frameIndex;
        fn(in, f, *est, ok);
    }
    return true;
}

namespace {
double recordingRate(const std::string& file) {
    ReplayReader r;
    EstimatorInput in;
    if (!r.open(file) || !r.next(in)) return 90;
    const uint64_t first = in.nowNs;
    uint64_t last = first, n = 0;
    while (r.next(in)) { last = in.nowNs; ++n; }
    return n && last > first ? double(n) * 1e9 / double(last - first) : 90;
}
}  // namespace

json analyze(const std::string& file, const ProfileConfig& fallback) {
    const json side = loadSidecar(file);
    const ProfileConfig prof = profileFor(side, fallback);
    MotionQuality q;
    uint32_t seen = 0, conflicts = 0;
    uint64_t first = 0, n = 0, invalid = 0, lockedFrames[2] = {}, crossing = 0;
    std::array<RecoveryState, kJointCount> state{};
    json events = json::array(), poses = json::object(), timeline = json::array();
    BodyPose lastPose = BodyPose::Unknown;
    const bool opened = process(file, fallback, [&](const EstimatorInput& in, const SkeletonFrame& f, const Estimator& e, bool ok) {
        if (!n++) first = in.nowNs;
        const double t = double(in.nowNs - first) * 1e-9;
        auto event = [&](const char* kind, std::string text, const char* joint) {
            if (events.size() < 5000) events.push_back({{"t", t}, {"frame", n - 1}, {"kind", kind}, {"text", std::move(text)}, {"joint", joint}});
        };
        if (!ok) ++invalid;
        uint32_t devices = 0;
        for (int j = 0; j < kJointCount; ++j) {
            if (in.fused[j].hasPosition || in.fused[j].hasRotation) devices |= 1u << j;
            const RecoveryState s = e.recovery(Joint(j));
            if (s != state[j] && !(state[j] == RecoveryState::Untracked && s == RecoveryState::Reacquiring && n < 3))
                event("recovery", recoveryName(s), kJointNames[j].data());
            state[j] = s;
        }
        seen |= devices;
        if (f.pose != lastPose) { event("pose", std::string(poseName(f.pose)), ""); lastPose = f.pose; }
        const std::string pn(poseName(f.pose));
        poses[pn] = poses.value(pn, uint64_t(0)) + 1;
        QualityFrame qf;
        qf.frame = &f; qf.deviceJoints = devices; qf.expectedJoints = seen; qf.calibrated = prof.body.isCalibrated();
        for (int i = 0; i < 2; ++i) { qf.contact[i] = e.contact(i).state; lockedFrames[i] += e.contact(i).locked; }
        q.add(qf);
        conflicts |= e.anatomy().conflicts;
        crossing += e.anatomy().intersections != 0;
        if (n % 9 == 1) {   // ~10 Hz overview for charts
            float conf = 0; int lost = 0;
            for (const auto& s : f.joints) conf += s.confidence;
            for (auto s : state) lost += s == RecoveryState::Holding || s == RecoveryState::Reconstructing;
            timeline.push_back({{"t", t}, {"frame", n - 1}, {"confidence", conf / kJointCount}, {"recovering", lost}, {"pose", int(f.pose)},
                                {"contact", {int(e.contact(0).state), int(e.contact(1).state)}}});
        }
    });
    if (!opened) return {{"ok", false}, {"error", "Cannot open recording (missing or wrong format)"}};
    for (const auto& m : side.value("markers", json::array())) events.push_back(m);
    json conflictNames = json::array();
    for (int j = 0; j < kJointCount; ++j) if ((conflicts >> j) & 1u) conflictNames.push_back(std::string(kJointNames[j]));
    return {{"ok", true}, {"format", "kineforge-analysis"}, {"version", 1}, {"engine", KF_VERSION}, {"file", file},
            {"frames", n}, {"rateHz", recordingRate(file)}, {"simulated", side.value("simulated", false)}, {"profile", prof.name},
            {"invalidFrames", invalid}, {"quality", q.report()}, {"events", events}, {"poseFrames", poses}, {"timeline", timeline},
            {"footLockFrames", {lockedFrames[0], lockedFrames[1]}}, {"selfIntersectionFrames", crossing}, {"boneLengthConflicts", conflictNames}};
}

json exportMotion(const std::string& file, const std::string& format, const std::string& out, const ProfileConfig& fallback) {
    const double rate = recordingRate(file);
    const ProfileConfig prof = profileFor(loadSidecar(file), fallback);
    { ReplayReader r; if (!r.open(file)) return {{"ok", false}, {"error", "Cannot open recording (missing or wrong format)"}}; }
    auto e = MotionExporter::create(format, out, prof.body, rate);
    if (!e) return {{"ok", false}, {"error", "Unknown format (bvh, csv, json) or output not writable"}};
    uint64_t n = 0;
    process(file, fallback, [&](const EstimatorInput&, const SkeletonFrame& f, const Estimator&, bool ok) { e->frame(f, ok); ++n; });
    if (!e->finish()) return {{"ok", false}, {"error", "Writing the export failed (disk full?)"}};
    return {{"ok", true}, {"file", out}, {"format", format}, {"frames", n}, {"rateHz", rate}};
}

}  // namespace kf::motion
