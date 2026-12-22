// KineForge Engine - temporal synchronization primitives (allocation-free).
//   ClockSync     maps a device's own clock onto the engine clock and estimates its drift
//   SampleBuffer  time-ordered samples of one device, interpolated at any engine time
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>

#include "mathematics/math.hpp"

namespace kf {

// Network and scheduling delay only ever makes a packet arrive *later*, so the smallest
// (arrival - device time) seen in a window is the best view of the true clock offset.
// One minimum is kept per second; a least-squares line through them gives offset and drift.
class ClockSync {
public:
    static constexpr int kWindows = 24;
    static constexpr int64_t kWindowNs = 1'000'000'000;
    static constexpr int64_t kResetNs = 500'000'000;   // a jump this large means the device restarted

    // Returns the engine-clock time at which the sample was taken (never later than arrival).
    uint64_t normalize(uint64_t deviceNs, uint64_t arrivalNs) {
        const int64_t dev = int64_t(deviceNs), arr = int64_t(arrivalNs), off = arr - dev;
        if (!init_ || std::llabs((dev - lastDev_) - (arr - lastArr_)) > kResetNs) restart(dev, off);
        lastDev_ = dev; lastArr_ = arr;
        if (dev - windowStart_ >= kWindowNs) closeWindow(dev);
        if (off < curMin_) { curMin_ = off; curMinDev_ = dev; }

        double est = predict(dev);
        if (double(off - base_) < est) est = double(off - base_);   // arrived sooner than thought possible
        const double above = double(off - base_) - est;
        latencyMs_ += (above * 1e-6 - latencyMs_) * 0.05;
        jitterMs_ += (std::fabs(above * 1e-6 - latencyMs_) - jitterMs_) * 0.05;
        ++samples_;
        const int64_t t = dev + base_ + int64_t(est);
        return uint64_t(std::clamp<int64_t>(t, 0, arr));
    }
    bool valid() const { return init_; }
    double driftPpm() const { return slope_ * 1e6; }
    // Delay above the fastest packet seen. One-way latency itself is not observable.
    double extraLatencyMs() const { return latencyMs_; }
    double jitterMs() const { return jitterMs_; }
    uint64_t samples() const { return samples_; }
    int resets() const { return resets_; }

private:
    void restart(int64_t dev, int64_t off) {
        if (init_) ++resets_;
        init_ = true; base_ = off; origin_ = dev; count_ = 0; head_ = 0; slope_ = 0; intercept_ = 0;
        windowStart_ = dev; curMin_ = off; curMinDev_ = dev; lastDev_ = dev; lastArr_ = dev + off;
        latencyMs_ = jitterMs_ = 0;
    }
    void closeWindow(int64_t dev) {
        x_[head_] = double(curMinDev_ - origin_); y_[head_] = double(curMin_ - base_);
        head_ = (head_ + 1) % kWindows; count_ = std::min(count_ + 1, kWindows);
        windowStart_ = dev; curMin_ = INT64_MAX;
        double mx = 0, my = 0;
        for (int i = 0; i < count_; ++i) { mx += x_[i]; my += y_[i]; }
        mx /= count_; my /= count_;
        double sxx = 0, sxy = 0;
        for (int i = 0; i < count_; ++i) { sxx += (x_[i] - mx) * (x_[i] - mx); sxy += (x_[i] - mx) * (y_[i] - my); }
        // Fewer than 5 s of minima cannot separate drift from jitter; crystals stay within 500 ppm.
        slope_ = count_ >= 5 && sxx > 0 ? std::clamp(sxy / sxx, -5e-4, 5e-4) : 0.0;
        intercept_ = my - slope_ * mx;
    }
    double predict(int64_t dev) const {
        return count_ ? intercept_ + slope_ * double(dev - origin_) : double(curMin_ - base_);
    }
    bool init_ = false;
    int64_t base_ = 0, origin_ = 0, windowStart_ = 0, curMin_ = 0, curMinDev_ = 0, lastDev_ = 0, lastArr_ = 0;
    std::array<double, kWindows> x_{}, y_{};
    int count_ = 0, head_ = 0, resets_ = 0;
    double slope_ = 0, intercept_ = 0, latencyMs_ = 0, jitterMs_ = 0;
    uint64_t samples_ = 0;
};

struct TimedPose {
    uint64_t t = 0;
    Vec3 position;
    Quat rotation;
    float confidence = 0;
    bool hasPosition = false, hasRotation = false;
};

class SampleBuffer {
public:
    static constexpr int kCapacity = 16;
    enum class Insert : uint8_t { Appended, Reordered, Duplicate, TooOld };

    Insert insert(const TimedPose& s) {
        if (n_ == 0) { data_[0] = s; n_ = 1; return Insert::Appended; }
        const uint64_t newest = data_[n_ - 1].t;
        if (s.t > newest) {
            const double gapMs = double(s.t - newest) * 1e-6;
            if (gapMs < 500) {   // longer gaps are dropouts, not the device's rate
                if (intervalMs_ <= 0) intervalMs_ = gapMs;
                jitterMs_ += (std::fabs(gapMs - intervalMs_) - jitterMs_) * 0.1;
                intervalMs_ += (gapMs - intervalMs_) * 0.1;
            }
            push(s, n_);
            return Insert::Appended;
        }
        int i = n_ - 1;
        while (i >= 0 && data_[i].t > s.t) --i;
        if (i >= 0 && data_[i].t == s.t) { data_[i] = s; return Insert::Duplicate; }
        if (i < 0 && n_ == kCapacity) return Insert::TooOld;
        push(s, i + 1);
        return Insert::Reordered;
    }

    bool empty() const { return n_ == 0; }
    int size() const { return n_; }
    const TimedPose& newest() const { return data_[n_ - 1]; }
    double intervalMs() const { return intervalMs_; }
    double jitterMs() const { return jitterMs_; }
    void clear() { n_ = 0; intervalMs_ = jitterMs_ = 0; }

    // Pose at time t: interpolated between neighbours, otherwise the nearest end (never extrapolated).
    TimedPose at(uint64_t t) const {
        if (t >= data_[n_ - 1].t) return data_[n_ - 1];
        if (t <= data_[0].t) return data_[0];
        int hi = n_ - 1;
        while (hi > 0 && data_[hi - 1].t > t) --hi;
        const TimedPose &a = data_[hi - 1], &b = data_[hi];
        const float k = float(double(t - a.t) / double(b.t - a.t));
        TimedPose r = b;
        r.t = t;
        r.confidence = a.confidence + (b.confidence - a.confidence) * k;
        if (a.hasPosition && b.hasPosition) r.position = lerp(a.position, b.position, k);
        if (a.hasRotation && b.hasRotation) r.rotation = slerp(a.rotation, b.rotation, k);
        return r;
    }

private:
    void push(const TimedPose& s, int at) {
        if (n_ == kCapacity) {
            for (int i = 1; i < kCapacity; ++i) data_[i - 1] = data_[i];
            --n_; --at;
        }
        for (int i = n_; i > at; --i) data_[i] = data_[i - 1];
        data_[at] = s;
        ++n_;
    }
    std::array<TimedPose, kCapacity> data_{};
    int n_ = 0;
    double intervalMs_ = 0, jitterMs_ = 0;
};

}  // namespace kf
