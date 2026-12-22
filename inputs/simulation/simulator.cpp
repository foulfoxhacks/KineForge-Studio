// SPDX-License-Identifier: Apache-2.0
#include "inputs/simulation/simulator.hpp"

namespace kf {

namespace {
struct Phase { const char* name; double start, end; SimScript script; };
constexpr Phase kPhases[] = {
    {"Standing", 0, 5, SimScript::Standing},
    {"Walking", 5, 13, SimScript::Walking},
    {"Running", 13, 16, SimScript::Running},
    {"Crouching", 16, 21, SimScript::Crouching},
    {"Sitting", 21, 28, SimScript::Sitting},
    {"Lying", 28, 34, SimScript::Lying},
    {"Standing", 34, 36, SimScript::Standing},
};
float ease(double a, double b, double t) { return smoothstep(float(a), float(b), float(t)); }
}  // namespace

const char* Simulator::phaseName(double t) {
    double c = std::fmod(t, kCycleSeconds);
    for (const auto& p : kPhases) if (c >= p.start && c < p.end) return p.name;
    return "Standing";
}

void Simulator::sample(double t, uint64_t nowNs, EstimatorInput& in) const {
    const float eye = 0.936f * h_;
    SimScript s = script_;
    double local = t;
    double phaseStart = 0, phaseEnd = 1e9;
    if (s == SimScript::Cycle) {
        double c = std::fmod(t, kCycleSeconds);
        for (const auto& p : kPhases)
            if (c >= p.start && c < p.end) { s = p.script; local = c - p.start; phaseStart = p.start; phaseEnd = p.end; }
    }
    double dur = phaseEnd - phaseStart;
    // Fade in/out of non-standing phases so transitions are continuous.
    float in01 = s == SimScript::Cycle ? 1.0f : ease(0, 1.2, local) * (1 - ease(dur - 1.2, dur, local));
    if (script_ != SimScript::Cycle) in01 = 1;

    Vec3 headPos{0, eye, 0};
    float yaw = 0, pitch = 0, roll = 0;
    float sway = float(std::sin(t * 1.3)) * 0.01f;   // natural standing sway
    headPos.x += sway;
    switch (s) {
        case SimScript::Walking:
        case SimScript::Running: {
            float r = 1.2f;
            float speed = s == SimScript::Running ? 2.6f : 1.1f;   // m/s along a circle
            double ang = local * speed / r;
            headPos = {r * float(std::sin(ang)), eye, r * float(std::cos(ang)) - r};
            headPos.y += float(std::sin(ang * r / speed * 2 * kPi * (s == SimScript::Running ? 1.4 : 0.9))) * 0.02f;
            yaw = float(ang) - kPi * 0.5f;    // face the direction of travel
            // Blend speed in/out at phase boundaries via position easing.
            headPos = lerp(Vec3{0, eye, 0}, headPos, ease(0, 0.6, local) * (1 - ease(dur - 0.6, dur, local)));
            break;
        }
        case SimScript::Crouching:
            headPos.y = eye - in01 * 0.38f * h_ * float(0.75 + 0.25 * std::sin(local * 1.5));
            pitch = -in01 * 0.25f;
            break;
        case SimScript::Sitting:
            headPos.y = eye - in01 * (eye - 0.72f * eye);
            pitch = -in01 * 0.1f;
            yaw = float(std::sin(local * 0.6)) * 0.4f * in01;
            break;
        case SimScript::Lying: {
            float k = in01;
            headPos.y = lerp(Vec3{0, eye, 0}, Vec3{0, 0.18f, 0}, k).y;
            headPos.z = 0.6f * k;   // lie down "backwards" from standing
            pitch = k * (kPi * 0.5f - 0.15f);   // face the ceiling
            roll = float(std::sin(local * 0.5)) * 0.15f * k;
            break;
        }
        default: break;
    }
    Quat headRot = normalize(yawRotation(yaw) * fromAxisAngle({1, 0, 0}, pitch) * fromAxisAngle({0, 0, 1}, roll));

    in = {};
    in.nowNs = nowNs;
    in.head = {true, {headPos, headRot}, TrackingSource::Simulated, 1.0f, nowNs};

    // Controllers: relaxed hands in front of the hips, swinging while walking.
    Quat body = yawRotation(yaw);
    float armSwing = (s == SimScript::Walking || s == SimScript::Running) ? float(std::sin(t * (s == SimScript::Running ? 9.0 : 5.5))) * 0.18f : 0.0f;
    float handY = headPos.y - 0.45f * h_ * (s == SimScript::Lying ? 0.0f : 1.0f);
    for (int i = 0; i < 2; ++i) {
        float side = i == 0 ? -1.0f : 1.0f;
        Vec3 offset{side * 0.22f, 0, -0.18f + side * armSwing};
        Vec3 p = headPos + rotate(body, offset);
        p.y = s == SimScript::Lying ? 0.15f : handY;
        Quat r = normalize(body * fromAxisAngle({1, 0, 0}, -0.6f));
        DevicePose d{true, {p, r}, TrackingSource::Simulated, 1.0f, nowNs};
        (i == 0 ? in.leftHand : in.rightHand) = d;
    }
}

}  // namespace kf
