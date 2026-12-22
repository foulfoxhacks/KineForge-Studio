// KineForge - fixed-size 3D mathematics.
// Canonical frame: right-handed, Y-up, X-right, Z-backward, meters.
// Quaternions are (w, x, y, z), unit length, Hamilton convention.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <algorithm>
#include <cmath>
#include <cstdint>

namespace kf {

constexpr float kPi = 3.14159265358979323846f;
constexpr float kDeg2Rad = kPi / 180.0f;
constexpr float kRad2Deg = 180.0f / kPi;

struct Vec3 {
    float x = 0, y = 0, z = 0;
    constexpr Vec3() = default;
    constexpr Vec3(float x_, float y_, float z_) : x(x_), y(y_), z(z_) {}
    constexpr Vec3 operator+(const Vec3& o) const { return {x + o.x, y + o.y, z + o.z}; }
    constexpr Vec3 operator-(const Vec3& o) const { return {x - o.x, y - o.y, z - o.z}; }
    constexpr Vec3 operator-() const { return {-x, -y, -z}; }
    constexpr Vec3 operator*(float s) const { return {x * s, y * s, z * s}; }
    constexpr Vec3 operator/(float s) const { return {x / s, y / s, z / s}; }
    Vec3& operator+=(const Vec3& o) { x += o.x; y += o.y; z += o.z; return *this; }
    Vec3& operator-=(const Vec3& o) { x -= o.x; y -= o.y; z -= o.z; return *this; }
    Vec3& operator*=(float s) { x *= s; y *= s; z *= s; return *this; }
    constexpr float operator[](int i) const { return i == 0 ? x : (i == 1 ? y : z); }
};
inline constexpr Vec3 operator*(float s, const Vec3& v) { return v * s; }
inline constexpr float dot(const Vec3& a, const Vec3& b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
inline constexpr Vec3 cross(const Vec3& a, const Vec3& b) {
    return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x};
}
inline float length(const Vec3& v) { return std::sqrt(dot(v, v)); }
inline float lengthSq(const Vec3& v) { return dot(v, v); }
inline float distance(const Vec3& a, const Vec3& b) { return length(a - b); }
inline Vec3 normalize(const Vec3& v, const Vec3& fallback = {0, 0, -1}) {
    float l = length(v);
    return l > 1e-8f ? v / l : fallback;
}
inline Vec3 lerp(const Vec3& a, const Vec3& b, float t) { return a + (b - a) * t; }
inline Vec3 projectOnPlane(const Vec3& v, const Vec3& n) { return v - n * dot(v, n); }
inline bool isFinite(const Vec3& v) { return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z); }

struct Quat {
    float w = 1, x = 0, y = 0, z = 0;
    constexpr Quat() = default;
    constexpr Quat(float w_, float x_, float y_, float z_) : w(w_), x(x_), y(y_), z(z_) {}
    static constexpr Quat identity() { return {}; }
};

inline constexpr Quat operator*(const Quat& a, const Quat& b) {
    return {a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z,
            a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
            a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
            a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w};
}
inline constexpr Quat conjugate(const Quat& q) { return {q.w, -q.x, -q.y, -q.z}; }
inline float qdot(const Quat& a, const Quat& b) { return a.w * b.w + a.x * b.x + a.y * b.y + a.z * b.z; }
inline float qlength(const Quat& q) { return std::sqrt(qdot(q, q)); }
inline Quat normalize(const Quat& q) {
    float l = qlength(q);
    if (!(l > 1e-8f) || !std::isfinite(l)) return Quat::identity();
    return {q.w / l, q.x / l, q.y / l, q.z / l};
}
inline Quat inverse(const Quat& q) { return conjugate(normalize(q)); }
inline bool isFinite(const Quat& q) {
    return std::isfinite(q.w) && std::isfinite(q.x) && std::isfinite(q.y) && std::isfinite(q.z);
}

inline Vec3 rotate(const Quat& q, const Vec3& v) {
    // v' = v + 2w(u x v) + 2 u x (u x v)
    Vec3 u{q.x, q.y, q.z};
    Vec3 t = cross(u, v) * 2.0f;
    return v + t * q.w + cross(u, t);
}

inline Quat fromAxisAngle(const Vec3& axis, float radians) {
    Vec3 a = normalize(axis, {0, 1, 0});
    float s = std::sin(radians * 0.5f);
    return {std::cos(radians * 0.5f), a.x * s, a.y * s, a.z * s};
}

// Shortest rotation mapping unit vector `from` onto unit vector `to`.
inline Quat fromTo(const Vec3& fromV, const Vec3& toV) {
    Vec3 f = normalize(fromV), t = normalize(toV);
    float d = dot(f, t);
    if (d >= 1.0f - 1e-6f) return Quat::identity();
    if (d <= -1.0f + 1e-6f) {
        Vec3 axis = cross({1, 0, 0}, f);
        if (lengthSq(axis) < 1e-6f) axis = cross({0, 1, 0}, f);
        return fromAxisAngle(axis, kPi);
    }
    Vec3 c = cross(f, t);
    return normalize(Quat{1.0f + d, c.x, c.y, c.z});
}

// Rotation whose local -Z points along `forward` and local +Y is as close as possible to `up`.
inline Quat lookRotation(const Vec3& forward, const Vec3& up = {0, 1, 0}) {
    Vec3 f = normalize(forward);
    Vec3 back = -f;                                // local +Z
    Vec3 right = cross(up, back);                  // local +X
    if (lengthSq(right) < 1e-8f) right = cross(Vec3{0, 0, 1}, back);
    right = normalize(right);
    Vec3 u = cross(back, right);                   // local +Y
    // Rotation matrix columns: right, u, back
    float m00 = right.x, m01 = u.x, m02 = back.x;
    float m10 = right.y, m11 = u.y, m12 = back.y;
    float m20 = right.z, m21 = u.z, m22 = back.z;
    float tr = m00 + m11 + m22;
    Quat q;
    if (tr > 0) {
        float s = std::sqrt(tr + 1.0f) * 2.0f;
        q = {0.25f * s, (m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s};
    } else if (m00 > m11 && m00 > m22) {
        float s = std::sqrt(1.0f + m00 - m11 - m22) * 2.0f;
        q = {(m21 - m12) / s, 0.25f * s, (m01 + m10) / s, (m02 + m20) / s};
    } else if (m11 > m22) {
        float s = std::sqrt(1.0f + m11 - m00 - m22) * 2.0f;
        q = {(m02 - m20) / s, (m01 + m10) / s, 0.25f * s, (m12 + m21) / s};
    } else {
        float s = std::sqrt(1.0f + m22 - m00 - m11) * 2.0f;
        q = {(m10 - m01) / s, (m02 + m20) / s, (m12 + m21) / s, 0.25f * s};
    }
    return normalize(q);
}

inline Quat slerp(const Quat& a, Quat b, float t) {
    float d = qdot(a, b);
    if (d < 0) { b = {-b.w, -b.x, -b.y, -b.z}; d = -d; }  // hemisphere continuity
    if (d > 0.9995f) {
        return normalize(Quat{a.w + (b.w - a.w) * t, a.x + (b.x - a.x) * t,
                              a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t});
    }
    float th = std::acos(std::clamp(d, -1.0f, 1.0f));
    float s = std::sin(th);
    float wa = std::sin((1 - t) * th) / s, wb = std::sin(t * th) / s;
    return normalize(Quat{a.w * wa + b.w * wb, a.x * wa + b.x * wb, a.y * wa + b.y * wb, a.z * wa + b.z * wb});
}

// Ensure q is on the same hemisphere as ref (sign continuity for streams).
inline Quat alignHemisphere(const Quat& q, const Quat& ref) {
    return qdot(q, ref) < 0 ? Quat{-q.w, -q.x, -q.y, -q.z} : q;
}

inline float angleBetween(const Quat& a, const Quat& b) {
    float d = std::fabs(qdot(normalize(a), normalize(b)));
    return 2.0f * std::acos(std::clamp(d, 0.0f, 1.0f));
}

// Heading (rotation about +Y only) of a rotation: yaw extracted from its forward (-Z) vector.
inline float yawOf(const Quat& q) {
    Vec3 f = rotate(q, {0, 0, -1});
    return std::atan2(-f.x, -f.z);
}
inline Quat yawRotation(float yaw) { return fromAxisAngle({0, 1, 0}, yaw); }

struct Transform {
    Vec3 position;
    Quat rotation;
    Transform operator*(const Transform& child) const {
        return {position + rotate(rotation, child.position), normalize(rotation * child.rotation)};
    }
    Vec3 apply(const Vec3& p) const { return position + rotate(rotation, p); }
    Transform inverse() const {
        Quat inv = conjugate(rotation);
        return {rotate(inv, -position), inv};
    }
};

inline float clamp01(float v) { return std::clamp(v, 0.0f, 1.0f); }
inline float smoothstep(float a, float b, float v) {
    float t = clamp01((v - a) / (b - a));
    return t * t * (3 - 2 * t);
}
inline float wrapAngle(float a) {
    while (a > kPi) a -= 2 * kPi;
    while (a < -kPi) a += 2 * kPi;
    return a;
}

}  // namespace kf
