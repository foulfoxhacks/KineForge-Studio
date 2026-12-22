// SPDX-License-Identifier: Apache-2.0
#include "quality/motion_quality.hpp"

namespace kf {

namespace {
// 1 at or below `good`, 0 at or above `bad`, linear between.
double grade(double x, double good, double bad) { return std::clamp(1.0 - (x - good) / (bad - good), 0.0, 1.0); }
double round3(double v) { return std::round(v * 1000) / 1000; }
}  // namespace

void MotionQuality::add(const QualityFrame& q) {
    const SkeletonFrame& f = *q.frame;
    double dt = lastNs_ && f.timestampNs > lastNs_ ? double(f.timestampNs - lastNs_) * 1e-9 : 0;
    lastNs_ = f.timestampNs;
    if (dt > 0.1) {   // pause or mode change: differences across the gap are meaningless
        for (auto& j : joints_) j.have = 0;
        for (auto& ft : feet_) ft.had = false;
        dt = 0;
    }
    ++n_; seconds_ += dt; calibrated_ = q.calibrated;
    if (q.latencyMs >= 0) { latencySum_ += q.latencyMs; latencyMax_ = std::max(latencyMax_, double(q.latencyMs)); ++latencyN_; }

    for (int i = 0; i < kJointCount; ++i) {
        JointAcc& a = joints_[i];
        const JointState& s = f.joints[i];
        if ((q.expectedJoints >> i) & 1u) { ++a.expected; if (!((q.deviceJoints >> i) & 1u)) ++a.missing; }
        ++a.samples;
        if (!s.valid) { ++a.invalid; a.have = 0; continue; }
        a.conf += s.confidence; a.confSq += double(s.confidence) * s.confidence;
        if (a.have >= 2) {
            // Second difference: zero for constant velocity; its variance is 6x that of white noise.
            const Vec3 d2 = s.position - a.p1 * 2.0f + a.p2;
            a.jitterSq += double(lengthSq(d2)) / 6.0;
            const Quat step1 = normalize(a.q1 * conjugate(a.q2));
            const float dr = angleBetween(s.rotation, normalize(step1 * a.q1));
            a.rotSq += double(dr) * dr / 6.0;
            if (a.have >= 3) {
                // Constant-velocity forecast two frames ahead, compared with what happened.
                const Vec3 pred = a.p2 + (a.p2 - a.p3) * 2.0f;
                a.predSq += lengthSq(s.position - pred);
            }
            ++a.jitterN;
        }
        a.p3 = a.p2; a.p2 = a.p1; a.p1 = s.position;
        a.q2 = a.q1; a.q1 = s.rotation;
        a.have = std::min(a.have + 1, 3);
    }
    for (int i = 0; i < 2; ++i) {
        const JointState& s = f.joints[idx(i == 0 ? Joint::LeftAnkle : Joint::RightAnkle)];
        const bool planted = s.valid && q.contact[i] == ContactState::Flat;
        if (planted && feet_[i].had) {
            feet_[i].slide += std::hypot(s.position.x - feet_[i].last.x, s.position.z - feet_[i].last.z);
            feet_[i].seconds += dt;
        }
        feet_[i].last = s.position; feet_[i].had = planted;
    }
}

nlohmann::json MotionQuality::report() const {
    using nlohmann::json;
    json out;
    json arr = json::array();
    double jointSum = 0, stability = 0, dropout = 0, consistency = 0, predMm = 0, posMm = 0, rotDeg = 0;
    for (int i = 0; i < kJointCount; ++i) {
        const JointAcc& a = joints_[i];
        const double jn = double(std::max<uint64_t>(1, a.jitterN)), valid = double(std::max<uint64_t>(1, a.samples - a.invalid));
        const double jitter = std::sqrt(a.jitterSq / jn) * 1000, rot = std::sqrt(a.rotSq / jn) * kRad2Deg, pred = std::sqrt(a.predSq / jn) * 1000;
        const double mean = a.conf / valid, sd = std::sqrt(std::max(0.0, a.confSq / valid - mean * mean));
        const double drop = std::max(a.expected ? double(a.missing) / a.expected : 0.0, a.samples ? double(a.invalid) / a.samples : 0.0);
        const double gPos = grade(jitter, 0.5, 6), gRot = grade(rot, 0.2, 3), gDrop = grade(drop, 0, 0.25), gConf = grade(sd, 0.03, 0.30);
        const double score = 100 * (0.35 * gPos + 0.20 * gRot + 0.25 * gDrop + 0.20 * gConf);
        arr.push_back({{"name", std::string(kJointNames[i])}, {"score", round3(score)}, {"positionJitterMm", round3(jitter)},
                       {"rotationJitterDeg", round3(rot)}, {"dropout", round3(drop)}, {"confidenceMean", round3(mean)},
                       {"confidenceStdDev", round3(sd)}, {"predictionErrorMm", round3(pred)}});
        jointSum += score; stability += 0.65 * gPos + 0.35 * gRot; dropout += drop; consistency += gConf;
        predMm += pred; posMm += jitter; rotDeg += rot;
    }
    const double n = kJointCount;
    const double contactSeconds = feet_[0].seconds + feet_[1].seconds;
    const double slideMmS = contactSeconds > 0.5 ? (feet_[0].slide + feet_[1].slide) * 1000 / contactSeconds : -1;
    const double latency = latencyN_ ? latencySum_ / double(latencyN_) : -1;
    // Components that were not measured are left out and the weights renormalized.
    struct Part { const char* name; double weight, value; bool known; };
    const Part parts[] = {
        {"joints", 0.50, jointSum / n / 100, true},
        {"footSliding", 0.20, grade(slideMmS, 5, 80), slideMmS >= 0},
        {"prediction", 0.10, grade(predMm / n, 2, 25), true},
        {"latency", 0.10, grade(latency, 5, 50), latency >= 0},
        {"calibration", 0.10, calibrated_ ? 1.0 : 0.0, true},
    };
    double w = 0, total = 0;
    json comp = json::object();
    for (const auto& p : parts) {
        if (!p.known) { comp[p.name] = nullptr; continue; }
        comp[p.name] = round3(p.value * 100); w += p.weight; total += p.weight * p.value;
    }
    out["frames"] = n_; out["seconds"] = round3(seconds_);
    out["score"] = seconds_ >= 1.0 ? json(round3(100 * total / w)) : json(nullptr);
    out["components"] = comp;
    out["metrics"] = {{"stability", round3(stability / n * 100)}, {"positionJitterMm", round3(posMm / n)},
                      {"rotationJitterDeg", round3(rotDeg / n)}, {"dropout", round3(dropout / n)},
                      {"confidenceConsistency", round3(consistency / n * 100)}, {"predictionErrorMm", round3(predMm / n)},
                      {"footSlidingMmPerSecond", slideMmS >= 0 ? json(round3(slideMmS)) : json(nullptr)},
                      {"contactSeconds", round3(contactSeconds)},
                      {"latencyMsMean", latency >= 0 ? json(round3(latency)) : json(nullptr)},
                      {"latencyMsMax", latency >= 0 ? json(round3(latencyMax_)) : json(nullptr)}, {"calibrated", calibrated_}};
    out["joints"] = arr;
    return out;
}

}  // namespace kf
