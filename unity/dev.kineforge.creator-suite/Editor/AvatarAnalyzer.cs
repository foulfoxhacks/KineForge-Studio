// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace KineForge.CreatorSuite
{
    public enum Severity { Error, Warning, Recommendation, Info }

    public sealed class Finding
    {
        public Severity Severity;
        public string Code, Message;
        public Object Target;
        public Finding(Severity s, string code, string message, Object target = null) { Severity = s; Code = code; Message = message; Target = target; }
        public override string ToString() => $"{Severity}: {Message}";
    }

    public sealed class Analysis
    {
        public readonly List<Finding> Findings = new List<Finding>();
        public Measurements Measurements;
        public int SkinnedMeshes, Meshes, Triangles, Materials, Transforms, MissingScripts, OffscreenUpdates, AnchorTargets, EmptyInactive, PhysBones = -1, Contacts = -1;
        public string VrchatRankPc, VrchatRankMobile;
        public int Count(Severity s) => Findings.Count(f => f.Severity == s);
        public bool Has(string code) => Findings.Any(f => f.Code == code);
        public void Add(Severity s, string code, string msg, Object target = null) => Findings.Add(new Finding(s, code, msg, target));
    }

    /// <summary>Read-only checks of an avatar. Nothing here modifies the scene or any asset.</summary>
    public static class AvatarAnalyzer
    {
        public static Analysis Analyze(GameObject avatar, bool vrchatRank = true)
        {
            var r = new Analysis();
            if (avatar == null) { r.Add(Severity.Error, "no-avatar", "No avatar selected."); return r; }
            var root = avatar.transform;
            Stats(avatar, r);

            var animator = avatar.GetComponent<Animator>();
            if (animator == null) { r.Add(Severity.Error, "no-animator", "The avatar root has no Animator. Select the object that has the Animator and avatar descriptor.", avatar); return r; }
            if (animator.avatar == null) { r.Add(Severity.Error, "no-avatar-asset", "The Animator has no Avatar asset. Set the model's Rig to Humanoid in its import settings.", animator); return r; }
            if (!animator.avatar.isHuman) { r.Add(Severity.Error, "not-humanoid", "The rig is Generic, not Humanoid. Full-body tracking in VRChat and KineForge needs a Humanoid rig.", animator.avatar); return r; }
            if (!animator.avatar.isValid) { r.Add(Severity.Error, "invalid-avatar", "Unity reports the Humanoid avatar as invalid. Open the model's Rig → Configure and fix the red bones.", animator.avatar); return r; }

            var s = root.localScale;
            if (s.x < 0 || s.y < 0 || s.z < 0) r.Add(Severity.Error, "negative-scale", "The avatar root has a negative scale; trackers would be mirrored.", avatar);
            else if (Mathf.Abs(s.x - s.y) > 1e-3f || Mathf.Abs(s.y - s.z) > 1e-3f) r.Add(Severity.Error, "nonuniform-scale", $"The avatar root is scaled unevenly ({s.x:0.###}, {s.y:0.###}, {s.z:0.###}). Proportions measured from it are distorted. Use a uniform scale.", avatar);
            else if (Mathf.Abs(s.x - 1) > 1e-3f) r.Add(Severity.Info, "scaled-root", $"The avatar root is scaled by {s.x:0.###}. Measurements include this scale.", avatar);
            if (Quaternion.Angle(root.rotation, Quaternion.identity) > 1f) r.Add(Severity.Warning, "rotated-root", "The avatar root is rotated. Measure and upload it facing +Z, upright.", avatar);

            foreach (var (bone, why) in new[] { (HumanBodyBones.Chest, "a chest tracker has nothing to drive"), (HumanBodyBones.Neck, "head motion bends the spine less naturally") })
                if (animator.GetBoneTransform(bone) == null) r.Add(Severity.Warning, "missing-" + bone.ToString().ToLowerInvariant(), $"No {bone} bone is mapped: {why}.", animator.avatar);
            foreach (var bone in new[] { HumanBodyBones.LeftToes, HumanBodyBones.RightToes })
                if (animator.GetBoneTransform(bone) == null) r.Add(Severity.Info, "missing-toes", $"{bone} is not mapped. Feet still track; foot length is estimated from height.", animator.avatar);
            if (animator.GetBoneTransform(HumanBodyBones.UpperChest) == null) r.Add(Severity.Info, "missing-upperchest", "No UpperChest bone (optional).");

            var m = r.Measurements = AvatarRig.Measure(avatar);
            Transform B(HumanBodyBones b) => animator.GetBoneTransform(b);
            float hips = B(HumanBodyBones.Hips).position.y;
            if (!(hips > B(HumanBodyBones.LeftLowerLeg).position.y && B(HumanBodyBones.LeftLowerLeg).position.y > B(HumanBodyBones.LeftFoot).position.y - 0.01f))
                r.Add(Severity.Error, "leg-order", "Hips, knees and feet are not above one another in the rest pose. Check the leg bone mapping.", animator.avatar);
            if (m.Height < 0.3f || m.Height > 5f) r.Add(Severity.Warning, "odd-height", $"Equivalent height is {m.Height:0.00} m. Very small or large avatars need the height set in KineForge to match the player.");
            if (m.ArmAsymmetry > 0.05f) r.Add(Severity.Warning, "arm-asymmetry", $"Left and right arms differ by {m.ArmAsymmetry * 100:0} %. Tracked hands will reach differently on each side.");
            if (m.LegAsymmetry > 0.05f) r.Add(Severity.Warning, "leg-asymmetry", $"Left and right legs differ by {m.LegAsymmetry * 100:0} %.");

            // Knees bent backwards in the rest pose make the IK solve flip.
            var fwd = root.forward;
            foreach (var side in new[] { (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot), (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot) })
            {
                Vector3 h = B(side.Item1).position, k = B(side.Item2).position, f = B(side.Item3).position;
                var line = Vector3.Lerp(h, f, Vector3.Dot(k - h, f - h) / Mathf.Max(1e-6f, (f - h).sqrMagnitude));
                float bend = Vector3.Dot(k - line, fwd);
                if (bend < -0.01f) r.Add(Severity.Warning, "knee-backwards", $"{side.Item2} bends backwards by {-bend * 100:0.0} cm in the rest pose; knee direction may flip while tracking.", B(side.Item2));
            }

            var ua = B(HumanBodyBones.LeftUpperArm).position; var la = B(HumanBodyBones.LeftLowerArm).position;
            float armDown = Vector3.Angle(la - ua, Vector3.ProjectOnPlane(la - ua, Vector3.up));
            r.Add(Severity.Info, "arm-pose", armDown < 10 ? "Rest pose: T-pose." : $"Rest pose: arms {armDown:0}° below horizontal (A-pose). KineForge measures either.");
            r.Add(Severity.Info, "eye-source", $"Eye height {m.EyeHeight:0.000} m from {m.EyeSource}; equivalent height {m.Height:0.00} m.");

            if (VrcSdk.Installed)
            {
                var view = VrcSdk.ViewPosition(avatar);
                if (view == null) r.Add(Severity.Warning, "no-descriptor", "The VRChat SDK is installed but this avatar has no VRC Avatar Descriptor.", avatar);
                else
                {
                    var le = B(HumanBodyBones.LeftEye); var re = B(HumanBodyBones.RightEye);
                    if (le != null && re != null)
                    {
                        float eyes = (le.position.y + re.position.y) / 2 - root.position.y;
                        if (Mathf.Abs(root.TransformPoint(view.Value).y - root.position.y - eyes) > 0.05f)
                            r.Add(Severity.Warning, "view-position", "The descriptor's view position is more than 5 cm above or below the eye bones; calibration height in VRChat will not match.", VrcSdk.Descriptor(avatar));
                    }
                }
                if (vrchatRank)
                {
                    r.VrchatRankPc = VrcSdk.PerformanceRank(avatar, false);
                    r.VrchatRankMobile = VrcSdk.PerformanceRank(avatar, true);
                    if (r.VrchatRankPc != null) r.Add(Severity.Info, "vrchat-rank", $"VRChat SDK performance rank: {r.VrchatRankPc} (PC), {r.VrchatRankMobile ?? "n/a"} (mobile).");
                }
            }
            else r.Add(Severity.Info, "no-vrchat-sdk", "VRChat Avatars SDK not installed: descriptor and performance rank checks skipped.");

            if (r.MissingScripts > 0) r.Add(Severity.Warning, "missing-scripts", $"{r.MissingScripts} missing script component(s). The optimizer can remove them from a copy.");
            if (r.OffscreenUpdates > 0) r.Add(Severity.Recommendation, "offscreen-updates", $"{r.OffscreenUpdates} skinned mesh(es) have 'Update When Offscreen' on, which makes them animate when not visible. The optimizer can turn it off on a copy.");
            if (r.SkinnedMeshes > 1 && r.AnchorTargets > 1) r.Add(Severity.Recommendation, "anchor-override", $"Meshes use {r.AnchorTargets} different light probe anchors, so parts of the body can be lit differently. The optimizer can set one anchor on a copy.");
            if (r.EmptyInactive > 0) r.Add(Severity.Recommendation, "empty-objects", $"{r.EmptyInactive} disabled empty object(s) with no components. The optimizer can remove them from a copy.");
            if (r.SkinnedMeshes > 8) r.Add(Severity.Recommendation, "many-meshes", $"{r.SkinnedMeshes} skinned meshes. Each is skinned separately; merging meshes in your modelling tool reduces that work (not done automatically).");
            r.Add(Severity.Info, "stats", $"{r.SkinnedMeshes} skinned meshes, {r.Meshes} static meshes, {r.Triangles:N0} triangles, {r.Materials} material slots, {r.Transforms} transforms" +
                  (r.PhysBones >= 0 ? $", {r.PhysBones} PhysBones, {r.Contacts} contacts" : "") + ".");
            return r;
        }

        private static void Stats(GameObject avatar, Analysis r)
        {
            var skinned = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var filters = avatar.GetComponentsInChildren<MeshFilter>(true);
            r.SkinnedMeshes = skinned.Length;
            r.Meshes = filters.Length;
            long tris = 0;
            foreach (var m in skinned.Select(s => s.sharedMesh).Concat(filters.Select(f => f.sharedMesh)).Where(x => x != null))
                for (int i = 0; i < m.subMeshCount; i++) tris += m.GetIndexCount(i) / 3;
            r.Triangles = (int)tris;
            r.Materials = avatar.GetComponentsInChildren<Renderer>(true).Sum(x => x.sharedMaterials.Length);
            var all = avatar.GetComponentsInChildren<Transform>(true);
            r.Transforms = all.Length;
            r.MissingScripts = all.Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject));
            r.OffscreenUpdates = skinned.Count(x => x.updateWhenOffscreen);
            r.AnchorTargets = skinned.Select(x => x.probeAnchor).Distinct().Count();
            r.EmptyInactive = Optimizer.EmptyInactive(avatar).Count;
            r.PhysBones = VrcSdk.CountComponents(avatar, "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            int rc = VrcSdk.CountComponents(avatar, "VRC.SDK3.Dynamics.Contact.Components.VRCContactReceiver");
            int sc = VrcSdk.CountComponents(avatar, "VRC.SDK3.Dynamics.Contact.Components.VRCContactSender");
            r.Contacts = rc < 0 ? -1 : rc + sc;
        }
    }
}
