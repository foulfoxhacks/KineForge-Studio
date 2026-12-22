// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace KineForge.CreatorSuite.Tests
{
    /// <summary>Builds a humanoid test avatar with the reference proportions of KineForge's body model.</summary>
    public static class TestAvatar
    {
        public static GameObject Build(float h = 1.7f, float leg = 1, float arm = 1, float ankle = 0.039f, float leftArm = 1, bool eyes = true, bool chest = true)
        {
            var root = new GameObject("TestAvatar");
            var bones = new Dictionary<string, Transform>();
            Transform Add(string name, string parent, Vector3 worldPos)
            {
                var t = new GameObject(name).transform;
                t.SetParent(parent == null ? root.transform : bones[parent], false);
                t.position = worldPos;
                bones[name] = t;
                return t;
            }
            float hipY = (ankle + (0.245f + 0.246f) * leg) * h;
            Add("Hips", null, new Vector3(0, hipY, 0));
            Add("Spine", "Hips", new Vector3(0, hipY + 0.05f * h, 0));
            string up = "Spine";
            if (chest) { Add("Chest", "Spine", new Vector3(0, hipY + 0.12f * h, 0)); up = "Chest"; }
            Add("Neck", up, new Vector3(0, hipY + 0.29f * h, 0));
            Add("Head", "Neck", new Vector3(0, hipY + 0.34f * h, 0));
            if (eyes)
            {
                Add("LeftEye", "Head", new Vector3(-0.03f * h, 0.936f * h, 0.04f * h));
                Add("RightEye", "Head", new Vector3(0.03f * h, 0.936f * h, 0.04f * h));
            }
            float sy = hipY + 0.27f * h;
            foreach (var (side, sx, scale) in new[] { ("Left", -1f, leftArm), ("Right", 1f, 1f) })
            {
                Add(side + "Shoulder", up, new Vector3(sx * 0.02f * h, sy, 0));
                Add(side + "UpperArm", side + "Shoulder", new Vector3(sx * 0.1295f * h, sy, 0));
                Add(side + "LowerArm", side + "UpperArm", new Vector3(sx * (0.1295f + 0.186f * arm * scale) * h, sy, 0));
                Add(side + "Hand", side + "LowerArm", new Vector3(sx * (0.1295f + 0.332f * arm * scale) * h, sy, 0));
                Add(side + "UpperLeg", "Hips", new Vector3(sx * 0.05f * h, hipY, 0));
                Add(side + "LowerLeg", side + "UpperLeg", new Vector3(sx * 0.05f * h, hipY - 0.245f * leg * h, 0.005f * h));
                Add(side + "Foot", side + "LowerLeg", new Vector3(sx * 0.05f * h, ankle * h, 0));
                Add(side + "Toes", side + "Foot", new Vector3(sx * 0.05f * h, 0.01f * h, 0.7f * 0.152f * h));
            }
            var human = bones.Keys.Where(k => HumanTrait.BoneName.Contains(k))
                .Select(k => new HumanBone { humanName = k, boneName = k, limit = new HumanLimit { useDefaultValues = true } }).ToArray();
            var skeleton = root.GetComponentsInChildren<Transform>()
                .Select(t => new SkeletonBone { name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale }).ToArray();
            var desc = new HumanDescription { human = human, skeleton = skeleton, upperArmTwist = 0.5f, lowerArmTwist = 0.5f, upperLegTwist = 0.5f, lowerLegTwist = 0.5f, armStretch = 0.05f, legStretch = 0.05f, feetSpacing = 0, hasTranslationDoF = false };
            var avatar = AvatarBuilder.BuildHumanAvatar(root, desc);
            Assert.IsTrue(avatar.isValid && avatar.isHuman, "test avatar is not a valid humanoid");
            root.AddComponent<Animator>().avatar = avatar;
            return root;
        }

        public static SkinnedMeshRenderer AddMesh(GameObject avatar, string name, bool offscreen)
        {
            var go = new GameObject(name);
            go.transform.SetParent(avatar.transform, false);
            var smr = go.AddComponent<SkinnedMeshRenderer>();
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.up, Vector3.right }, triangles = new[] { 0, 1, 2 } };
            smr.sharedMesh = mesh;
            smr.updateWhenOffscreen = offscreen;
            return smr;
        }
    }

    public class CreatorSuiteTests
    {
        private readonly List<GameObject> _made = new List<GameObject>();
        private GameObject Make(GameObject g) { _made.Add(g); return g; }
        [TearDown] public void Clean() { foreach (var g in _made) if (g != null) Object.DestroyImmediate(g); _made.Clear(); foreach (var g in Object.FindObjectsOfType<GameObject>().Where(x => x.name.Contains("(KineForge)"))) Object.DestroyImmediate(g); }

        [Test]
        public void MeasuresReferenceProportions()
        {
            var m = AvatarRig.Measure(Make(TestAvatar.Build()));
            Assert.AreEqual(1.7f, m.Height, 0.002f);
            Assert.AreEqual("eye bones", m.EyeSource);
            Assert.AreEqual(0.186f * 1.7f, m.UpperArm, 0.002f);
            Assert.AreEqual(0.146f * 1.7f, m.Forearm, 0.002f);
            Assert.AreEqual(0.259f * 1.7f, m.ShoulderWidth, 0.002f);
            Assert.AreEqual(0.1f * 1.7f, m.HipWidth, 0.002f);
            Assert.AreEqual(0.29f * 1.7f, m.Torso, 0.002f);
            Assert.AreEqual(0.039f * 1.7f, m.AnkleHeight, 0.002f);
            Assert.AreEqual(0.152f * 1.7f, m.FootLength, 0.005f);
            foreach (var kv in AvatarRig.Scales(m)) Assert.AreEqual(1f, kv.Value, 0.02f, kv.Key);
            Assert.AreEqual("standard", AvatarProfile.SuggestPreset(m));
            Assert.AreEqual("plantigrade", AvatarRig.LegType(m));
        }

        [Test]
        public void MeasurementsFollowScaleAndHeadFallback()
        {
            var g = Make(TestAvatar.Build(eyes: false));
            g.transform.localScale = Vector3.one * 2;
            var m = AvatarRig.Measure(g);
            Assert.AreEqual("estimated from the head bone", m.EyeSource);
            Assert.AreEqual(3.4f, m.Height, 0.05f);
            Assert.AreEqual(2 * 0.186f * 1.7f, m.UpperArm, 0.004f);
        }

        [Test]
        public void SuggestsPresetsFromProportions()
        {
            Assert.AreEqual("long-leg", AvatarProfile.SuggestPreset(AvatarRig.Measure(Make(TestAvatar.Build(leg: 1.15f)))));
            Assert.AreEqual("long-arm", AvatarProfile.SuggestPreset(AvatarRig.Measure(Make(TestAvatar.Build(arm: 1.15f)))));
            Assert.AreEqual("tall", AvatarProfile.SuggestPreset(AvatarRig.Measure(Make(TestAvatar.Build(h: 2.3f)))));
            Assert.AreEqual("short", AvatarProfile.SuggestPreset(AvatarRig.Measure(Make(TestAvatar.Build(h: 1.0f)))));
            var digi = AvatarRig.Measure(Make(TestAvatar.Build(ankle: 0.12f)));
            Assert.AreEqual("digitigrade", AvatarRig.LegType(digi));
            Assert.AreEqual("digitigrade", AvatarProfile.SuggestPreset(digi));
            Assert.AreEqual(140.0, (double)AvatarProfile.PresetConstraints("digitigrade")["kneeMaxFlexionDeg"]);
        }

        [Test]
        public void ProfileRoundTripsAndHoldsNoPersonalData()
        {
            var g = Make(TestAvatar.Build(leg: 1.1f));
            var p = AvatarProfile.Build(g, "Fox\u0007 Avatar", "long-leg", null);
            var file = Path.Combine(Path.GetTempPath(), "kf_test" + AvatarProfile.Extension);
            AvatarProfile.Save(p, file);
            var text = File.ReadAllText(file);
            File.Delete(file);
            var back = AvatarProfile.Load(text);
            Assert.AreEqual(Json.Write(p), Json.Write(back));
            Assert.AreEqual("Fox Avatar", back["name"]);
            Assert.AreEqual(150.0, (double)((Json.Obj)back["constraints"])["kneeMaxFlexionDeg"]);
            Assert.AreEqual(8, ((List<object>)((Json.Obj)back["tracking"])["points"]).Count);
            StringAssert.DoesNotContain(System.Environment.UserName, text);
            StringAssert.DoesNotContain(Application.dataPath, text);
            Assert.IsEmpty(AvatarProfile.Compare(AvatarProfile.MeasurementsOf(back), AvatarRig.Measure(g)));
            Assert.IsNotEmpty(AvatarProfile.Compare(AvatarProfile.MeasurementsOf(back), AvatarRig.Measure(Make(TestAvatar.Build()))));
        }

        [Test]
        public void RejectsInvalidProfiles()
        {
            var good = Json.Write(AvatarProfile.Build(Make(TestAvatar.Build()), "A", "standard", null));
            void Bad(System.Action<Json.Obj> edit, string expect)
            {
                var j = (Json.Obj)Json.Parse(good); edit(j);
                var e = Assert.Throws<InvalidDataException>(() => AvatarProfile.Load(Json.Write(j)));
                StringAssert.Contains(expect, e.Message);
            }
            Bad(j => j["format"] = "other", "not a KineForge");
            Bad(j => j["schemaVersion"] = 2.0, "newer");
            Bad(j => j["owner"] = "me", "unknown field 'owner'");
            Bad(j => ((Json.Obj)j["measurements"])["thigh"] = 9.0, "thigh");
            Bad(j => j["preset"] = "giant", "preset");
            Assert.Throws<InvalidDataException>(() => AvatarProfile.Load("{ not json"));
        }

        [Test]
        public void AnalyzerReportsBySeverity()
        {
            var ok = AvatarAnalyzer.Analyze(Make(TestAvatar.Build()));
            Assert.AreEqual(0, ok.Count(Severity.Error), string.Join("\n", ok.Findings));
            Assert.AreEqual(0, ok.Count(Severity.Warning) - (ok.Has("no-descriptor") ? 1 : 0), string.Join("\n", ok.Findings));
            Assert.IsTrue(ok.Has("stats") && ok.Has("arm-pose"));

            var bad = Make(TestAvatar.Build(leftArm: 1.2f, chest: false));
            bad.transform.localScale = new Vector3(1, 1.2f, 1);
            var r = AvatarAnalyzer.Analyze(bad);
            Assert.IsTrue(r.Has("nonuniform-scale"));
            Assert.IsTrue(r.Has("arm-asymmetry"));
            Assert.IsTrue(r.Has("missing-chest"));

            var plain = Make(new GameObject("NoAnimator"));
            Assert.IsTrue(AvatarAnalyzer.Analyze(plain).Has("no-animator"));
            Assert.IsTrue(AvatarAnalyzer.Analyze(null).Has("no-avatar"));
        }

        [Test]
        public void OptimizerChangesOnlyTheCopy()
        {
            var g = Make(TestAvatar.Build());
            TestAvatar.AddMesh(g, "Body", true);
            var other = TestAvatar.AddMesh(g, "Hair", false);
            other.probeAnchor = g.transform.Find("Hips");
            var empty = new GameObject("Unused"); empty.transform.SetParent(g.transform, false); empty.SetActive(false);
            int before = g.GetComponentsInChildren<Transform>(true).Length;

            var changes = Optimizer.Propose(g);
            CollectionAssert.AreEquivalent(new[] { "offscreen", "anchor", "empty" }, changes.Select(c => c.Kind).ToArray());
            var res = Optimizer.ApplyToCopy(g, changes);
            Make(res.Copy);

            Assert.IsTrue(g.transform.Find("Body").GetComponent<SkinnedMeshRenderer>().updateWhenOffscreen);
            Assert.IsNotNull(g.transform.Find("Unused"));
            Assert.AreEqual(before, g.GetComponentsInChildren<Transform>(true).Length);
            Assert.AreEqual(1, res.Before.OffscreenUpdates);
            Assert.AreEqual(0, res.After.OffscreenUpdates);
            Assert.AreEqual(1, res.After.AnchorTargets);
            Assert.AreEqual(before - 1, res.After.Transforms);
            Assert.AreEqual(3, res.Applied.Count);
            StringAssert.Contains("'Update When Offscreen' meshes 1 → 0", res.Summary);
            Assert.AreEqual(0, Optimizer.Propose(res.Copy).Count);
        }

        [Test]
        public void TrackingPointsUseFallbacks()
        {
            var pts = TrackingPreparation.Points(Make(TestAvatar.Build(chest: false)));
            var chest = pts.Single(p => p.Joint == "Chest");
            Assert.IsFalse(chest.Present);
            StringAssert.Contains("uses Spine", chest.Note);
            Assert.AreEqual(0.53f * 1.7f, pts.Single(p => p.Joint == "Hips").Position.y, 0.003f);
        }

        [Test]
        public void ParsesEngineOscBundles()
        {
            var d = new LiveDiagnostics();
            d.Feed(LiveDiagnostics.Bundle(
                LiveDiagnostics.Encode("Hips", new[] { 0.1f, 0.9f, -0.2f, 1, 0, 0, 0, 0.75f }),
                LiveDiagnostics.Encode("Unknown", new[] { 0f, 0, 0, 1, 0, 0, 0, 1 })));
            var j = d.Snapshot();
            Assert.IsTrue(j[4].Valid);
            Assert.AreEqual(new Vector3(0.1f, 0.9f, 0.2f), j[4].Position);
            Assert.AreEqual(0.75f, j[4].Confidence, 1e-6f);
            Assert.IsFalse(j[0].Valid);
            Assert.AreEqual(1, d.Packets);
        }

        [Test]
        public void ReceivesOverLoopbackUdp()
        {
            using (var d = new LiveDiagnostics())
            {
                int port = 39600 + Random.Range(0, 300);
                Assert.IsTrue(d.Start(port), d.Error);
                using (var u = new System.Net.Sockets.UdpClient())
                {
                    var msg = LiveDiagnostics.Encode("Head", new[] { 0f, 1.6f, 0, 1, 0, 0, 0, 1 });
                    for (int i = 0; i < 50 && d.Packets == 0; i++) { u.Send(msg, msg.Length, "127.0.0.1", port); System.Threading.Thread.Sleep(20); }
                }
                Assert.Greater(d.Packets, 0);
                Assert.AreEqual(1.6f, d.Snapshot()[0].Position.y, 1e-5f);
            }
        }

        [Test]
        public void WindowHasTheNineSections()
        {
            CollectionAssert.AreEqual(new[] { "Overview", "Avatar Analysis", "Rig Mapping", "Tracking Preparation", "Optimization", "Calibration", "Export", "Diagnostics", "Package Information" }, CreatorSuiteWindow.Sections);
            var w = ScriptableObject.CreateInstance<CreatorSuiteWindow>();
            try
            {
                var g = Make(TestAvatar.Build(leg: 1.15f));
                w.SetAvatar(g);
                Assert.AreEqual(0, ((Json.Obj)w.Constraints()).Count - 1);   // long-leg preset: one limit
                w.LoadProfile(Json.Write(AvatarProfile.Build(g, "x", "long-leg", null)));
            }
            finally { Object.DestroyImmediate(w); }
        }

        [Test]
        public void UsesTheVrchatSdkWhenInstalled()
        {
            if (!VrcSdk.Installed) Assert.Ignore("VRChat Avatars SDK is not installed in this project");
            var g = Make(TestAvatar.Build());
            Assert.IsTrue(AvatarAnalyzer.Analyze(g, false).Has("no-descriptor"));
            var desc = g.AddComponent(VrcSdk.DescriptorType);
            desc.GetType().GetField("ViewPosition").SetValue(desc, new Vector3(0, 1.80f, 0.07f));
            var m = AvatarRig.Measure(g);
            Assert.AreEqual("VRChat view position", m.EyeSource);
            Assert.AreEqual(1.80f / 0.936f, m.Height, 0.002f);
            var r = AvatarAnalyzer.Analyze(g);
            Assert.IsTrue(r.Has("view-position"), string.Join("\n", r.Findings));   // 1.80 vs eye bones at 1.59
            Assert.IsNotNull(r.VrchatRankPc, "SDK performance rank not available: " + VrcSdk.LastRankError);
            Assert.GreaterOrEqual(r.PhysBones, 0);
            Assert.IsNotNull(VrcSdk.Version);
        }
    }
}
