// SPDX-License-Identifier: Apache-2.0
#include "calibration/calibration.hpp"

#include <cstdio>

namespace kf {

void StandingCalibrator::addSample(const Vec3& p, const Quat& q, float floorY) {
    float y = p.y - floorY;
    sumY_ += y; ++n_;
    minY_ = std::min(minY_, y); maxY_ = std::max(maxY_, y);
    Vec3 f = rotate(q, {0, 0, -1});
    sumYaw_ += normalize(Vec3{f.x, 0, f.z});
}

CalibrationResult StandingCalibrator::finish(BodyProportions& body, float* forwardYaw) const {
    if (n_ < 45) return {false, "Not enough samples - hold still for about one second."};
    if (maxY_ - minY_ > 0.03f) return {false, "Too much head movement - stand still and look straight ahead."};
    float eye = sumY_ / n_;
    float h = eye / 0.936f;
    if (h < 1.0f || h > 2.4f) {
        char buf[160];
        std::snprintf(buf, sizeof buf, "Measured height %.2f m is outside 1.00-2.40 m - check floor calibration first.", h);
        return {false, buf};
    }
    body.deriveFromHeight(h);
    body.heightSource = HeightSource::Measured;
    if (forwardYaw) *forwardYaw = std::atan2(-sumYaw_.x, -sumYaw_.z);
    char buf[96];
    std::snprintf(buf, sizeof buf, "Height measured: %.2f m (eye height %.2f m).", h, eye);
    return {true, buf};
}

CalibrationResult calibrateFloor(const Vec3& c, float radius, float* floorOffset) {
    float f = c.y - radius;
    if (std::fabs(f) > 0.5f) return {false, "Controller is more than 50 cm from the runtime floor - place it on the floor."};
    *floorOffset = f;
    char buf[80];
    std::snprintf(buf, sizeof buf, "Floor offset set to %+.3f m.", f);
    return {true, buf};
}

CalibrationResult calibrateArmSpan(const Vec3& l, const Vec3& r, BodyProportions& body) {
    float span = distance(l, r);
    float nominal = 2 * (body.shoulderHalfWidth / body.shoulderScale + (0.186f + 0.146f) * body.height + 0.06f);
    if (span < 1.0f || span > 2.6f) return {false, "Arm span out of range - hold both arms straight out to the sides."};
    float scale = std::clamp(span / nominal, 0.8f, 1.25f);
    body.armScale = scale;
    body.deriveFromHeight(body.height);
    char buf[96];
    std::snprintf(buf, sizeof buf, "Arm span %.2f m -> arm scale %.2f.", span, scale);
    return {true, buf};
}

CalibrationResult validateBody(const BodyProportions& b) {
    if (b.height < 1.0f || b.height > 2.4f) return {false, "Height must be between 1.00 and 2.40 m."};
    for (float s : {b.armScale, b.legScale, b.torsoScale, b.shoulderScale, b.hipScale})
        if (s < 0.7f || s > 1.3f) return {false, "Proportion multipliers must be between 0.70 and 1.30."};
    if (!b.isCalibrated()) return {true, "Using the reference body (1.70 m). Enter or measure your height for accurate tracking."};
    return {true, "Body proportions valid."};
}

// --- Horn (1987) absolute orientation via 4x4 symmetric eigenproblem (Jacobi).
namespace {
void jacobiEigen4(double a[4][4], double v[4][4], double d[4]) {
    for (int i = 0; i < 4; ++i) { for (int j = 0; j < 4; ++j) v[i][j] = i == j; d[i] = a[i][i]; }
    for (int sweep = 0; sweep < 64; ++sweep) {
        double off = 0;
        for (int p = 0; p < 4; ++p) for (int q = p + 1; q < 4; ++q) off += a[p][q] * a[p][q];
        if (off < 1e-20) break;
        for (int p = 0; p < 4; ++p) for (int q = p + 1; q < 4; ++q) {
            if (std::fabs(a[p][q]) < 1e-30) continue;
            double theta = (a[q][q] - a[p][p]) / (2 * a[p][q]);
            double t = (theta >= 0 ? 1 : -1) / (std::fabs(theta) + std::sqrt(theta * theta + 1));
            double c = 1 / std::sqrt(t * t + 1), s = t * c;
            for (int k = 0; k < 4; ++k) {
                double akp = a[k][p], akq = a[k][q];
                a[k][p] = c * akp - s * akq; a[k][q] = s * akp + c * akq;
            }
            for (int k = 0; k < 4; ++k) {
                double apk = a[p][k], aqk = a[q][k];
                a[p][k] = c * apk - s * aqk; a[q][k] = s * apk + c * aqk;
            }
            for (int k = 0; k < 4; ++k) {
                double vkp = v[k][p], vkq = v[k][q];
                v[k][p] = c * vkp - s * vkq; v[k][q] = s * vkp + c * vkq;
            }
        }
    }
    for (int i = 0; i < 4; ++i) d[i] = a[i][i];
}
}  // namespace

RigidAlignment alignPointSets(std::span<const Vec3> src, std::span<const Vec3> dst, bool withScale) {
    RigidAlignment r;
    const size_t n = std::min(src.size(), dst.size());
    if (n < 3) return r;
    Vec3 cs, cd;
    for (size_t i = 0; i < n; ++i) { cs += src[i]; cd += dst[i]; }
    cs = cs / float(n); cd = cd / float(n);
    double S[3][3] = {};
    double ss = 0, sd = 0;
    for (size_t i = 0; i < n; ++i) {
        Vec3 a = src[i] - cs, b = dst[i] - cd;
        for (int x = 0; x < 3; ++x) for (int y = 0; y < 3; ++y) S[x][y] += double(a[x]) * b[y];
        ss += lengthSq(a); sd += lengthSq(b);
    }
    if (ss < 1e-12) return r;
    double N[4][4] = {
        {S[0][0] + S[1][1] + S[2][2], S[1][2] - S[2][1], S[2][0] - S[0][2], S[0][1] - S[1][0]},
        {S[1][2] - S[2][1], S[0][0] - S[1][1] - S[2][2], S[0][1] + S[1][0], S[2][0] + S[0][2]},
        {S[2][0] - S[0][2], S[0][1] + S[1][0], -S[0][0] + S[1][1] - S[2][2], S[1][2] + S[2][1]},
        {S[0][1] - S[1][0], S[2][0] + S[0][2], S[1][2] + S[2][1], -S[0][0] - S[1][1] + S[2][2]}};
    double V[4][4], D[4];
    jacobiEigen4(N, V, D);
    int best = 0;
    for (int i = 1; i < 4; ++i) if (D[i] > D[best]) best = i;
    r.rotation = normalize(Quat{float(V[0][best]), float(V[1][best]), float(V[2][best]), float(V[3][best])});
    r.scale = withScale ? float(std::sqrt(sd / ss)) : 1.0f;
    r.translation = cd - rotate(r.rotation, cs * r.scale);
    double err = 0;
    for (size_t i = 0; i < n; ++i) err += lengthSq(r.apply(src[i]) - dst[i]);
    r.rmsError = float(std::sqrt(err / n));
    r.ok = true;
    return r;
}

}  // namespace kf
