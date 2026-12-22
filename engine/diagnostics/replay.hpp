// KineForge - deterministic input recording and replay (.kfrec).
// The file magic predates the KineForge name and is kept so that old recordings stay readable.
// Records the estimator *inputs*; replaying them through an identically-configured
// estimator reproduces the output frames bit-for-bit.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <cstdio>
#include <string>
#include <type_traits>

#include "estimation/estimator.hpp"

namespace kf {

struct ReplayHeader {
    char magic[8] = {'F', 'B', 'S', 'R', 'E', 'C', '0', '1'};
    uint32_t version = 1;
    uint32_t recordSize = sizeof(EstimatorInput);
    uint32_t jointCount = kJointCount;
    uint32_t reserved = 0;
};
static_assert(std::is_trivially_copyable_v<EstimatorInput>);

class ReplayWriter {
public:
    ~ReplayWriter() { close(); }
    bool open(const std::string& path, size_t maxFrames = 90 * 60 * 10) {
        close();
        if (fopen_s(&f_, path.c_str(), "wb") != 0 || !f_) { f_ = nullptr; return false; }
        ReplayHeader h;
        frames_ = 0; max_ = maxFrames;
        return std::fwrite(&h, sizeof h, 1, f_) == 1;
    }
    bool write(const EstimatorInput& in) {
        if (!f_ || frames_ >= max_) return false;   // bounded size
        ++frames_;
        return std::fwrite(&in, sizeof in, 1, f_) == 1;
    }
    void close() { if (f_) { std::fclose(f_); f_ = nullptr; } }
    bool isOpen() const { return f_ != nullptr; }
    size_t frames() const { return frames_; }
private:
    FILE* f_ = nullptr;
    size_t frames_ = 0, max_ = 0;
};

class ReplayReader {
public:
    ~ReplayReader() { close(); }
    bool open(const std::string& path) {
        close();
        if (fopen_s(&f_, path.c_str(), "rb") != 0 || !f_) { f_ = nullptr; return false; }
        ReplayHeader h, expect;
        if (std::fread(&h, sizeof h, 1, f_) != 1 || std::memcmp(h.magic, expect.magic, 8) != 0 ||
            h.recordSize != sizeof(EstimatorInput) || h.jointCount != uint32_t(kJointCount)) {
            close();
            return false;
        }
        return true;
    }
    bool next(EstimatorInput& in) { return f_ && std::fread(&in, sizeof in, 1, f_) == 1; }
    // Number of complete frames in the file.
    size_t count() {
        if (!f_) return 0;
        const long at = std::ftell(f_);
        std::fseek(f_, 0, SEEK_END);
        const long size = std::ftell(f_);
        std::fseek(f_, at, SEEK_SET);
        return size > long(sizeof(ReplayHeader)) ? size_t(size - long(sizeof(ReplayHeader))) / sizeof(EstimatorInput) : 0;
    }
    void rewind() { if (f_) std::fseek(f_, sizeof(ReplayHeader), SEEK_SET); }
    void close() { if (f_) { std::fclose(f_); f_ = nullptr; } }
    bool isOpen() const { return f_ != nullptr; }
private:
    FILE* f_ = nullptr;
};

}  // namespace kf
