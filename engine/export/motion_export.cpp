// SPDX-License-Identifier: Apache-2.0
#include "export/motion_export.hpp"

#include <cstdio>
#include <vector>

#include "outputs/vmc/vmc.hpp"

namespace kf {

namespace {
class FileExporter : public MotionExporter {
public:
    explicit FileExporter(FILE* f) : f_(f) {}
    ~FileExporter() override { if (f_) std::fclose(f_); }
protected:
    bool close() { const bool ok = !std::ferror(f_); const bool c = std::fclose(f_) == 0; f_ = nullptr; return ok && c; }
    FILE* f_;
};

class CsvExporter final : public FileExporter {
public:
    explicit CsvExporter(FILE* f) : FileExporter(f) {
        std::fprintf(f_, "frame,time_s,pose,joint,valid,source,confidence,px,py,pz,qw,qx,qy,qz\n");
    }
    void frame(const SkeletonFrame& f, bool ok) override {
        if (!n_) t0_ = f.timestampNs;
        for (int j = 0; j < kJointCount; ++j) {
            const auto& s = f.joints[j];
            std::fprintf(f_, "%llu,%.6f,%s,%s,%d,%s,%.4f,%.6f,%.6f,%.6f,%.6f,%.6f,%.6f,%.6f\n", (unsigned long long)n_,
                         double(f.timestampNs - t0_) * 1e-9, poseName(f.pose).data(), kJointNames[j].data(), ok && s.valid ? 1 : 0,
                         sourceName(s.source).data(), s.confidence, s.position.x, s.position.y, s.position.z,
                         s.rotation.w, s.rotation.x, s.rotation.y, s.rotation.z);
        }
        ++n_;
    }
    bool finish() override { return close(); }
private:
    uint64_t n_ = 0, t0_ = 0;
};

class JsonExporter final : public FileExporter {
public:
    JsonExporter(FILE* f, double rate) : FileExporter(f) {
        std::fprintf(f_, "{\"format\":\"kineforge-motion\",\"version\":1,\"rateHz\":%.3f,\"space\":\"right-handed, Y up, -Z forward, meters\",\"rotation\":\"wxyz\",\"joints\":[", rate);
        for (int j = 0; j < kJointCount; ++j) std::fprintf(f_, "%s\"%s\"", j ? "," : "", kJointNames[j].data());
        std::fprintf(f_, "],\"parents\":[");
        for (int j = 0; j < kJointCount; ++j) std::fprintf(f_, "%s%d", j ? "," : "", kParent[j]);
        std::fprintf(f_, "],\"frames\":[");
    }
    void frame(const SkeletonFrame& f, bool ok) override {
        if (!n_) t0_ = f.timestampNs;
        std::fprintf(f_, "%s\n{\"t\":%.6f,\"pose\":\"%s\",\"valid\":%s,\"j\":[", n_ ? "," : "", double(f.timestampNs - t0_) * 1e-9,
                     poseName(f.pose).data(), ok ? "true" : "false");
        for (int j = 0; j < kJointCount; ++j) {
            const auto& s = f.joints[j];
            std::fprintf(f_, "%s[%.5f,%.5f,%.5f,%.6f,%.6f,%.6f,%.6f,%.3f,%d]", j ? "," : "", s.position.x, s.position.y, s.position.z,
                         s.rotation.w, s.rotation.x, s.rotation.y, s.rotation.z, s.confidence, int(s.source));
        }
        std::fprintf(f_, "]}");
        ++n_;
    }
    bool finish() override { std::fprintf(f_, "\n]}\n"); return close(); }
private:
    uint64_t n_ = 0, t0_ = 0;
};

// BVH: T-pose rest skeleton built from the body proportions, rotations as ZXY Euler angles, in
// centimetres (the unit Blender and most retargeting tools expect). BVH is Y up and faces +Z,
// so the canonical frame (facing -Z) is turned by 180 degrees about Y.
class BvhExporter final : public FileExporter {
public:
    BvhExporter(FILE* f, const BodyProportions& b, double rate) : FileExporter(f), body_(b), rate_(rate) {
        rest_[0] = {0, 0, 0};
        rest_[1] = {0, b.chestToHips, 0}; rest_[2] = {0, b.upperChestToChest, 0}; rest_[3] = {0, b.neckToUpperChest, 0};
        rest_[4] = {0, 0.5f * b.eyeToNeckDown, 0};
        for (int i = 0; i < 2; ++i) {
            const float side = i ? 1.0f : -1.0f;
            const int a = i ? 8 : 5, l = i ? 14 : 11;
            rest_[a] = {side * b.shoulderHalfWidth, -0.02f, 0}; rest_[a + 1] = {side * b.upperArm, 0, 0}; rest_[a + 2] = {side * b.forearm, 0, 0};
            rest_[l] = {side * b.hipHalfWidth, 0, 0}; rest_[l + 1] = {0, -b.thigh, 0}; rest_[l + 2] = {0, -b.shin, 0};
        }
    }
    void frame(const SkeletonFrame& f, bool ok) override {
        if (!ok) { if (!motion_.empty()) motion_.push_back(motion_.back()); return; }   // hold through gaps: BVH has no "invalid"
        const auto bones = vmc::toHumanoid(f, body_);
        std::string line;
        char b[96];
        const Vec3 root = turn(bones[0].localPosition) * 100.0f;
        std::snprintf(b, sizeof b, "%.4f %.4f %.4f", root.x, root.y, root.z);
        line = b;
        writeOrder(0, bones, line);
        motion_.push_back(std::move(line));
    }
    bool finish() override {
        const SkeletonFrame none;
        names_ = vmc::toHumanoid(none, body_);
        std::fprintf(f_, "HIERARCHY\n");
        node(0, 0);
        std::fprintf(f_, "MOTION\nFrames: %zu\nFrame Time: %.7f\n", motion_.size(), 1.0 / rate_);
        for (const auto& l : motion_) std::fprintf(f_, "%s\n", l.c_str());
        return close();
    }
private:
    static Vec3 turn(const Vec3& v) { return {-v.x, v.y, -v.z}; }
    static Quat turn(const Quat& q) { return {q.w, -q.x, q.y, -q.z}; }
    static Vec3 eulerZXY(const Quat& q) {   // R = Rz * Rx * Ry, returned as (z, x, y) degrees
        const float m21 = 2 * (q.y * q.z + q.w * q.x);
        const float x = std::asin(std::clamp(m21, -1.0f, 1.0f));
        float y, z;
        if (std::fabs(m21) < 0.99999f) {
            y = std::atan2(-2 * (q.x * q.z - q.w * q.y), 1 - 2 * (q.x * q.x + q.y * q.y));
            z = std::atan2(-2 * (q.x * q.y - q.w * q.z), 1 - 2 * (q.x * q.x + q.z * q.z));
        } else { y = 0; z = std::atan2(2 * (q.x * q.y + q.w * q.z), 1 - 2 * (q.y * q.y + q.z * q.z)); }
        return {z * kRad2Deg, x * kRad2Deg, y * kRad2Deg};
    }
    template <typename Fn>
    void children(int i, const std::array<vmc::BonePose, vmc::kBoneCount>& b, Fn&& fn) {
        for (int c = 0; c < vmc::kBoneCount; ++c) if (b[c].parent == i) fn(c);
    }
    void writeOrder(int i, const std::array<vmc::BonePose, vmc::kBoneCount>& b, std::string& line) {
        const Vec3 e = eulerZXY(turn(b[i].localRotation));
        char s[64];
        std::snprintf(s, sizeof s, " %.4f %.4f %.4f", e.x, e.y, e.z);
        line += s;
        children(i, b, [&](int c) { writeOrder(c, b, line); });
    }
    void node(int i, int depth) {
        const std::string pad(size_t(depth), '\t');
        const Vec3 o = turn(rest_[i]) * 100.0f;
        std::fprintf(f_, "%s%s %s\n%s{\n%s\tOFFSET %.4f %.4f %.4f\n", pad.c_str(), i ? "JOINT" : "ROOT", names_[i].name, pad.c_str(), pad.c_str(), o.x, o.y, o.z);
        std::fprintf(f_, "%s\tCHANNELS %s\n", pad.c_str(), i ? "3 Zrotation Xrotation Yrotation" : "6 Xposition Yposition Zposition Zrotation Xrotation Yrotation");
        bool leaf = true;
        children(i, names_, [&](int c) { leaf = false; node(c, depth + 1); });
        if (leaf) {
            const std::string n = names_[i].name;
            const Vec3 end = n == "Head" ? Vec3{0, 0.12f * body_.height, 0} : n == "LeftHand" ? Vec3{-0.1f * body_.height, 0, 0}
                           : n == "RightHand" ? Vec3{0.1f * body_.height, 0, 0} : Vec3{0, -body_.ankleHeight, -0.6f * body_.footLength};
            const Vec3 t = turn(end) * 100.0f;
            std::fprintf(f_, "%s\tEnd Site\n%s\t{\n%s\t\tOFFSET %.4f %.4f %.4f\n%s\t}\n", pad.c_str(), pad.c_str(), pad.c_str(), t.x, t.y, t.z, pad.c_str());
        }
        std::fprintf(f_, "%s}\n", pad.c_str());
    }
    BodyProportions body_;
    double rate_;
    std::array<Vec3, vmc::kBoneCount> rest_{};
    std::array<vmc::BonePose, vmc::kBoneCount> names_{};
    std::vector<std::string> motion_;
};
}  // namespace

std::unique_ptr<MotionExporter> MotionExporter::create(const std::string& format, const std::string& path, const BodyProportions& body, double rateHz) {
    if (format != "bvh" && format != "csv" && format != "json") return nullptr;
    FILE* f = nullptr;
    if (fopen_s(&f, path.c_str(), "wb") != 0 || !f) return nullptr;
    if (format == "bvh") return std::make_unique<BvhExporter>(f, body, rateHz);
    if (format == "csv") return std::make_unique<CsvExporter>(f);
    return std::make_unique<JsonExporter>(f, rateHz);
}

}  // namespace kf
