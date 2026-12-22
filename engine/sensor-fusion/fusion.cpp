// SPDX-License-Identifier: Apache-2.0
#include "sensor-fusion/fusion.hpp"

namespace kf {

namespace {
// Signed rotation about +Y contained in q.
float yawTwist(const Quat& q) { return wrapAngle(2.0f * std::atan2(q.y, q.w)); }
}  // namespace

float SensorFusion::sourceWeight(TrackingSource s) const {
    switch (s) {
        case TrackingSource::PhysicalTracker: return cfg_.trackerWeight;
        case TrackingSource::Imu: return cfg_.imuWeight;
        case TrackingSource::Camera: return cfg_.cameraWeight;
        default: return 1.0f;
    }
}

void SensorFusion::submit(const Observation& o) {
    if (o.joint >= Joint::Count) return;
    if (o.hasPosition && !isFinite(o.position)) return;
    if (o.hasRotation && !isFinite(o.rotation)) return;
    auto& js = slots_[idx(o.joint)];
    Slot* slot = nullptr;
    Slot* freeSlot = nullptr;
    Slot* oldest = &js[0];
    for (auto& s : js) {
        if (s.used && s.deviceId == o.deviceId && s.source == o.source) { slot = &s; break; }
        if (!s.used) { if (!freeSlot) freeSlot = &s; continue; }
        if (oldest->used && s.buffer.newest().t < oldest->buffer.newest().t) oldest = &s;
    }
    if (!slot) {
        slot = freeSlot ? freeSlot : oldest;   // bounded: evict the stalest
        *slot = Slot{};
        slot->used = true; slot->deviceId = o.deviceId; slot->source = o.source;
        hadDevice_[idx(o.joint)] = true;
    }
    TimedPose tp{o.timestampNs, o.position, normalize(o.rotation), o.confidence, o.hasPosition, o.hasRotation};

    // Glitch gate: a physically impossible jump is held back until three samples agree on it.
    if (o.hasPosition && !slot->buffer.empty() && slot->buffer.newest().hasPosition && o.timestampNs > slot->buffer.newest().t) {
        const TimedPose& last = slot->buffer.newest();
        const float dt = float(double(o.timestampNs - last.t) * 1e-9);
        if (dt < 0.25f && distance(o.position, last.position) > cfg_.maxSpeed * dt + 0.05f) {
            const bool agrees = slot->suspectCount > 0 && distance(o.position, slot->suspect.position) < 0.15f;
            slot->suspectCount = agrees ? slot->suspectCount + 1 : 1;
            slot->suspect = tp;
            ++slot->glitches; ++slot->recentGlitches;
            if (slot->suspectCount < 3) return;
            slot->buffer.clear();   // the device really moved (e.g. re-localized): restart its history
        }
        slot->suspectCount = 0;
    }
    switch (slot->buffer.insert(tp)) {
        case SampleBuffer::Insert::Reordered: ++slot->reordered; break;
        case SampleBuffer::Insert::TooOld: ++slot->dropped; break;
        default: break;
    }
}

void SensorFusion::clear() {
    for (auto& js : slots_) for (auto& s : js) s = Slot{};
    for (auto& c : continuity_) c = Continuity{};
    hadDevice_.fill(false); infoCount_.fill(0); rawValid_.fill(false);
    lastFuseNs_ = 0;
}

int SensorFusion::resetImuYaw(float headingYaw) {
    int n = 0;
    for (auto& js : slots_)
        for (auto& s : js)
            if (s.used && s.source == TrackingSource::Imu && !s.buffer.empty()) {
                s.yawCorrection = wrapAngle(headingYaw - yawOf(s.buffer.newest().rotation));
                ++n;
            }
    return n;
}

void SensorFusion::fuse(uint64_t nowNs, std::array<FusedJoint, kJointCount>& out) {
    const uint64_t timeoutNs = static_cast<uint64_t>(cfg_.timeoutSeconds * 1e9);
    float dt = 0;
    if (lastFuseNs_ && nowNs > lastFuseNs_) {
        dt = std::min(0.1f, float(double(nowNs - lastFuseNs_) * 1e-9));
        framePeriodMs_ += (dt * 1000.0 - framePeriodMs_) * 0.05;
    }
    lastFuseNs_ = nowNs;
    lost_ = 0;

    for (int j = 0; j < kJointCount; ++j) {
        FusedJoint r{};
        const JointSourceMode mode = cfg_.mode[j];
        infoCount_[j] = 0; rawValid_[j] = false;
        if (mode == JointSourceMode::EstimateOnly || mode == JointSourceMode::Disabled) { out[j] = r; continue; }

        // Pass 1: does a reliable physical tracker exist? If so, it takes precedence. An absolute
        // rotation measured on the same joint is the reference for IMU drift.
        bool reliableTracker = false, haveRef = false;
        Quat ref;
        for (auto& s : slots_[j]) {
            if (!s.used || s.buffer.empty()) continue;
            const TimedPose& p = s.buffer.newest();
            const bool fresh = nowNs < p.t || nowNs - p.t <= timeoutNs;
            if (!fresh || s.source != TrackingSource::PhysicalTracker || p.confidence < 0.6f) continue;
            if (p.hasPosition) reliableTracker = true;
            if (p.hasRotation) { ref = p.rotation; haveRef = true; }
        }

        Vec3 posSum; float posW = 0;
        Quat rotRef; float rotW = 0; Quat rotAcc{0, 0, 0, 0};
        float confMax = 0; int nSources = 0; TrackingSource best = TrackingSource::None; float bestW = 0;
        uint64_t newest = 0; bool anyStale = false;
        uint32_t key = 0;

        for (auto& s : slots_[j]) {
            if (!s.used || s.buffer.empty()) continue;
            const TimedPose& last = s.buffer.newest();
            const uint64_t age = nowNs >= last.t ? nowNs - last.t : 0;
            const bool stale = age > timeoutNs;

            // Reliability: dropouts and glitches cost trust quickly, good data earns it back slowly.
            const float target = stale ? 0.0f : (s.recentGlitches > 0 ? 0.3f : 1.0f);
            s.reliability += (target - s.reliability) * clamp01(dt / (target < s.reliability ? 1.0f : 3.0f));
            s.reliability = std::clamp(s.reliability, 0.05f, 1.0f);
            s.recentGlitches = 0;

            SourceInfo& inf = info_[j][infoCount_[j]++];
            inf = {};
            inf.deviceId = s.deviceId; inf.source = s.source; inf.confidence = last.confidence;
            inf.reliability = s.reliability; inf.ageMs = float(double(age) * 1e-6); inf.stale = stale;
            inf.intervalMs = float(s.buffer.intervalMs()); inf.jitterMs = float(s.buffer.jitterMs());
            inf.glitches = s.glitches; inf.reordered = s.reordered; inf.dropped = s.dropped;
            inf.yawCorrectionDeg = s.yawCorrection * kRad2Deg;
            if (stale) { anyStale = true; continue; }
            if (last.confidence < cfg_.minConfidence) continue;
            if (mode == JointSourceMode::PreferTracker && s.source != TrackingSource::PhysicalTracker && s.source != TrackingSource::Imu) continue;
            if (mode == JointSourceMode::PreferCamera && s.source != TrackingSource::Camera) continue;
            // A reliable tracker overrides camera positions entirely (no tug-of-war).
            if (reliableTracker && s.source == TrackingSource::Camera) continue;

            // Devices slower than the engine are read slightly in the past so that there is
            // always a newer sample to interpolate toward; full-rate devices add no delay.
            float delayMs = 0;
            if (cfg_.interpolate && s.buffer.size() > 2 && s.buffer.intervalMs() > framePeriodMs_ * 1.5)
                delayMs = std::min(cfg_.maxBufferMs, float(s.buffer.intervalMs() + 2 * s.buffer.jitterMs()));
            inf.bufferMs = delayMs;
            const TimedPose p = delayMs > 0 ? s.buffer.at(nowNs - uint64_t(delayMs * 1e6f)) : last;

            const float w = p.confidence * sourceWeight(s.source) * s.reliability;
            const bool usePos = p.hasPosition && s.source != TrackingSource::Imu;   // IMU positions are never absolute
            if (usePos) { posSum += p.position * w; posW += w; inf.positionShare = w; }
            if (p.hasRotation) {
                Quat q = p.rotation;
                if (s.source == TrackingSource::Imu) {
                    q = normalize(yawRotation(s.yawCorrection) * q);
                    if (haveRef && cfg_.imuDriftSeconds > 0) {
                        const float err = yawTwist(normalize(ref * conjugate(q)));
                        s.yawCorrection = wrapAngle(s.yawCorrection + err * clamp01(dt / cfg_.imuDriftSeconds));
                    }
                }
                if (rotW == 0) rotRef = q;
                q = alignHemisphere(q, rotRef);
                rotAcc = {rotAcc.w + q.w * w, rotAcc.x + q.x * w, rotAcc.y + q.y * w, rotAcc.z + q.z * w};
                rotW += w; inf.rotationShare = w;
            }
            if (usePos || p.hasRotation) {
                ++nSources;
                key += s.deviceId * 2654435761u + uint32_t(s.source) + 1;   // order-independent
                confMax = std::max(confMax, p.confidence);
                if (w > bestW) { bestW = w; best = s.source; if (usePos) { raw_[j] = last.position; rawValid_[j] = true; } }
                newest = std::max(newest, last.t);
            }
        }
        for (int i = 0; i < infoCount_[j]; ++i) {
            if (posW > 0) info_[j][i].positionShare /= posW;
            if (rotW > 0) info_[j][i].rotationShare /= rotW;
        }
        if (posW > 0) { r.hasPosition = true; r.position = posSum / posW; }
        if (rotW > 0) { r.hasRotation = true; r.rotation = normalize(rotAcc); }
        r.confidence = confMax;
        r.source = nSources > 1 ? TrackingSource::Fused : best;
        r.timestampNs = newest;
        r.lost = !r.hasPosition && !r.hasRotation && (anyStale || hadDevice_[j]);
        if (r.lost) ++lost_;

        // Handover: when the contributing devices change, start from where the joint was.
        Continuity& c = continuity_[j];
        if (r.hasPosition) {
            if (c.had && c.key != key && cfg_.handoverSeconds > 0) {
                c.offset = c.lastPosition - r.position;
                c.rotOffset = r.hasRotation ? normalize(c.lastRotation * conjugate(r.rotation)) : Quat::identity();
                c.t = 0;
            }
            if (c.t < 1) {
                c.t = std::min(1.0f, c.t + dt / std::max(0.01f, cfg_.handoverSeconds));
                const float k = 1 - smoothstep(0, 1, c.t);
                r.position += c.offset * k;
                if (r.hasRotation) r.rotation = normalize(slerp(Quat::identity(), c.rotOffset, k) * r.rotation);
            }
            c.lastPosition = r.position;
            if (r.hasRotation) c.lastRotation = r.rotation;
            c.key = key; c.had = true;
        } else {
            c = Continuity{};
        }
        out[j] = r;
    }
}

}  // namespace kf
