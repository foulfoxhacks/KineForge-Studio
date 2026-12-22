// SPDX-License-Identifier: Apache-2.0
#include "outputs/vrchat-osc/vrchat_osc.hpp"

namespace kf::vrchat {

Vec3 unityEulerZXY(const Quat& qIn) {
    Quat q = normalize(qIn);
    const float w = q.w, x = q.x, y = q.y, z = q.z;
    // Rotation matrix elements for R = Ry * Rx * Rz.
    float m02 = 2 * (x * z + w * y);
    float m22 = 1 - 2 * (x * x + y * y);
    float m10 = 2 * (x * y + w * z);
    float m11 = 1 - 2 * (x * x + z * z);
    float m12 = 2 * (y * z - w * x);
    float sx = std::clamp(-m12, -1.0f, 1.0f);
    float ex = std::asin(sx), ey, ez;
    if (std::fabs(sx) < 0.9999f) {
        ey = std::atan2(m02, m22);
        ez = std::atan2(m10, m11);
    } else {
        // Gimbal lock (pitch = +-90): fold roll into yaw, as Unity does.
        float m00 = 1 - 2 * (y * y + z * z);
        float m20 = 2 * (x * z - w * y);
        ey = std::atan2(-m20, m00);
        ez = 0;
    }
    return {ex * kRad2Deg, ey * kRad2Deg, ez * kRad2Deg};
}

Quat unityQuatFromEuler(const Vec3& e) {
    Quat qx = fromAxisAngle({1, 0, 0}, e.x * kDeg2Rad);
    Quat qy = fromAxisAngle({0, 1, 0}, e.y * kDeg2Rad);
    Quat qz = fromAxisAngle({0, 0, 1}, e.z * kDeg2Rad);
    return normalize(qy * qx * qz);
}

}  // namespace kf::vrchat
