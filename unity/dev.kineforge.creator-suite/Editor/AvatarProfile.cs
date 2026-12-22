// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace KineForge.CreatorSuite
{
    /// <summary>
    /// KineForge Avatar Profile, schema 1 (Documentation~/avatar-profile.schema.json). The same
    /// rules are enforced by KineForge Studio (KineForge.Common/Storage/AvatarProfile.cs).
    /// </summary>
    public static class AvatarProfile
    {
        public const string Format = "kineforge-avatar-profile";
        public const int SchemaVersion = 1;
        public const string PackageVersion = "0.2.0";
        public const string Extension = ".kfavatar.json";
        public static readonly string[] Presets = { "standard", "tall", "short", "long-arm", "long-leg", "nonstandard", "digitigrade", "custom" };
        private static readonly string[] Known = { "$schema", "format", "schemaVersion", "name", "preset", "generator", "measurements", "rig", "tracking", "constraints" };
        private static readonly float[] MinRatio = { 0, 0.4f, 0.03f, 0.03f, 0.03f, 0.01f, 0.05f, 0.03f, 0.03f, 0.0f, 0.01f };
        private static readonly float[] MaxRatio = { 0, 1.1f, 0.6f, 0.6f, 1.0f, 0.8f, 0.9f, 0.7f, 0.7f, 0.3f, 0.6f };

        /// <summary>Joint limits each preset writes. Keys are KineForge profile keys (constraints.*).</summary>
        public static Json.Obj PresetConstraints(string preset)
        {
            var c = new Json.Obj();
            switch (preset)
            {
                case "long-arm": c["shoulderGirdle"] = 0.06; break;
                case "long-leg": c["kneeMaxFlexionDeg"] = 150.0; break;
                case "nonstandard": c["spineMaxBendDeg"] = 50.0; c["hipAbductionDeg"] = 70.0; break;
                case "digitigrade": c["kneeMaxFlexionDeg"] = 140.0; c["hipFlexionDeg"] = 120.0; break;
            }
            return c;
        }

        public static string SuggestPreset(Measurements m)
        {
            if (AvatarRig.LegType(m) == "digitigrade") return "digitigrade";
            var s = AvatarRig.Scales(m);
            if (s.Values.Any(v => v < 0.8f || v > 1.25f)) return "nonstandard";
            if (s["legScale"] > 1.08f) return "long-leg";
            if (s["armScale"] > 1.08f) return "long-arm";
            if (m.Height > 2.0f) return "tall";
            if (m.Height < 1.3f) return "short";
            return "standard";
        }

        public static Json.Obj Build(GameObject avatar, string name, string preset, Json.Obj constraints)
        {
            var m = AvatarRig.Measure(avatar) ?? throw new InvalidOperationException("Not a valid humanoid avatar");
            var j = new Json.Obj();
            j["$schema"] = "https://kineforge.dev/schemas/avatar-profile-1.schema.json";
            j["format"] = Format;
            j["schemaVersion"] = SchemaVersion;
            j["name"] = Clean(name);
            j["preset"] = Presets.Contains(preset) ? preset : "custom";
            var gen = new Json.Obj(); gen["name"] = "KineForge Creator Suite"; gen["version"] = PackageVersion; gen["unity"] = Application.unityVersion;
            j["generator"] = gen;
            var ms = new Json.Obj();
            var vals = m.Values;
            for (int i = 0; i < vals.Length; i++) ms[Measurements.Keys[i]] = Math.Round(vals[i], 4);
            j["measurements"] = ms;
            var rig = new Json.Obj();
            rig["humanoid"] = true;
            rig["legType"] = AvatarRig.LegType(m);
            rig["eyeSource"] = m.EyeSource;
            rig["vrchatDescriptor"] = VrcSdk.Descriptor(avatar) != null;
            j["rig"] = rig;
            j["tracking"] = TrackingPreparation.ToJson(TrackingPreparation.Points(avatar));
            j["constraints"] = constraints ?? PresetConstraints(preset);
            return j;
        }

        /// <summary>Avatar names are kept, but trimmed to 64 printable characters.</summary>
        public static string Clean(string name)
        {
            var s = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (s.Length == 0) s = "Avatar";
            return s.Length > 64 ? s.Substring(0, 64) : s;
        }

        public static List<string> Validate(object parsed)
        {
            var e = new List<string>();
            if (!(parsed is Json.Obj j) || Json.Str(j, "format") != Format) { e.Add("not a KineForge Avatar Profile"); return e; }
            var v = Json.Num(j, "schemaVersion");
            if (v == null || v < 1 || v != Math.Floor(v.Value)) e.Add("schemaVersion is missing or invalid");
            else if (v > SchemaVersion) e.Add($"made for a newer KineForge (schema {v}, supported {SchemaVersion})");
            foreach (var k in j.Order) if (!Known.Contains(k)) e.Add($"unknown field '{k}'");
            var name = Json.Str(j, "name");
            if (string.IsNullOrWhiteSpace(name) || name.Length > 64) e.Add("name must be 1-64 characters");
            if (!Presets.Contains(Json.Str(j, "preset") ?? "custom")) e.Add("unknown preset");
            var ms = j["measurements"] as Json.Obj;
            var h = Json.Num(ms, "height");
            if (h == null || h < 0.1 || h > 10) { e.Add("measurements.height must be 0.1-10 m"); return e; }
            for (int i = 1; i < Measurements.Keys.Length; i++)
            {
                var x = Json.Num(ms, Measurements.Keys[i]);
                if (x == null || double.IsNaN(x.Value) || x < MinRatio[i] * h || x > MaxRatio[i] * h) e.Add($"measurements.{Measurements.Keys[i]} is missing or implausible");
            }
            return e;
        }

        public static Json.Obj Load(string text)
        {
            object o;
            try { o = Json.Parse(text); }
            catch (FormatException x) { throw new InvalidDataException("Invalid JSON: " + x.Message); }
            var e = Validate(o);
            if (e.Count > 0) throw new InvalidDataException(string.Join("; ", e));
            return (Json.Obj)o;
        }

        public static Measurements MeasurementsOf(Json.Obj profile)
        {
            var ms = (Json.Obj)profile["measurements"];
            return Measurements.FromValues(Measurements.Keys.Select(k => (float)Json.Num(ms, k).Value).ToArray());
        }

        /// <summary>Differences between a profile and an avatar larger than 5 % (for importing a profile made for another avatar).</summary>
        public static List<string> Compare(Measurements profile, Measurements avatar)
        {
            var w = new List<string>();
            var a = profile.Values; var b = avatar.Values;
            for (int i = 0; i < a.Length; i++)
            {
                if (b[i] <= 0 || a[i] <= 0) continue;
                float d = (a[i] - b[i]) / b[i];
                if (Mathf.Abs(d) > 0.05f) w.Add($"{Measurements.Keys[i]}: profile {a[i]:0.000} m, avatar {b[i]:0.000} m ({d * 100:+0;-0} %)");
            }
            return w;
        }

        public static void Save(Json.Obj profile, string path)
        {
            var e = Validate(Json.Parse(Json.Write(profile)));
            if (e.Count > 0) throw new InvalidDataException(string.Join("; ", e));
            File.WriteAllText(path, Json.Write(profile) + "\n");
        }
    }
}
