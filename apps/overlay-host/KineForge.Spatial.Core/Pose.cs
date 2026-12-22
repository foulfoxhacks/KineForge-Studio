// SPDX-License-Identifier: Apache-2.0
// Rigid transforms in KineForge's frame, which is also OpenVR's: right-handed, Y up, -Z forward, meters.
using System.Numerics;

namespace KineForge.Spatial.Core;

/// <summary>Position + unit rotation. Applying a pose maps a point from local to parent space.</summary>
public readonly record struct Pose(Vector3 Position, Quaternion Rotation)
{
    public static readonly Pose Identity = new(Vector3.Zero, Quaternion.Identity);

    public Vector3 Forward => Vector3.Transform(-Vector3.UnitZ, Rotation);
    public Vector3 Up => Vector3.Transform(Vector3.UnitY, Rotation);

    public Vector3 TransformPoint(Vector3 p) => Position + Vector3.Transform(p, Rotation);
    public Vector3 TransformDirection(Vector3 d) => Vector3.Transform(d, Rotation);

    /// <summary>parent * child: first child, then parent.</summary>
    public static Pose operator *(Pose parent, Pose child) =>
        new(parent.TransformPoint(child.Position), Quaternion.Normalize(parent.Rotation * child.Rotation));

    public Pose Inverse()
    {
        var inv = Quaternion.Inverse(Rotation);
        return new Pose(Vector3.Transform(-Position, inv), inv);
    }

    public bool IsFinite =>
        float.IsFinite(Position.X) && float.IsFinite(Position.Y) && float.IsFinite(Position.Z) &&
        float.IsFinite(Rotation.X) && float.IsFinite(Rotation.Y) && float.IsFinite(Rotation.Z) && float.IsFinite(Rotation.W) &&
        MathF.Abs(Rotation.Length() - 1f) < 1e-3f;

    /// <summary>Normalizes the rotation; throws for non-finite or zero-length input.</summary>
    public static Pose Validated(Vector3 position, Quaternion rotation)
    {
        float len = rotation.Length();
        if (!float.IsFinite(len) || len < 1e-6f) throw new ArgumentException("rotation must be a finite, non-zero quaternion");
        var p = new Pose(position, Quaternion.Normalize(rotation));
        if (!p.IsFinite) throw new ArgumentException("pose must be finite");
        return p;
    }

    /// <summary>Same position, rotation reduced to its heading (rotation about +Y).</summary>
    public Pose YawOnly()
    {
        var f = Forward;
        float yaw = MathF.Atan2(-f.X, -f.Z);
        return new Pose(Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
    }

    /// <summary>OpenVR HmdMatrix34_t, row-major 3x4 (m0..m11).</summary>
    public float[] ToMatrix34()
    {
        var m = Matrix4x4.CreateFromQuaternion(Rotation);
        // System.Numerics uses row vectors: the rotation for column vectors is the transpose.
        return [m.M11, m.M21, m.M31, Position.X,
                m.M12, m.M22, m.M32, Position.Y,
                m.M13, m.M23, m.M33, Position.Z];
    }

    public static Pose FromMatrix34(ReadOnlySpan<float> a)
    {
        var m = new Matrix4x4(a[0], a[4], a[8], 0, a[1], a[5], a[9], 0, a[2], a[6], a[10], 0, 0, 0, 0, 1);
        var q = Quaternion.CreateFromRotationMatrix(m);
        return new Pose(new Vector3(a[3], a[7], a[11]), Quaternion.Normalize(q));
    }

    /// <summary>Smoothly moves toward <paramref name="target"/>; t in 0..1.</summary>
    public static Pose Lerp(Pose a, Pose b, float t) =>
        new(Vector3.Lerp(a.Position, b.Position, t), Quaternion.Normalize(Quaternion.Slerp(a.Rotation, b.Rotation, t)));
}
