// SPDX-License-Identifier: Apache-2.0
// SP-02, SP-03: anchors, anchor changes without jumps, recentering, grab and two-hand scaling.
using System.Numerics;

namespace KineForge.Spatial.Core;

/// <summary>Current world poses of the things surfaces can be anchored to (null = not tracked now).</summary>
public interface IAnchorPoses
{
    Pose? Get(Anchor anchor);
}

public static class Layout
{
    /// <summary>World pose of a surface, or null when its anchor is not tracked right now.
    /// World-anchored surfaces are relative to the layout origin.</summary>
    public static Pose? WorldPose(Surface s, Pose layoutOrigin, IAnchorPoses anchors)
    {
        if (s.Anchor.Kind == AnchorKind.World) return layoutOrigin * s.Local;
        var a = anchors.Get(s.Anchor);
        return a is { } p ? p * s.Local : null;
    }

    /// <summary>Re-anchors a surface so it stays exactly where it is in the world (SP-03).
    /// Returns false (and changes nothing) when either anchor is not tracked.</summary>
    public static bool ChangeAnchor(Surface s, Anchor target, Pose layoutOrigin, IAnchorPoses anchors)
    {
        var world = WorldPose(s, layoutOrigin, anchors);
        Pose? targetPose = target.Kind == AnchorKind.World ? layoutOrigin : anchors.Get(target);
        if (world is null || targetPose is null) return false;
        s.Local = targetPose.Value.Inverse() * world.Value;
        s.Anchor = target;
        return true;
    }

    /// <summary>New layout origin that puts the layout in front of the user (yaw only unless
    /// <paramref name="keepPitchRoll"/>). Height stays at floor level so standing layouts keep their
    /// heights; stored surface offsets are never rewritten.</summary>
    public static Pose RecenterOrigin(Pose hmd, bool keepPitchRoll = false)
    {
        var basis = keepPitchRoll ? hmd : hmd.YawOnly();
        return new Pose(new Vector3(hmd.Position.X, 0, hmd.Position.Z), basis.Rotation);
    }

    /// <summary>Places a surface in front of the head at <paramref name="distance"/>, facing the user.</summary>
    public static Pose InFrontOf(Pose hmd, float distance, float heightOffset = -0.1f)
    {
        var yaw = hmd.YawOnly();
        var pos = hmd.Position + yaw.Forward * distance + new Vector3(0, heightOffset, 0);
        return new Pose(pos, yaw.Rotation);
    }
}

/// <summary>One-hand grab: the surface follows the controller rigidly from the moment of the grab.</summary>
public sealed class GrabManipulation
{
    private readonly Pose _offset;     // surface world pose in controller space at grab time
    public GrabManipulation(Pose controllerAtGrab, Pose surfaceWorldAtGrab) => _offset = controllerAtGrab.Inverse() * surfaceWorldAtGrab;
    public Pose Update(Pose controller) => controller * _offset;
}

/// <summary>Two-hand manipulation: the distance between the hands scales the surface, the midpoint moves it
/// and the line between the hands turns it about the vertical axis.</summary>
public sealed class TwoHandManipulation
{
    private readonly float _startDistance, _startWidth;
    private readonly Pose _offset;     // surface pose relative to the hands' frame at start

    public TwoHandManipulation(Vector3 left, Vector3 right, Pose surfaceWorld, float width)
    {
        _startDistance = MathF.Max(Vector3.Distance(left, right), 0.02f);
        _startWidth = width;
        _offset = Frame(left, right).Inverse() * surfaceWorld;
    }

    public (Pose pose, float width) Update(Vector3 left, Vector3 right)
    {
        float scale = MathF.Max(Vector3.Distance(left, right), 0.02f) / _startDistance;
        var frame = Frame(left, right);
        var scaledOffset = new Pose(_offset.Position * scale, _offset.Rotation);
        return (frame * scaledOffset, Math.Clamp(_startWidth * scale, Surface.MinWidth, Surface.MaxWidth));
    }

    private static Pose Frame(Vector3 left, Vector3 right)
    {
        var mid = (left + right) * 0.5f;
        var d = right - left; d.Y = 0;
        float yaw = d.LengthSquared() < 1e-8f ? 0 : MathF.Atan2(-d.Z, d.X);
        return new Pose(mid, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
    }
}

/// <summary>Snapping for SP-02: position to a grid and rotation to angle steps.</summary>
public static class Snap
{
    public static Pose Apply(Pose p, float gridMeters, float angleStepDeg)
    {
        var pos = p.Position;
        if (gridMeters > 0) pos = new Vector3(Round(pos.X, gridMeters), Round(pos.Y, gridMeters), Round(pos.Z, gridMeters));
        var rot = p.Rotation;
        if (angleStepDeg > 0)
        {
            // Snap yaw and remove small pitch/roll, which is what "align" means for a panel.
            var f = p.Forward;
            float yaw = MathF.Atan2(-f.X, -f.Z);
            float step = angleStepDeg * MathF.PI / 180f;
            float pitch = MathF.Asin(Math.Clamp(f.Y, -1f, 1f));
            rot = Quaternion.CreateFromYawPitchRoll(MathF.Round(yaw / step) * step, MathF.Round(pitch / step) * step, 0);
        }
        return new Pose(pos, Quaternion.Normalize(rot));
    }

    private static float Round(float v, float g) => MathF.Round(v / g) * g;
}

/// <summary>SP-08: shows/hides with hysteresis and a minimum dwell so gaze fading never flickers.</summary>
public sealed class GazeFader
{
    private float _alpha = 1f;
    private bool _visible = true;
    private double _changedAt;
    public double DwellSeconds { get; set; } = 0.25;
    public double FadeSeconds { get; set; } = 0.2;
    public float HysteresisDeg { get; set; } = 5f;

    /// <summary>Returns the opacity factor (0..1). <paramref name="angleDeg"/> is the angle between
    /// the view direction and the direction to the surface.</summary>
    public float Update(float angleDeg, float thresholdDeg, double now, double dt)
    {
        bool want = _visible ? angleDeg <= thresholdDeg + HysteresisDeg : angleDeg <= thresholdDeg - HysteresisDeg;
        if (want != _visible && now - _changedAt >= DwellSeconds) { _visible = want; _changedAt = now; }
        float target = _visible ? 1f : 0f;
        float step = FadeSeconds <= 0 ? 1f : (float)(dt / FadeSeconds);
        _alpha = _alpha < target ? MathF.Min(target, _alpha + step) : MathF.Max(target, _alpha - step);
        return _alpha;
    }
}
