// SPDX-License-Identifier: Apache-2.0
using System.Numerics;
using System.Text.Json.Nodes;

namespace KineForge.Common.Model;

/// <summary>Reply of the engine's "overlay" command: every pipeline stage of one frame.</summary>
public sealed class OverlayFrame
{
    public Vector3?[] Raw = new Vector3?[Skeleton.JointCount], Fused = new Vector3?[Skeleton.JointCount],
        Estimate = new Vector3?[Skeleton.JointCount], Predicted = new Vector3?[Skeleton.JointCount];
    public string[] Recovery = new string[Skeleton.JointCount];
    public string[] Attribution = new string[Skeleton.JointCount];
    public string[] Feet = { "", "" };
    public bool[] Locked = new bool[2];
    public bool Intersecting;

    public static OverlayFrame Parse(JsonObject r)
    {
        var o = new OverlayFrame();
        var joints = r["joints"]!.AsArray();
        for (int i = 0; i < Skeleton.JointCount && i < joints.Count; i++)
        {
            var j = joints[i]!;
            o.Raw[i] = V(j["raw"]); o.Fused[i] = V(j["fused"]); o.Estimate[i] = V(j["estimate"]); o.Predicted[i] = V(j["predicted"]);
            o.Recovery[i] = j["recovery"]!.GetValue<string>();
            o.Attribution[i] = string.Join("\n", j["sources"]!.AsArray().Select(s =>
                $"{s!["source"],-9} {F(s, "positionShare") * 100,3:0}% pos {F(s, "rotationShare") * 100,3:0}% rot · reliability {F(s, "reliability") * 100:0}% · age {F(s, "ageMs"):0} ms · buffer {F(s, "bufferMs"):0} ms · jitter {F(s, "jitterMs"):0.0} ms"
                + (s["stale"]!.GetValue<bool>() ? " · STALE" : "")));
        }
        var feet = r["feet"]!.AsArray();
        for (int i = 0; i < 2; i++) { o.Feet[i] = feet[i]!["state"]!.GetValue<string>(); o.Locked[i] = feet[i]!["locked"]!.GetValue<bool>(); }
        o.Intersecting = r["anatomy"]!["intersections"]!.GetValue<uint>() != 0;
        return o;
    }
    private static double F(JsonNode n, string k) => n[k]!.GetValue<double>();
    private static Vector3? V(JsonNode? n) => n is JsonArray a ? new Vector3((float)a[0]!.GetValue<double>(), (float)a[1]!.GetValue<double>(), (float)a[2]!.GetValue<double>()) : null;
}

/// <summary>A "kineforge-motion" JSON export, used as the ghost in Motion Studio.</summary>
public sealed class MotionClip
{
    public double RateHz { get; private init; }
    public List<Vector3[]> Frames { get; } = new();
    public static MotionClip Parse(string json)
    {
        var j = JsonNode.Parse(json) as JsonObject;
        if (j?["format"]?.GetValue<string>() != "kineforge-motion") throw new InvalidDataException("Not a KineForge motion export");
        var c = new MotionClip { RateHz = j["rateHz"]!.GetValue<double>() };
        foreach (var f in j["frames"]!.AsArray())
            c.Frames.Add(f!["j"]!.AsArray().Select(a => new Vector3((float)a![0]!.GetValue<double>(), (float)a[1]!.GetValue<double>(), (float)a[2]!.GetValue<double>())).ToArray());
        return c;
    }
}
