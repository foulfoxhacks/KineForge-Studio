// KineForge - VMC (Virtual Motion Capture) protocol sender: https://protocol.vmc.info/english
// Sends /VMC/Ext/OK, /VMC/Ext/T, /VMC/Ext/Root/Pos and /VMC/Ext/Bone/Pos with Unity humanoid
// bone names. Rotations are local, relative to a T-pose whose bones have no rotation of their own.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <array>
#include <functional>

#include "outputs/generic-osc/osc.hpp"
#include "skeleton/body.hpp"
#include "skeleton/skeleton.hpp"

namespace kf::vmc {

struct BonePose {
    const char* name;      // UnityEngine.HumanBodyBones name
    int parent;            // index into the array, -1 = root
    Vec3 localPosition;    // meters, canonical frame
    Quat localRotation;    // canonical frame
};
constexpr int kBoneCount = 17;

// Converts a skeleton into parent-relative humanoid bones.
std::array<BonePose, kBoneCount> toHumanoid(const SkeletonFrame& f, const BodyProportions& body);

// Encodes one frame as a single OSC bundle per packet. Returns the number of messages.
int encodeFrame(const SkeletonFrame& f, const BodyProportions& body, float seconds, bool tracking,
                const std::function<void(const uint8_t*, size_t)>& emit);

}  // namespace kf::vmc
