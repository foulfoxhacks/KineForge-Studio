// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KineForge.Common.Storage;

/// <summary>
/// Profile JSON (schemas/profile.schema.json). Mirrors the engine's migrateProfile() so files
/// can be migrated, validated and stored without a running engine.
/// </summary>
public static class ProfileDocument
{
    public const int SchemaVersion = 3;
    public static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    public static int Migrate(JsonObject j)
    {
        int v = j["schemaVersion"]?.GetValue<int>() ?? 0;
        if (v < 1)
        {
            if (j["smoothing"] is { } s) Obj(j, "estimation")["smoothing"] = s.DeepClone();
            if (j["height"] is { } h) { var b = Obj(j, "body"); b["height"] = h.DeepClone(); b["heightSource"] = "user"; }
            if (j["oscPort"] is { } p) Obj(Obj(j, "outputs"), "vrchatOsc")["port"] = p.DeepClone();
            j.Remove("smoothing"); j.Remove("height"); j.Remove("oscPort");
        }
        if (v < 2)
        {
            var vr = Obj(Obj(j, "outputs"), "vrchatOsc");
            if (vr["feet"] is { } feetNode && vr["slots"] == null)
            {
                bool feet = feetNode.GetValue<bool>();
                vr["slots"] = new JsonArray(
                    new JsonObject { ["enabled"] = true, ["joint"] = "Hips" },
                    new JsonObject { ["enabled"] = feet, ["joint"] = "LeftAnkle" },
                    new JsonObject { ["enabled"] = feet, ["joint"] = "RightAnkle" });
                vr.Remove("feet");
            }
        }
        FillNewSections(j);
        j["schemaVersion"] = SchemaVersion;
        return v;
    }

    /// <summary>
    /// v3 added these sections. Values are the engine's defaults (engine/core/config.hpp); only
    /// missing keys are written, so nothing the user chose is changed.
    /// </summary>
    private static readonly string NewSections = """
        {"contact":{"enabled":true,"lockFeet":true,"contactHeight":0.045,"releaseHeight":0.08,"contactSpeed":0.2,"releaseSpeed":0.6,"dwellSeconds":0.06,"releaseDistance":0.09,"releaseSeconds":0.12,"minConfidence":0.35},
         "constraints":{"enabled":true,"kneeMaxFlexionDeg":155,"elbowMaxFlexionDeg":155,"spineMaxBendDeg":40,"hipFlexionDeg":135,"hipExtensionDeg":40,"hipAbductionDeg":60,"shoulderGirdle":0.045,"detectSelfIntersection":true},
         "recovery":{"holdSeconds":0.2,"halfLifeSeconds":0.12,"reconstructSeconds":0.45,"reacquireSeconds":0.3},
         "sync":{"interpolate":true,"maxBufferMs":40,"handoverSeconds":0.25,"maxSpeed":14,"imuDriftSeconds":5},
         "personalization":{"enabled":false,"learning":false},
         "estimation":{"kneeStability":0.6},
         "outputs":{"vmc":{"enabled":false,"host":"127.0.0.1","port":39539,"rateHz":60}}}
        """;
    private static void FillNewSections(JsonObject j) => Merge(j, (JsonObject)JsonNode.Parse(NewSections)!);
    private static void Merge(JsonObject into, JsonObject defaults)
    {
        foreach (var (k, v) in defaults)
        {
            if (v is JsonObject o) Merge(Obj(into, k), o);
            else if (into[k] == null) into[k] = v!.DeepClone();
        }
    }

    /// <summary>Basic structural validation. Returns a list of problems (empty = valid).</summary>
    public static List<string> Validate(JsonObject j)
    {
        var errors = new List<string>();
        if (j["schemaVersion"]?.GetValue<int>() is not int v || v < 0 || v > SchemaVersion)
            errors.Add($"schemaVersion must be between 0 and {SchemaVersion}");
        var name = j["name"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(name)) errors.Add("name is required");
        else if (name.Length > 64) errors.Add("name is longer than 64 characters");
        if (j["body"]?["height"] is JsonNode hn)
        {
            double h = hn.GetValue<double>();
            if (h < 1.0 || h > 2.4) errors.Add("body.height must be between 1.00 and 2.40 m");
        }
        if (j["outputs"]?["vrchatOsc"]?["port"] is JsonNode pn)
        {
            int port = pn.GetValue<int>();
            if (port < 1 || port > 65535) errors.Add("outputs.vrchatOsc.port must be 1-65535");
        }
        if (j["estimation"]?["smoothing"] is JsonNode sn)
        {
            double s = sn.GetValue<double>();
            if (s < 0 || s > 1) errors.Add("estimation.smoothing must be 0-1");
        }
        return errors;
    }

    /// <summary>Parses, migrates and validates; throws <see cref="InvalidDataException"/> on errors.</summary>
    public static JsonObject Load(string json)
    {
        JsonObject j;
        try { j = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("Profile must be a JSON object"); }
        catch (JsonException e) { throw new InvalidDataException("Invalid JSON: " + e.Message); }
        Migrate(j);
        var errors = Validate(j);
        if (errors.Count > 0) throw new InvalidDataException(string.Join("; ", errors));
        return j;
    }

    public static string Name(JsonObject j) => j["name"]?.GetValue<string>() ?? "Unnamed";

    private static JsonObject Obj(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject o) return o;
        var n = new JsonObject();
        parent[key] = n;
        return n;
    }
}
