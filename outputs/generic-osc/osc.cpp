// SPDX-License-Identifier: Apache-2.0
#include "osc.hpp"

namespace kf::osc {

bool Writer::put(const void* p, size_t n) {
    if (overflow_ || len_ + n > cap_) { overflow_ = true; return false; }
    std::memcpy(buf_ + len_, p, n);
    len_ += n;
    return true;
}
bool Writer::putBE32(uint32_t v) {
    uint8_t b[4] = {uint8_t(v >> 24), uint8_t(v >> 16), uint8_t(v >> 8), uint8_t(v)};
    return put(b, 4);
}
bool Writer::putPaddedString(std::string_view s) {
    static const uint8_t zeros[4] = {};
    if (!put(s.data(), s.size())) return false;
    size_t pad = 4 - (s.size() % 4);   // always at least one terminating NUL
    return put(zeros, pad);
}
bool Writer::message(std::string_view address, std::span<const float> floats) {
    char tags[32];
    if (floats.size() > sizeof(tags) - 2) return false;
    tags[0] = ',';
    for (size_t i = 0; i < floats.size(); ++i) tags[i + 1] = 'f';
    if (!putPaddedString(address) || !putPaddedString({tags, floats.size() + 1})) return false;
    for (float f : floats) {
        uint32_t u; std::memcpy(&u, &f, 4);
        if (!putBE32(u)) return false;
    }
    return true;
}
bool Writer::messageInt(std::string_view address, int32_t v) {
    return putPaddedString(address) && putPaddedString(",i") && putBE32(static_cast<uint32_t>(v));
}
bool Writer::messageString(std::string_view address, std::string_view v) {
    return putPaddedString(address) && putPaddedString(",s") && putPaddedString(v);
}
bool Writer::messageNamed(std::string_view address, std::string_view name, std::span<const float> floats) {
    char tags[32];
    if (floats.size() > sizeof(tags) - 3) return false;
    tags[0] = ','; tags[1] = 's';
    for (size_t i = 0; i < floats.size(); ++i) tags[i + 2] = 'f';
    if (!putPaddedString(address) || !putPaddedString({tags, floats.size() + 2}) || !putPaddedString(name)) return false;
    for (float f : floats) {
        uint32_t u; std::memcpy(&u, &f, 4);
        if (!putBE32(u)) return false;
    }
    return true;
}
bool Writer::beginBundle(uint64_t tt) {
    return putPaddedString("#bundle") && putBE32(uint32_t(tt >> 32)) && putBE32(uint32_t(tt));
}
size_t Writer::beginElement() {
    size_t pos = len_;
    putBE32(0);
    return pos;
}
bool Writer::endElement(size_t pos) {
    if (overflow_) return false;
    uint32_t n = static_cast<uint32_t>(len_ - pos - 4);
    buf_[pos] = uint8_t(n >> 24); buf_[pos + 1] = uint8_t(n >> 16);
    buf_[pos + 2] = uint8_t(n >> 8); buf_[pos + 3] = uint8_t(n);
    return true;
}

namespace {
bool readString(std::span<const uint8_t> p, size_t& off, std::string& out) {
    size_t start = off;
    while (off < p.size() && p[off] != 0) ++off;
    if (off >= p.size()) return false;
    out.assign(reinterpret_cast<const char*>(p.data() + start), off - start);
    off = (off + 4) & ~size_t(3);
    return off <= p.size();
}
uint32_t be32(const uint8_t* b) { return (uint32_t(b[0]) << 24) | (uint32_t(b[1]) << 16) | (uint32_t(b[2]) << 8) | b[3]; }
}  // namespace

bool parse(std::span<const uint8_t> p, const std::function<void(const Message&)>& cb, int depth, uint64_t timetag) {
    if (p.size() < 4 || depth > 4) return false;
    if (p.size() >= 16 && std::memcmp(p.data(), "#bundle", 8) == 0) {
        size_t off = 16;
        timetag = (uint64_t(be32(p.data() + 8)) << 32) | be32(p.data() + 12);
        while (off + 4 <= p.size()) {
            uint32_t n = be32(p.data() + off); off += 4;
            if (n > p.size() - off) return false;
            if (!parse(p.subspan(off, n), cb, depth + 1, timetag)) return false;
            off += n;
        }
        return true;
    }
    Message m;
    m.timetag = timetag;
    size_t off = 0;
    if (!readString(p, off, m.address) || m.address.empty() || m.address[0] != '/') return false;
    if (off >= p.size()) { cb(m); return true; }
    if (!readString(p, off, m.typeTags) || m.typeTags.empty() || m.typeTags[0] != ',') return false;
    for (size_t i = 1; i < m.typeTags.size(); ++i) {
        char t = m.typeTags[i];
        if (t == 'f' || t == 'i') {
            if (off + 4 > p.size()) return false;
            uint32_t u = be32(p.data() + off); off += 4;
            float f;
            if (t == 'f') std::memcpy(&f, &u, 4); else f = float(int32_t(u));
            m.floats.push_back(f);
        } else if (t == 's') {
            std::string s;
            if (!readString(p, off, s)) return false;
            m.strings.push_back(std::move(s));
        } else if (t == 'T' || t == 'F' || t == 'N') {
            m.floats.push_back(t == 'T' ? 1.0f : 0.0f);
        } else {
            return false;   // unsupported type: reject rather than mis-parse
        }
    }
    cb(m);
    return true;
}

}  // namespace kf::osc
