// SPDX-License-Identifier: Apache-2.0
#include "estimation/estimator.hpp"

#include "inverse-kinematics/ik.hpp"

namespace kf {

namespace {
constexpr Vec3 kUp{0, 1, 0};
Vec3 flat(const Vec3& v) { return {v.x, 0, v.z}; }

// Robust heading of a head pose that stays defined when looking straight up/down.
float headHeading(const Quat& q) {
    Vec3 f = rotate(q, {0, 0, -1});
    Vec3 u = rotate(q, {0, 1, 0});
    Vec3 h = flat(f) - flat(u) * f.y;
    if (lengthSq(h) < 1e-8f) return 0;
    return std::atan2(-h.x, -h.z);
}
Vec3 headingVec(float yaw) { return {-std::sin(yaw), 0, -std::cos(yaw)}; }

float baseConfidence(Joint j) {
    switch (j) {
        case Joint::Neck: return 0.85f;
        case Joint::UpperChest: case Joint::Chest: return 0.7f;
        case Joint::Hips: return 0.6f;
        case Joint::LeftShoulder: case Joint::RightShoulder: return 0.65f;
        case Joint::LeftElbow: case Joint::RightElbow: return 0.55f;
        case Joint::LeftKnee: case Joint::RightKnee: return 0.4f;
        default: return 0.45f;
    }
}
}  // namespace

void Estimator::configure(const EstimatorConfig& c, const BodyProportions& b, const ClassifierConfig& cc) {
    cfg_ = c;
    body_ = b;
    if (body_.eyeHeight <= 0) body_.deriveFromHeight(body_.height);
    classifier_.configure(cc);
}

void Estimator::reset() {
    haveHead_ = false; yawInit_ = false; feetInit_ = false; havePrev_ = false;
    lastNs_ = 0; lastHeadNs_ = 0; headVel_ = {}; speedSmoothed_ = 0; stillTime_ = 0;
    layoutBlend_ = 1; prevLayout_ = BodyPose::Standing;
    classifier_.reset();
    for (auto& f : posFilter_) f.reset();
    for (auto& f : rotFilter_) f.reset();
    lastSource_.fill(TrackingSource::None);
    for (auto& r : recovery_) r.reset();
    rotWeight_.fill(0);
    for (auto& c : footContact_) c.reset();
    for (auto& c : contact_) c = {};
    anatomy_ = {}; stages_ = {}; kneeInit_ = false;
}

void Estimator::computeFeatures(const EstimatorInput& in, float dt) {
    const Quat& q = lastHead_.rotation;
    feat_.headForward = rotate(q, {0, 0, -1});
    feat_.headUp = rotate(q, {0, 1, 0});
    feat_.headRight = rotate(q, {1, 0, 0});
    feat_.headHeightRatio = (lastHead_.position.y - floorY()) / std::max(0.5f, body_.eyeHeight);
    feat_.headPitchDeg = std::asin(std::clamp(feat_.headForward.y, -1.0f, 1.0f)) * kRad2Deg;
    feat_.headRollDeg = std::asin(std::clamp(feat_.headRight.y, -1.0f, 1.0f)) * kRad2Deg;
    float hs = length(flat(headVel_));
    speedSmoothed_ += (hs - speedSmoothed_) * clamp01(dt * 5);
    feat_.horizontalSpeed = speedSmoothed_;
    feat_.verticalSpeed = headVel_.y;
    if (length(headVel_) < 0.10f) stillTime_ += dt; else stillTime_ = 0;
    feat_.stillSeconds = stillTime_;
    auto h = [&](Joint j) { return in.fused[idx(j)].hasPosition ? in.fused[idx(j)].position.y - floorY() : -1.0f; };
    feat_.hipHeight = h(Joint::Hips);
    feat_.leftKneeHeight = h(Joint::LeftKnee);
    feat_.rightKneeHeight = h(Joint::RightKnee);
}

void Estimator::solveSpine(std::array<Vec3, kJointCount>& p, const Vec3& neck, const Vec3& hips, const Vec3& bendDir) {
    Vec3 chain[4];
    const float lens[3] = {body_.chestToHips, body_.upperChestToChest, body_.neckToUpperChest};
    // Initial guess: gentle curve toward bendDir so FABRIK converges to a natural arch.
    Vec3 b = normalize(bendDir, {0, 0, 1}) * 0.03f;
    chain[0] = hips;
    chain[1] = lerp(hips, neck, 0.48f) + b;
    chain[2] = lerp(hips, neck, 0.76f) + b;
    chain[3] = neck;
    solveFabrik(std::span<Vec3>(chain, 4), std::span<const float>(lens, 3), neck);
    p[idx(Joint::Hips)] = chain[0];
    p[idx(Joint::Chest)] = chain[1];
    p[idx(Joint::UpperChest)] = chain[2];
    p[idx(Joint::Neck)] = chain[3];
}

void Estimator::layoutStanding(const Transform& head, float dt, std::array<Vec3, kJointCount>& p) {
    const Vec3 fwd = headingVec(bodyYaw_);
    const Vec3 right = cross(fwd, kUp);
    const Vec3 neck = head.apply({0, -body_.eyeToNeckDown, body_.eyeToNeckBack});

    // Crouch depth drives forward torso lean; looking down adds a little more.
    float crouch = clamp01((body_.eyeHeight - (head.position.y - floorY())) / (0.45f * body_.height));
    float lookDown = std::max(0.0f, -feat_.headPitchDeg) * kDeg2Rad;
    float lean = std::clamp(crouch * 0.75f + lookDown * 0.30f, 0.0f, 1.1f);
    Vec3 spineDir = normalize(-kUp * std::cos(lean) - fwd * std::sin(lean) * 1.0f);
    Vec3 hips = neck + spineDir * body_.spineLength() * 0.97f;

    // Feet: planted contacts with a simple procedural gait.
    const float legScale = body_.legLength() / 0.83f;
    Vec3 vel = flat(headVel_);
    float speed = length(vel);
    for (int i = 0; i < 2; ++i) {
        float side = i == 0 ? -1.0f : 1.0f;   // 0 = left
        Vec3 neutral = flat(hips) + right * (side * body_.hipHalfWidth * 1.1f) + fwd * 0.03f + vel * 0.10f;
        neutral.y = floorY();
        Foot& f = feet_[i];
        if (!feetInit_) { f.planted = neutral; f.yaw = bodyYaw_; f.stepping = false; f.t = 1; }
        f.from.y = f.to.y = floorY();
    }
    feetInit_ = true;

    // Hip counterbalance: keep hips over the support polygon when the neck pitches ahead.
    Vec3 support = (feet_[0].planted + feet_[1].planted) * 0.5f;
    float ahead = dot(flat(neck) - flat(support), fwd);
    if (ahead > 0) hips -= fwd * (ahead * cfg_.leanCounterbalance * 0.5f);

    // Clamp hips: never lower than a deep squat, never so high the legs over-extend into the floor.
    float maxHipY = floorY() + body_.legLength();
    float minHipY = floorY() + body_.ankleHeight + 0.18f * body_.height;
    if (hips.y < minHipY) hips.y = minHipY;
    (void)maxHipY;  // above max reach the feet simply leave the floor (jumping) - handled by IK
    solveSpine(p, neck, hips, -fwd);
    hips = p[idx(Joint::Hips)];

    float duration = std::clamp(cfg_.stepDuration * (1.0f - std::min(speed, 3.0f) * 0.15f), 0.14f, cfg_.stepDuration);
    float threshold = cfg_.stepThreshold * legScale * (speed > 1.0f ? 0.6f : 1.0f);
    int worst = -1; float worstErr = 0;
    for (int i = 0; i < 2; ++i) {
        float side = i == 0 ? -1.0f : 1.0f;
        Vec3 neutral = flat(hips) + right * (side * body_.hipHalfWidth * 1.1f) + fwd * 0.03f + vel * 0.10f;
        neutral.y = floorY();
        Foot& f = feet_[i];
        if (f.stepping) {
            f.t += dt / duration;
            f.to = neutral + vel * (duration * 0.5f);
            f.to.y = floorY();
            if (f.t >= 1) { f.t = 1; f.stepping = false; f.planted = f.to; }
            else {
                float s = smoothstep(0, 1, f.t);
                f.planted = lerp(f.from, f.to, s);
                f.planted.y = floorY() + cfg_.stepHeight * std::sin(kPi * f.t);
            }
            float dy = wrapAngle(bodyYaw_ - f.yaw);
            f.yaw += dy * clamp01(dt / std::max(0.05f, duration * (1 - f.t) + 0.02f));
        } else {
            float err = distance(f.planted, neutral);
            float yawErr = std::fabs(wrapAngle(bodyYaw_ - f.yaw));
            if (yawErr > 40 * kDeg2Rad) err = std::max(err, threshold * 1.01f);
            if (err > threshold && err > worstErr) { worst = i; worstErr = err; }
        }
    }
    bool otherStepping = feet_[0].stepping || feet_[1].stepping;
    if (worst >= 0 && !otherStepping) {
        Foot& f = feet_[worst];
        f.stepping = true; f.t = 0; f.from = f.planted;
    }

    for (int i = 0; i < 2; ++i) {
        const Foot& f = feet_[i];
        Vec3 fdir = headingVec(f.yaw);
        Vec3 ankle = f.planted + kUp * body_.ankleHeight;
        Joint aj = i == 0 ? Joint::LeftAnkle : Joint::RightAnkle;
        Joint fj = i == 0 ? Joint::LeftFoot : Joint::RightFoot;
        p[idx(aj)] = ankle;
        p[idx(fj)] = Vec3{f.planted.x, f.planted.y, f.planted.z} + fdir * (body_.footLength * 0.6f);
    }
}

void Estimator::layoutSitting(const Transform& head, std::array<Vec3, kJointCount>& p, bool crossLegged) {
    const Vec3 fwd = headingVec(bodyYaw_);
    const Vec3 right = cross(fwd, kUp);
    const Vec3 neck = head.apply({0, -body_.eyeToNeckDown, body_.eyeToNeckBack});
    float lookDown = std::max(0.0f, -feat_.headPitchDeg) * kDeg2Rad;
    float lean = std::clamp(0.08f + lookDown * 0.3f, 0.0f, 0.6f);
    Vec3 spineDir = normalize(-kUp * std::cos(lean) - fwd * std::sin(lean));
    Vec3 hips = neck + spineDir * body_.spineLength() * 0.97f;
    hips.y = std::max(hips.y, floorY() + 0.08f);
    solveSpine(p, neck, hips, -fwd);
    hips = p[idx(Joint::Hips)];

    for (int i = 0; i < 2; ++i) {
        float side = i == 0 ? -1.0f : 1.0f;
        Vec3 hipJ = hips + right * (side * body_.hipHalfWidth);
        Vec3 ankle;
        if (crossLegged) {
            ankle = flat(hips) + fwd * (body_.thigh * 0.55f) - right * (side * body_.thigh * 0.25f);
            ankle.y = floorY() + body_.ankleHeight;
        } else {
            Vec3 knee = hipJ + fwd * body_.thigh * 0.97f;
            float drop = knee.y - (floorY() + body_.ankleHeight);
            float horiz = drop >= body_.shin ? 0.0f : std::sqrt(std::max(0.0f, body_.shin * body_.shin - drop * drop));
            ankle = knee + fwd * (horiz * 0.35f);
            ankle.y = std::max(floorY() + body_.ankleHeight, knee.y - body_.shin * 0.98f);
        }
        p[idx(i == 0 ? Joint::LeftAnkle : Joint::RightAnkle)] = ankle;
        Vec3 foot = ankle + fwd * (body_.footLength * 0.6f);
        foot.y = floorY();
        p[idx(i == 0 ? Joint::LeftFoot : Joint::RightFoot)] = foot;
        feet_[i].planted = Vec3{ankle.x, floorY(), ankle.z};
        feet_[i].yaw = bodyYaw_;
        feet_[i].stepping = false;
    }
}

void Estimator::layoutKneeling(const Transform& head, std::array<Vec3, kJointCount>& p) {
    const Vec3 fwd = headingVec(bodyYaw_);
    const Vec3 right = cross(fwd, kUp);
    const Vec3 neck = head.apply({0, -body_.eyeToNeckDown, body_.eyeToNeckBack});
    Vec3 hips = neck + normalize(-kUp - fwd * 0.1f) * body_.spineLength() * 0.97f;
    solveSpine(p, neck, hips, -fwd);
    hips = p[idx(Joint::Hips)];
    for (int i = 0; i < 2; ++i) {
        float side = i == 0 ? -1.0f : 1.0f;
        Vec3 base = flat(hips) + right * (side * body_.hipHalfWidth);
        Vec3 knee = base + fwd * 0.12f; knee.y = floorY() + 0.06f;
        Vec3 ankle = knee - fwd * body_.shin * 0.95f; ankle.y = floorY() + body_.ankleHeight * 0.8f;
        p[idx(i == 0 ? Joint::LeftAnkle : Joint::RightAnkle)] = ankle;
        p[idx(i == 0 ? Joint::LeftFoot : Joint::RightFoot)] = ankle - fwd * (body_.footLength * 0.5f);
        feet_[i].planted = Vec3{ankle.x, floorY(), ankle.z};
        feet_[i].yaw = bodyYaw_;
    }
}

void Estimator::layoutReclining(const Transform& head, std::array<Vec3, kJointCount>& p) {
    const Vec3 fwd = headingVec(bodyYaw_);
    const Vec3 right = cross(fwd, kUp);
    const Vec3 neck = head.apply({0, -body_.eyeToNeckDown, body_.eyeToNeckBack});
    float recline = 50 * kDeg2Rad;
    Vec3 hips = neck + normalize(-kUp * std::cos(recline) + fwd * std::sin(recline)) * body_.spineLength() * 0.97f;
    hips.y = std::max(hips.y, floorY() + 0.1f);
    solveSpine(p, neck, hips, fwd);
    hips = p[idx(Joint::Hips)];
    for (int i = 0; i < 2; ++i) {
        float side = i == 0 ? -1.0f : 1.0f;
        Vec3 ankle = hips + right * (side * body_.hipHalfWidth * 1.3f) + fwd * (body_.thigh + body_.shin) * 0.93f;
        ankle.y = floorY() + body_.ankleHeight;
        p[idx(i == 0 ? Joint::LeftAnkle : Joint::RightAnkle)] = ankle;
        p[idx(i == 0 ? Joint::LeftFoot : Joint::RightFoot)] = ankle + fwd * 0.05f + kUp * (body_.footLength * 0.5f);
    }
}

void Estimator::layoutLying(const Transform& head, std::array<Vec3, kJointCount>& p, BodyPose pose) {
    // The body extends away from the top of the head.
    Vec3 along = flat(-feat_.headUp);
    if (lengthSq(along) < 0.04f) along = -headingVec(bodyYaw_);
    along = normalize(along);
    const Vec3 side = cross(kUp, along);
    float y = floorY() + 0.11f;
    Vec3 neck = flat(head.position) + along * body_.eyeToNeckDown; neck.y = y;
    Vec3 hips = neck + along * body_.spineLength() * 0.97f; hips.y = y;
    solveSpine(p, neck, hips, pose == BodyPose::LyingStomach ? -kUp : kUp);
    hips = p[idx(Joint::Hips)];
    // Slight knee bend toward the facing direction when on a side.
    Vec3 bend = pose == BodyPose::LyingLeft ? -side : pose == BodyPose::LyingRight ? side : Vec3{};
    float sideH = (pose == BodyPose::LyingLeft || pose == BodyPose::LyingRight) ? 0.10f : 0.0f;
    for (int i = 0; i < 2; ++i) {
        float s = i == 0 ? 1.0f : -1.0f;
        Vec3 ankle = hips + along * body_.legLength() * 0.92f + side * (s * body_.hipHalfWidth) + bend * 0.15f;
        ankle.y = floorY() + body_.ankleHeight + (i == 0 ? sideH : 0);
        p[idx(i == 0 ? Joint::LeftAnkle : Joint::RightAnkle)] = ankle;
        Vec3 toe = pose == BodyPose::LyingStomach ? -kUp : kUp;
        p[idx(i == 0 ? Joint::LeftFoot : Joint::RightFoot)] = ankle + along * 0.04f + toe * (body_.footLength * 0.5f);
        feet_[i].planted = Vec3{ankle.x, floorY(), ankle.z};
    }
}

TorsoFrame Estimator::torsoFrame(const std::array<Vec3, kJointCount>& p, const Vec3& kneeHint) const {
    TorsoFrame t;
    t.up = normalize(p[idx(Joint::Chest)] - p[idx(Joint::Hips)], kUp);
    t.right = normalize(cross(kneeHint, t.up), {1, 0, 0});
    t.forward = cross(t.up, t.right);
    return t;
}

void Estimator::solveLegs(std::array<Vec3, kJointCount>& p, const Vec3& kneeHint, float dt) {
    const Vec3 hips = p[idx(Joint::Hips)];
    const Vec3 right = torsoFrame(p, kneeHint).right;
    const float follow = kneeInit_ ? clamp01(dt * (30.0f - 26.0f * clamp01(cfg_.kneeStability))) : 1.0f;
    kneeInit_ = true;
    for (int i = 0; i < 2; ++i) {
        float side = i == 0 ? -1.0f : 1.0f;
        Joint kj = i == 0 ? Joint::LeftKnee : Joint::RightKnee;
        Joint aj = i == 0 ? Joint::LeftAnkle : Joint::RightAnkle;
        Joint fj = i == 0 ? Joint::LeftFoot : Joint::RightFoot;
        Vec3 hipJ = hips + right * (side * body_.hipHalfWidth);
        Vec3 target = p[idx(aj)];
        // Knees point where the body faces, partly where the foot points, and turn smoothly.
        Vec3 hint = normalize(kneeHint, {0, 0, -1});
        const Vec3 toe = flat(p[idx(fj)] - target);
        if (lengthSq(toe) > 1e-4f && dot(toe, flat(hint)) > 0) hint = normalize(hint * 0.65f + normalize(toe) * 0.35f);
        kneeDir_[i] = normalize(lerp(kneeDir_[i], hint, follow), hint);
        Vec3 pole = (hipJ + target) * 0.5f + kneeDir_[i] + right * (side * 0.12f);
        TwoBoneResult r = solveTwoBone(hipJ, target, pole, body_.thigh, body_.shin);
        Vec3 delta = r.end - target;       // feet lifted (jump) or pulled in: carry the foot along
        p[idx(kj)] = enforceHingeSide(hipJ, r.mid, r.end, kneeDir_[i]);
        p[idx(aj)] = r.end;
        p[idx(fj)] = p[idx(fj)] + delta;
    }
}

void Estimator::solveArms(const EstimatorInput& in, std::array<Vec3, kJointCount>& p) {
    const Vec3 upperChest = p[idx(Joint::UpperChest)];
    const Vec3 chest = p[idx(Joint::Chest)];
    Vec3 torsoUp = normalize(upperChest - chest, kUp);
    Vec3 fwd = headingVec(bodyYaw_);
    Vec3 right = normalize(cross(fwd, torsoUp), {1, 0, 0});
    Vec3 torsoFwd = normalize(cross(torsoUp, right), fwd);
    for (int i = 0; i < 2; ++i) {
        float side = i == 0 ? -1.0f : 1.0f;
        Joint sj = i == 0 ? Joint::LeftShoulder : Joint::RightShoulder;
        Joint ej = i == 0 ? Joint::LeftElbow : Joint::RightElbow;
        Joint hj = i == 0 ? Joint::LeftHand : Joint::RightHand;
        const DevicePose& hand = i == 0 ? in.leftHand : in.rightHand;
        Vec3 shoulder = upperChest + right * (side * body_.shoulderHalfWidth) - torsoUp * 0.02f;
        p[idx(sj)] = shoulder;
        Vec3 wrist;
        if (hand.valid) wrist = hand.pose.apply(cfg_.controllerToWrist);
        else wrist = shoulder - torsoUp * (body_.armLength() * 0.95f) + torsoFwd * 0.05f + right * (side * 0.04f);
        // The shoulder girdle gives a few centimetres toward a hand that is out of reach.
        const float excess = distance(shoulder, wrist) - body_.armLength() * 0.99f;
        if (hand.valid && cfg_.anatomy.enabled && excess > 0) {
            shoulder += normalize(wrist - shoulder) * std::min(excess, cfg_.anatomy.shoulderGirdle);
            p[idx(sj)] = shoulder;
        }
        Vec3 pole = shoulder - torsoUp * 0.5f - torsoFwd * 0.35f + right * (side * 0.35f);
        TwoBoneResult r = solveTwoBone(shoulder, wrist, pole, body_.upperArm, body_.forearm);
        p[idx(ej)] = r.mid;
        p[idx(hj)] = hand.valid ? hand.pose.position : r.end;
    }
}

void Estimator::computeRotations(const std::array<Vec3, kJointCount>& p, SkeletonFrame& out, const Transform& head) {
    auto P = [&](Joint j) { return p[idx(j)]; };
    Vec3 fwd = headingVec(bodyYaw_);
    BodyPose L = poseRes_.layout;
    Vec3 torsoFwd = fwd;
    if (L == BodyPose::LyingBack) torsoFwd = kUp;
    else if (L == BodyPose::LyingStomach) torsoFwd = -kUp;
    else if (L == BodyPose::LyingLeft || L == BodyPose::LyingRight) torsoFwd = flat(feat_.headForward);

    out[Joint::Head].rotation = head.rotation;
    out[Joint::Hips].rotation = basisFromUpForward(P(Joint::Chest) - P(Joint::Hips), torsoFwd);
    out[Joint::Chest].rotation = basisFromUpForward(P(Joint::UpperChest) - P(Joint::Chest), torsoFwd);
    out[Joint::UpperChest].rotation = basisFromUpForward(P(Joint::Neck) - P(Joint::UpperChest), torsoFwd);
    out[Joint::Neck].rotation = basisFromUpForward(P(Joint::Neck) - P(Joint::UpperChest), torsoFwd);
    out[Joint::LeftShoulder].rotation = out[Joint::UpperChest].rotation;
    out[Joint::RightShoulder].rotation = out[Joint::UpperChest].rotation;
    out[Joint::LeftElbow].rotation = basisFromUpForward(P(Joint::LeftElbow) - P(Joint::LeftHand), torsoFwd);
    out[Joint::RightElbow].rotation = basisFromUpForward(P(Joint::RightElbow) - P(Joint::RightHand), torsoFwd);
    for (int i = 0; i < 2; ++i) {
        Joint kj = i == 0 ? Joint::LeftKnee : Joint::RightKnee;
        Joint aj = i == 0 ? Joint::LeftAnkle : Joint::RightAnkle;
        Joint fj = i == 0 ? Joint::LeftFoot : Joint::RightFoot;
        Vec3 kneeFwd = P(kj) - (P(Joint::Hips) + P(aj)) * 0.5f;
        out[kj].rotation = basisFromUpForward(P(kj) - P(aj), lengthSq(kneeFwd) > 1e-6f ? kneeFwd : torsoFwd);
        Vec3 toe = P(fj) - P(aj);
        Vec3 footUp = normalize(projectOnPlane(P(kj) - P(aj), normalize(toe)), kUp);
        Quat footRot = lookRotation(normalize(toe, fwd), footUp);
        out[aj].rotation = footRot;
        out[fj].rotation = footRot;
    }
}

bool Estimator::update(const EstimatorInput& in, SkeletonFrame& out) {
    float dt = lastNs_ ? static_cast<float>((in.nowNs - lastNs_) * 1e-9) : 0.0f;
    dt = std::clamp(dt, 0.0f, 0.1f);
    lastNs_ = in.nowNs;
    out.timestampNs = in.nowNs;

    // --- Head: real HMD, short bounded prediction, or invalid.
    Transform head;
    TrackingSource headSource = in.head.source;
    if (in.head.valid && isFinite(in.head.pose.position) && isFinite(in.head.pose.rotation)) {
        Transform h{in.head.pose.position, normalize(in.head.pose.rotation)};
        if (haveHead_ && dt > 0) {
            Vec3 v = (h.position - lastHead_.position) / dt;
            headVel_ = lerp(headVel_, v, clamp01(dt * 12));
        }
        lastHead_ = h; lastHeadNs_ = in.nowNs; haveHead_ = true;
        head = h;
    } else {
        double age = haveHead_ ? (in.nowNs - lastHeadNs_) * 1e-9 : 1e9;
        if (!haveHead_ || age * 1000.0 > cfg_.maxStalePredictionMs) {
            for (auto& j : out.joints) { j.valid = false; j.confidence = 0; j.source = TrackingSource::None; j.timestampNs = in.nowNs; }
            out.pose = BodyPose::Unknown; out.poseConfidence = 0;
            headVel_ = {};
            return false;
        }
        head = {lastHead_.position + headVel_ * static_cast<float>(age), lastHead_.rotation};
        headSource = TrackingSource::Predicted;
    }

    computeFeatures(in, dt);
    poseRes_ = classifier_.update(feat_, dt);

    // --- Body heading: head yaw with a deadzone, nudged by where the controllers are.
    float target = headHeading(head.rotation);
    if (in.leftHand.valid && in.rightHand.valid && poseRes_.layout != BodyPose::LyingBack &&
        poseRes_.layout != BodyPose::LyingStomach) {
        Vec3 mid = (in.leftHand.pose.position + in.rightHand.pose.position) * 0.5f;
        Vec3 v = flat(mid - head.position);
        if (length(v) > 0.18f) {
            float cy = std::atan2(-v.x, -v.z);
            target = wrapAngle(target + wrapAngle(cy - target) * cfg_.controllerYawWeight);
        }
    }
    if (!yawInit_) { bodyYaw_ = target; yawInit_ = true; }
    float diff = wrapAngle(target - bodyYaw_);
    float dz = cfg_.bodyYawDeadzoneDeg * kDeg2Rad;
    if (feat_.horizontalSpeed > 0.3f) dz *= 0.3f;   // walking: hips face travel/head direction
    if (std::fabs(diff) > dz) bodyYaw_ = wrapAngle(bodyYaw_ + (diff - std::copysign(dz, diff)));
    bodyYaw_ = wrapAngle(bodyYaw_ + wrapAngle(target - bodyYaw_) * clamp01(dt * cfg_.bodyYawFollow * 0.25f));

    // --- Layout for the classified pose.
    std::array<Vec3, kJointCount> p{};
    p[idx(Joint::Head)] = head.position;
    BodyPose L = poseRes_.layout;
    Vec3 kneeHint = headingVec(bodyYaw_);
    switch (L) {
        case BodyPose::Sitting: layoutSitting(head, p, false); kneeHint = kneeHint + Vec3{0, 1, 0}; break;
        case BodyPose::CrossLegged: layoutSitting(head, p, true); kneeHint = kneeHint + Vec3{0, 0.5f, 0}; break;
        case BodyPose::Kneeling: layoutKneeling(head, p); break;
        case BodyPose::Reclining: layoutReclining(head, p); kneeHint = Vec3{0, 1, 0}; break;
        case BodyPose::LyingBack: case BodyPose::LyingStomach: case BodyPose::LyingLeft: case BodyPose::LyingRight:
            layoutLying(head, p, L);
            kneeHint = L == BodyPose::LyingBack ? Vec3{0, 1, 0} : L == BodyPose::LyingStomach ? Vec3{0, -1, 0} : flat(feat_.headForward);
            feetInit_ = false;
            break;
        default: layoutStanding(head, dt, p); break;
    }

    // Personal correction of the torso estimate, learned from (and hidden by) real trackers.
    {
        const Quat heading = yawRotation(bodyYaw_);
        const Joint part[2] = {Joint::Hips, Joint::Chest};
        for (int i = 0; i < 2; ++i) {
            const FusedJoint& f = in.fused[idx(part[i])];
            if (f.hasPosition && f.source == TrackingSource::PhysicalTracker && f.confidence > 0.6f && layoutBlend_ >= 1)
                personal_.learn(poseRes_.pose, i, rotate(conjugate(heading), f.position - p[idx(part[i])]));
            p[idx(part[i])] += rotate(heading, personal_.correction(poseRes_.pose, i, dt));
        }
    }

    // Kinematic estimate of the limbs without devices: what the overlays call "estimate", and
    // what a lost device joint is reconstructed toward.
    {
        std::array<Vec3, kJointCount> e = p;
        const bool ki = kneeInit_;
        const Vec3 kd[2] = {kneeDir_[0], kneeDir_[1]};
        solveLegs(e, kneeHint, dt);
        if (cfg_.estimateElbows) solveArms(in, e);
        kneeInit_ = ki; kneeDir_[0] = kd[0]; kneeDir_[1] = kd[1];
        stages_.estimate = e;
    }
    const float estimateScale = (0.6f + 0.4f * poseRes_.confidence) * (headSource == TrackingSource::Predicted ? 0.5f : 1.0f);

    // Device data for torso / feet replaces the estimate before limbs are solved.
    auto applyDevice = [&](Joint j) {
        // A held torso or arm joint moves with the head; a held foot stays where it was in the room.
        const bool foot = j == Joint::LeftAnkle || j == Joint::RightAnkle || j == Joint::LeftFoot || j == Joint::RightFoot;
        p[idx(j)] = recovery_[idx(j)].update(in.fused[idx(j)], p[idx(j)], baseConfidence(j) * estimateScale,
                                             foot ? Vec3{} : head.position, cfg_.recovery, dt);
    };
    for (Joint j : {Joint::Hips, Joint::Chest, Joint::UpperChest, Joint::LeftAnkle, Joint::RightAnkle, Joint::LeftFoot, Joint::RightFoot})
        applyDevice(j);
    if (in.fused[idx(Joint::LeftAnkle)].hasPosition || in.fused[idx(Joint::RightAnkle)].hasPosition) {
        for (int i = 0; i < 2; ++i) {
            Joint aj = i == 0 ? Joint::LeftAnkle : Joint::RightAnkle;
            feet_[i].planted = Vec3{p[idx(aj)].x, floorY(), p[idx(aj)].z};
            feet_[i].stepping = false;
        }
    }
    // Ground contact. A foot without its own toe sensor carries the toe along at sole height.
    for (int i = 0; i < 2; ++i) {
        const Joint aj = i == 0 ? Joint::LeftAnkle : Joint::RightAnkle;
        const Joint fj = i == 0 ? Joint::LeftFoot : Joint::RightFoot;
        const bool toeSeen = in.fused[idx(fj)].hasPosition;
        const bool driven = recovery_[idx(aj)].usesDevice();
        if (driven && !toeSeen) {
            p[idx(fj)] = p[idx(aj)] + headingVec(feet_[i].yaw) * (body_.footLength * 0.6f) - kUp * body_.ankleHeight;
            feet_[i].yaw = in.fused[idx(aj)].hasRotation ? headHeading(in.fused[idx(aj)].rotation) : bodyYaw_;
        }
        ContactConfig cc = cfg_.contact;
        cc.lockFeet = cc.lockFeet && driven;    // estimated feet are already planted by the gait
        FootInput fi{p[idx(aj)], p[idx(fj)], toeSeen, driven ? recovery_[idx(aj)].confidence() : 1.0f, floorY(), body_.ankleHeight, poseRes_.pose};
        contact_[i] = footContact_[i].update(fi, cc, dt);
        p[idx(aj)] = contact_[i].ankle;
        p[idx(fj)] = contact_[i].toe;
    }
    solveLegs(p, kneeHint, dt);
    if (cfg_.estimateElbows) solveArms(in, p);
    for (Joint j : {Joint::LeftKnee, Joint::RightKnee, Joint::LeftElbow, Joint::RightElbow}) applyDevice(j);

    // --- Pose-layout transition blend (linear convergence, reaches the target exactly).
    if (L != prevLayout_) { prevLayout_ = L; layoutBlend_ = 0; }
    if (layoutBlend_ < 1 && havePrev_) {
        float remaining = cfg_.transitionSeconds * (1 - layoutBlend_);
        float k = remaining > dt ? dt / remaining : 1.0f;
        layoutBlend_ = std::min(1.0f, layoutBlend_ + dt / std::max(0.01f, cfg_.transitionSeconds));
        for (int j = 0; j < kJointCount; ++j)
            if (j != idx(Joint::Head) && j != idx(Joint::LeftHand) && j != idx(Joint::RightHand))
                p[j] = lerp(prevPositions_[j], p[j], k);
    } else {
        layoutBlend_ = 1;
    }
    // --- Anatomy: joint limits, and exact bone lengths after the blends above.
    uint32_t measured = (1u << idx(Joint::Head));
    for (int j = 0; j < kJointCount; ++j)
        if (recovery_[j].usesDevice()) measured |= 1u << j;
    anatomy_ = applyAnatomy(p, body_, cfg_.anatomy, measured, torsoFrame(p, kneeHint), kneeHint);
    prevPositions_ = p;
    havePrev_ = true;
    stages_.constrained = p;

    computeRotations(p, out, head);

    // --- Fill the frame: sources, confidence, device rotation overrides, filtering, prediction.
    const bool filter = cfg_.smoothing > 0.001f;
    const OneEuroParams fp = smoothingToParams(cfg_.smoothing);
    const float predict = std::clamp(cfg_.predictionMs, 0.0f, 50.0f) * 0.001f;
    for (int j = 0; j < kJointCount; ++j) {
        JointState& s = out.joints[j];
        const FusedJoint& f = in.fused[j];
        Joint J = static_cast<Joint>(j);
        s.valid = true;
        s.timestampNs = in.nowNs;
        s.position = p[j];
        if (J == Joint::Head) {
            s.source = headSource; s.confidence = headSource == TrackingSource::Predicted ? 0.5f : in.head.confidence;
        } else if ((J == Joint::LeftHand && in.leftHand.valid) || (J == Joint::RightHand && in.rightHand.valid)) {
            const DevicePose& h = J == Joint::LeftHand ? in.leftHand : in.rightHand;
            s.source = h.source; s.confidence = h.confidence; s.rotation = h.pose.rotation;
        } else if (f.hasPosition || f.hasRotation) {
            s.source = f.source;
            s.confidence = f.hasPosition ? recovery_[j].confidence() : f.confidence;
        } else if (recovery_[j].state() == RecoveryState::Holding) {
            s.source = TrackingSource::Predicted; s.confidence = recovery_[j].confidence();
        } else if (recovery_[j].state() == RecoveryState::Reconstructing) {
            s.source = TrackingSource::Reconstructed; s.confidence = recovery_[j].confidence();
        } else {
            s.source = TrackingSource::Estimated;
            s.confidence = baseConfidence(J) * (0.6f + 0.4f * poseRes_.confidence);
            if (headSource == TrackingSource::Predicted) s.confidence *= 0.5f;
        }
        // Device rotation fades in and out with the same timing as recovery, so it never snaps.
        if (J != Joint::Head && J != Joint::LeftHand && J != Joint::RightHand) {
            float& rw = rotWeight_[j];
            const float secs = f.hasRotation ? cfg_.recovery.reacquireSeconds : cfg_.recovery.reconstructSeconds;
            rw = clamp01(rw + (f.hasRotation ? dt : -dt) / std::max(0.05f, secs));
            if (f.hasRotation) deviceRotation_[j] = f.rotation;
            if (rw > 0) s.rotation = slerp(s.rotation, deviceRotation_[j], smoothstep(0, 1, rw));
        }
        if (cfg_.estimateElbows == false && (J == Joint::LeftElbow || J == Joint::RightElbow)) s.valid = false;

        bool raw = J == Joint::Head || J == Joint::LeftHand || J == Joint::RightHand;
        if (filter && !raw) {
            s.position = posFilter_[j].filter(s.position, dt, fp);
            s.rotation = rotFilter_[j].filter(s.rotation, dt, fp);
        } else {
            s.rotation = normalize(s.rotation);
        }
        if (predict > 0 && !raw && filter) s.position += posFilter_[j].velocity() * predict;
        const Vec3 v = J == Joint::Head ? headVel_ : (filter && !raw) ? posFilter_[j].velocity() : Vec3{};
        stages_.predicted[j] = s.position + v * (EstimatorStages::predictedMs * 1e-3f);
        lastSource_[j] = s.source;
    }
    out.pose = poseRes_.pose;
    out.poseConfidence = poseRes_.confidence;
    return true;
}

}  // namespace kf
