// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KineForge.Common.Storage;

/// <summary>
/// KineForge Avatar Profile (schemas/avatar-profile.schema.json): proportions and rig facts
/// exchanged between the Unity Creator Suite and KineForge Studio. It holds no user, account or
/// file-path information; unknown top-level fields are refused so that none can slip in.
/// </summary>
public static class AvatarProfile
{
    public const string Format = "kineforge-avatar-profile";
    public const int SchemaVersion = 1;
    public static readonly string[] Presets = { "standard", "tall", "short", "long-arm", "long-leg", "nonstandard", "digitigrade", "custom" };
    private static readonly string[] Known = { "$schema", "format", "schemaVersion", "name", "preset", "generator", "measurements", "rig", "tracking", "constraints" };
    /// <summary>Measurement name and plausible range as a fraction of avatar height.</summary>
    private static readonly (string key, double min, double max)[] Measures =
    {
        ("eyeHeight", 0.4, 1.1), ("upperArm", 0.03, 0.6), ("forearm", 0.03, 0.6), ("shoulderWidth", 0.03, 1.0), ("hipWidth", 0.01, 0.8),
        ("torso", 0.05, 0.9), ("thigh", 0.03, 0.7), ("shin", 0.03, 0.7), ("ankleHeight", 0.0, 0.3), ("footLength", 0.01, 0.6),
    };

    public static List<string> Validate(JsonObject j)
    {
        var e = new List<string>();
        if (Str(j, "format") != Format) { e.Add("not a KineForge Avatar Profile"); return e; }
        if (Num(j["schemaVersion"]) is not { } v || v < 1 || v != Math.Floor(v)) e.Add("schemaVersion is missing or invalid");
        else if (v > SchemaVersion) e.Add($"made for a newer KineForge (schema {v}, supported {SchemaVersion})");
        foreach (var (k, _) in j) if (!Known.Contains(k)) e.Add($"unknown field '{k}'");
        var name = Str(j, "name");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64) e.Add("name must be 1-64 characters");
        if (!Presets.Contains(Str(j, "preset") ?? "custom")) e.Add("unknown preset");
        var m = j["measurements"] as JsonObject;
        double? h = m == null ? null : Num(m["height"]);
        if (h is not (>= 0.1 and <= 10)) { e.Add("measurements.height must be 0.1-10 m"); return e; }
        foreach (var (key, min, max) in Measures)
            if (Num(m![key]) is not { } x || !double.IsFinite(x) || x < min * h || x > max * h) e.Add($"measurements.{key} is missing or implausible");
        return e;
    }

    public static JsonObject Load(string json)
    {
        JsonObject j;
        try { j = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("not a JSON object"); }
        catch (JsonException x) { throw new InvalidDataException("Invalid JSON: " + x.Message); }
        var e = Validate(j);
        return e.Count == 0 ? j : throw new InvalidDataException(string.Join("; ", e));
    }

    /// <summary>Things that work but the user should know about.</summary>
    public static List<string> Warnings(JsonObject j)
    {
        var w = new List<string>();
        var s = Scales(j);
        foreach (var (k, v) in s) if (Math.Abs(v.raw - v.used) > 1e-6) w.Add($"{k} {v.raw:0.00} is outside the supported range and was limited to {v.used:0.00}");
        if (j["rig"]?["humanoid"] is JsonValue hv && hv.TryGetValue(out bool hum) && !hum) w.Add("the avatar is not a Humanoid rig; VRChat full-body tracking needs one");
        if (Str(j["rig"] as JsonObject, "legType") == "digitigrade") w.Add("digitigrade legs: knees and ankles are tracked as a two-bone leg, the extra joint is animated by the avatar");
        return w;
    }

    /// <summary>
    /// Body scales relative to KineForge's reference proportions (engine/skeleton/body.hpp). The
    /// user's own height is not part of an avatar profile and is never changed by one.
    /// </summary>
    public static Dictionary<string, (double raw, double used)> Scales(JsonObject j)
    {
        var m = (JsonObject)j["measurements"]!;
        double h = Num(m["height"])!.Value;
        double R(double metres, double reference) => metres / h / reference;
        double G(string k) => Num(m[k])!.Value;
        var raw = new Dictionary<string, double>
        {
            ["armScale"] = R(G("upperArm") + G("forearm"), 0.186 + 0.146),
            ["legScale"] = R(G("thigh") + G("shin"), 0.245 + 0.246),
            ["torsoScale"] = R(G("torso"), 0.070 + 0.075 + 0.145),
            ["shoulderScale"] = R(G("shoulderWidth") / 2, 0.1295),
            ["hipScale"] = R(G("hipWidth") / 2, 0.050),
        };
        return raw.ToDictionary(x => x.Key, x => (x.Value, Math.Round(Math.Clamp(x.Value, 0.7, 1.3), 4)));
    }

    /// <summary>Applies an avatar to a tracking profile and returns what changed.</summary>
    public static List<string> Apply(JsonObject avatar, JsonObject trackingProfile)
    {
        var changes = new List<string>();
        if (trackingProfile["body"] is not JsonObject body) trackingProfile["body"] = body = new JsonObject();
        foreach (var (k, v) in Scales(avatar))
        {
            double old = Num(body[k]) ?? 1;
            if (Math.Abs(old - v.used) > 1e-4) changes.Add($"body.{k}: {old:0.00} → {v.used:0.00}");
            body[k] = v.used;
        }
        if (avatar["constraints"] is JsonObject c)
        {
            if (trackingProfile["constraints"] is not JsonObject t) trackingProfile["constraints"] = t = new JsonObject();
            foreach (var (k, v) in c)
            {
                if (t[k]?.ToJsonString() != v?.ToJsonString()) changes.Add($"constraints.{k}: {t[k]?.ToJsonString() ?? "default"} → {v?.ToJsonString()}");
                t[k] = v?.DeepClone();
            }
        }
        trackingProfile["avatar"] = avatar.DeepClone();
        return changes;
    }

    private static string? Str(JsonObject? o, string k) => o?[k] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    private static double? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) ? d : null;
}
