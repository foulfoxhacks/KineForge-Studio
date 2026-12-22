// KineForge - clearly-labelled synthetic input for development and demos.
// Generates HMD + controller motion only; the real estimator does everything else.
// Every pose it produces is tagged TrackingSource::Simulated.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include "estimation/estimator.hpp"

namespace kf {

enum class SimScript : uint8_t { Cycle = 0, Standing, Walking, Crouching, Sitting, Lying, Running };

class Simulator {
public:
    explicit Simulator(float userHeight = 1.70f) : h_(userHeight) {}
    void setScript(SimScript s) { script_ = s; }
    SimScript script() const { return script_; }
    // Deterministic: the same t always yields the same input.
    void sample(double tSeconds, uint64_t nowNs, EstimatorInput& in) const;
    static const char* phaseName(double tSeconds);
    static constexpr double kCycleSeconds = 36.0;
private:
    float h_;
    SimScript script_ = SimScript::Cycle;
};

}  // namespace kf
