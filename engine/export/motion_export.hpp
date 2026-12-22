// KineForge Motion Studio - writes estimated motion as BVH, CSV or JSON.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <memory>
#include <string>

#include "skeleton/body.hpp"
#include "skeleton/skeleton.hpp"

namespace kf {

class MotionExporter {
public:
    virtual ~MotionExporter() = default;
    virtual void frame(const SkeletonFrame& f, bool ok) = 0;
    // Completes the file. Returns false on any write error.
    virtual bool finish() = 0;
    // format: "bvh", "csv" or "json". Null for an unknown format or an unwritable path.
    static std::unique_ptr<MotionExporter> create(const std::string& format, const std::string& path,
                                                  const BodyProportions& body, double rateHz);
};

}  // namespace kf
