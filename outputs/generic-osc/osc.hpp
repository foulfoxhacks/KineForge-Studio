// KineForge - minimal, allocation-bounded OSC 1.0 encoder/decoder.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <cstdint>
#include <cstring>
#include <functional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace kf::osc {

// Writes into a caller-owned buffer; never allocates.
class Writer {
public:
    Writer(uint8_t* buf, size_t cap) : buf_(buf), cap_(cap) {}
    bool message(std::string_view address, std::span<const float> floats);
    bool messageInt(std::string_view address, int32_t value);
    bool messageString(std::string_view address, std::string_view value);
    // One string argument followed by floats (",sfff...").
    bool messageNamed(std::string_view address, std::string_view name, std::span<const float> floats);
    // Bundles: beginBundle(), then messages wrapped by beginElement/endElement.
    bool beginBundle(uint64_t timetag = 1);
    size_t beginElement();
    bool endElement(size_t sizePos);
    size_t size() const { return len_; }
    const uint8_t* data() const { return buf_; }
    void clear() { len_ = 0; }
    bool overflowed() const { return overflow_; }
private:
    bool put(const void* p, size_t n);
    bool putPaddedString(std::string_view s);
    bool putBE32(uint32_t v);
    uint8_t* buf_;
    size_t cap_;
    size_t len_ = 0;
    bool overflow_ = false;
};

struct Message {
    std::string address;
    std::string typeTags;
    std::vector<float> floats;      // f (and i converted)
    std::vector<std::string> strings;
    uint64_t timetag = 1;           // NTP time of the enclosing bundle; 1 = "immediately"
};

// Parses a packet (message or nested bundle). Returns false on malformed input.
bool parse(std::span<const uint8_t> packet, const std::function<void(const Message&)>& onMessage, int depth = 0, uint64_t timetag = 1);

// NTP timetag -> nanoseconds (sender clock).
inline uint64_t timetagToNs(uint64_t tt) {
    return (tt >> 32) * 1'000'000'000ull + (((tt & 0xFFFFFFFFull) * 1'000'000'000ull) >> 32);
}
inline uint64_t nsToTimetag(uint64_t ns) {
    return ((ns / 1'000'000'000ull) << 32) | (((ns % 1'000'000'000ull) << 32) / 1'000'000'000ull);
}

}  // namespace kf::osc
