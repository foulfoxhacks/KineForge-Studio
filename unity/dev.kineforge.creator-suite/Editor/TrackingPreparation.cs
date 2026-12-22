// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;
using UnityEngine;

namespace KineForge.CreatorSuite
{
    public sealed class TrackerPoint
    {
        public string Joint, Bone, Note;
        public bool Present;
        public Vector3 Position;   // avatar-root space, metres
    }

    /// <summary>Where KineForge's tracker joints land on this avatar. Read only.</summary>
    public static class TrackingPreparation
    {
        public static readonly (string joint, HumanBodyBones bone, HumanBodyBones fallback, string note)[] Map =
        {
            ("Hips", HumanBodyBones.Hips, HumanBodyBones.Hips, "waist tracker, VRChat slot 1"),
            ("Chest", HumanBodyBones.Chest, HumanBodyBones.Spine, "chest tracker"),
            ("LeftFoot", HumanBodyBones.LeftFoot, HumanBodyBones.LeftFoot, "left foot tracker (ankle)"),
            ("RightFoot", HumanBodyBones.RightFoot, HumanBodyBones.RightFoot, "right foot tracker (ankle)"),
            ("LeftKnee", HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftLowerLeg, "optional knee tracker"),
            ("RightKnee", HumanBodyBones.RightLowerLeg, HumanBodyBones.RightLowerLeg, "optional knee tracker"),
            ("LeftElbow", HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftLowerArm, "optional elbow tracker"),
            ("RightElbow", HumanBodyBones.RightLowerArm, HumanBodyBones.RightLowerArm, "optional elbow tracker"),
        };

        public static List<TrackerPoint> Points(GameObject avatar)
        {
            var list = new List<TrackerPoint>();
            var a = AvatarRig.HumanAnimator(avatar);
            foreach (var (joint, bone, fallback, note) in Map)
            {
                var t = a == null ? null : a.GetBoneTransform(bone);
                var p = new TrackerPoint { Joint = joint, Bone = bone.ToString(), Note = note, Present = t != null };
                if (t == null && a != null && (t = a.GetBoneTransform(fallback)) != null) p.Note += $" - no {bone}, uses {fallback}";
                if (t != null) p.Position = avatar.transform.InverseTransformPoint(t.position);
                list.Add(p);
            }
            return list;
        }

        public static Json.Obj ToJson(List<TrackerPoint> points)
        {
            var o = new Json.Obj();
            var arr = new List<object>();
            var missing = new List<object>();
            foreach (var p in points)
            {
                var e = new Json.Obj();
                e["joint"] = p.Joint; e["bone"] = p.Bone;
                e["position"] = new List<object> { System.Math.Round(p.Position.x, 4), System.Math.Round(p.Position.y, 4), System.Math.Round(-p.Position.z, 4) };
                arr.Add(e);
                if (!p.Present) missing.Add(p.Bone);
            }
            o["frame"] = "KineForge: right-handed, Y up, -Z forward, metres, relative to the avatar root";
            o["points"] = arr;
            o["missingBones"] = missing;
            return o;
        }
    }
}
