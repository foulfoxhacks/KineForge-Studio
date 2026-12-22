// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;
using UnityEngine;

namespace KineForge.CreatorSuite
{
    /// <summary>Segment lengths of a humanoid avatar in metres, measured in its rest pose.</summary>
    public sealed class Measurements
    {
        /// <summary>Equivalent standing height: eye height / 0.936, the ratio KineForge's body model uses.</summary>
        public float Height, EyeHeight, UpperArm, Forearm, ShoulderWidth, HipWidth, Torso, Thigh, Shin, AnkleHeight, FootLength;
        public string EyeSource = "";
        public float ArmAsymmetry, LegAsymmetry;   // |left - right| / mean

        public static readonly string[] Keys = { "height", "eyeHeight", "upperArm", "forearm", "shoulderWidth", "hipWidth", "torso", "thigh", "shin", "ankleHeight", "footLength" };
        public float[] Values => new[] { Height, EyeHeight, UpperArm, Forearm, ShoulderWidth, HipWidth, Torso, Thigh, Shin, AnkleHeight, FootLength };

        public static Measurements FromValues(IList<float> v) => new Measurements
        {
            Height = v[0], EyeHeight = v[1], UpperArm = v[2], Forearm = v[3], ShoulderWidth = v[4], HipWidth = v[5],
            Torso = v[6], Thigh = v[7], Shin = v[8], AnkleHeight = v[9], FootLength = v[10],
        };
    }

    public static class AvatarRig
    {
        /// <summary>Reference ratios of engine/skeleton/body.hpp (fractions of standing height).</summary>
        public const float EyeRatio = 0.936f, ArmRatio = 0.186f + 0.146f, LegRatio = 0.245f + 0.246f, TorsoRatio = 0.290f, ShoulderRatio = 0.259f, HipRatio = 0.100f;

        public static Animator HumanAnimator(GameObject avatar)
        {
            if (avatar == null) return null;
            var a = avatar.GetComponent<Animator>();
            return a != null && a.avatar != null && a.avatar.isValid && a.avatar.isHuman ? a : null;
        }

        public static Transform Bone(Animator a, HumanBodyBones b) => a == null ? null : a.GetBoneTransform(b);

        private static float D(Animator a, HumanBodyBones x, HumanBodyBones y)
        {
            var p = Bone(a, x); var q = Bone(a, y);
            return p != null && q != null ? Vector3.Distance(p.position, q.position) : 0f;
        }

        private static float Pair(Animator a, HumanBodyBones l0, HumanBodyBones l1, HumanBodyBones r0, HumanBodyBones r1, out float asym)
        {
            float l = D(a, l0, l1), r = D(a, r0, r1);
            float mean = l > 0 && r > 0 ? (l + r) / 2 : Mathf.Max(l, r);
            asym = l > 0 && r > 0 ? Mathf.Abs(l - r) / mean : 0;
            return mean;
        }

        /// <summary>Measures the avatar as it stands in the scene (rest pose expected). Null if it is not a valid humanoid.</summary>
        public static Measurements Measure(GameObject avatar)
        {
            var a = HumanAnimator(avatar);
            if (a == null) return null;
            var root = avatar.transform;
            float ground = root.position.y;
            var m = new Measurements();
            m.UpperArm = Pair(a, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, out float a1);
            m.Forearm = Pair(a, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, out float a2);
            m.Thigh = Pair(a, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, out float l1);
            m.Shin = Pair(a, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, out float l2);
            m.ArmAsymmetry = Mathf.Max(a1, a2);
            m.LegAsymmetry = Mathf.Max(l1, l2);
            m.ShoulderWidth = D(a, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm);
            m.HipWidth = D(a, HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg);
            var neck = Bone(a, HumanBodyBones.Neck) != null ? HumanBodyBones.Neck : HumanBodyBones.Head;
            m.Torso = D(a, HumanBodyBones.Hips, neck);

            var feet = new[] { Bone(a, HumanBodyBones.LeftFoot), Bone(a, HumanBodyBones.RightFoot) };
            m.AnkleHeight = (feet[0].position.y + feet[1].position.y) / 2 - ground;
            float toe = 0; int toes = 0;
            foreach (var (f, t) in new[] { (feet[0], Bone(a, HumanBodyBones.LeftToes)), (feet[1], Bone(a, HumanBodyBones.RightToes)) })
            {
                if (t == null) continue;
                var d = t.position - f.position; d.y = 0;
                toe += d.magnitude; toes++;
            }

            var view = VrcSdk.ViewPosition(avatar);
            var le = Bone(a, HumanBodyBones.LeftEye); var re = Bone(a, HumanBodyBones.RightEye);
            if (view.HasValue) { m.EyeHeight = root.TransformPoint(view.Value).y - ground; m.EyeSource = "VRChat view position"; }
            else if (le != null && re != null) { m.EyeHeight = (le.position.y + re.position.y) / 2 - ground; m.EyeSource = "eye bones"; }
            else
            {
                // Without eyes: the head bone sits about 0.066 H below eye level in the reference body.
                var head = Bone(a, HumanBodyBones.Head);
                m.EyeHeight = (head.position.y - ground) * EyeRatio / (EyeRatio - 0.066f);
                m.EyeSource = "estimated from the head bone";
            }
            m.Height = m.EyeHeight / EyeRatio;
            // The toe bone sits at the ball of the foot, about 70 % of the foot length from the ankle.
            m.FootLength = toes > 0 ? toe / toes / 0.7f : 0.152f * m.Height;
            return m;
        }

        /// <summary>Digitigrade avatars usually map Foot well above the ground (on the ball of a long paw).</summary>
        public static string LegType(Measurements m) => m.AnkleHeight > 0.08f * m.Height ? "digitigrade" : "plantigrade";

        public static Dictionary<string, float> Scales(Measurements m) => new Dictionary<string, float>
        {
            ["armScale"] = (m.UpperArm + m.Forearm) / m.Height / ArmRatio,
            ["legScale"] = (m.Thigh + m.Shin) / m.Height / LegRatio,
            ["torsoScale"] = m.Torso / m.Height / TorsoRatio,
            ["shoulderScale"] = m.ShoulderWidth / m.Height / ShoulderRatio,
            ["hipScale"] = m.HipWidth / m.Height / HipRatio,
        };
    }
}
