// KineForge - temporal filtering (allocation-free).
// One Euro filter: Casiez, Roussel & Vogel, CHI 2012.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include "mathematics/math.hpp"

namespace kf {

struct OneEuroParams {
    float minCutoff = 1.5f;   // Hz - lower = smoother at rest
    float beta = 0.6f;        // speed coefficient - higher = less lag when moving
    float dCutoff = 1.0f;     // Hz - derivative cutoff
};

inline float oneEuroAlpha(float cutoff, float dt) {
    float tau = 1.0f / (2.0f * kPi * cutoff);
    return 1.0f / (1.0f + tau / dt);
}

class OneEuroVec3 {
public:
    Vec3 filter(const Vec3& x, float dt, const OneEuroParams& p) {
        if (!init_) { init_ = true; prev_ = x; dprev_ = {}; return x; }
        if (dt <= 0) return prev_;
        Vec3 dx = (x - prev_) / dt;
        float ad = oneEuroAlpha(p.dCutoff, dt);
        dprev_ = lerp(dprev_, dx, ad);
        float cutoff = p.minCutoff + p.beta * length(dprev_);
        float a = oneEuroAlpha(cutoff, dt);
        prev_ = lerp(prev_, x, a);
        return prev_;
    }
    const Vec3& velocity() const { return dprev_; }
    void reset() { init_ = false; }
    bool initialized() const { return init_; }
private:
    bool init_ = false;
    Vec3 prev_, dprev_;
};

class OneEuroQuat {
public:
    Quat filter(Quat q, float dt, const OneEuroParams& p) {
        q = normalize(q);
        if (!init_) { init_ = true; prev_ = q; rate_ = 0; return q; }
        if (dt <= 0) return prev_;
        q = alignHemisphere(q, prev_);
        float angRate = angleBetween(prev_, q) / dt;
        rate_ += (angRate - rate_) * oneEuroAlpha(p.dCutoff, dt);
        float cutoff = p.minCutoff + p.beta * rate_ * 0.5f;
        prev_ = slerp(prev_, q, oneEuroAlpha(cutoff, dt));
        return prev_;
    }
    void reset() { init_ = false; }
private:
    bool init_ = false;
    Quat prev_;
    float rate_ = 0;
};

// Map a user "smoothing" slider (0 = raw, 1 = very smooth) to One Euro parameters.
inline OneEuroParams smoothingToParams(float smoothing) {
    smoothing = clamp01(smoothing);
    OneEuroParams p;
    p.minCutoff = 12.0f * (1 - smoothing) + 0.4f * smoothing;
    p.beta = 1.5f * (1 - smoothing) + 0.15f * smoothing;
    return p;
}

}  // namespace kf
