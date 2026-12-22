// SPDX-License-Identifier: Apache-2.0
using System;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace KineForge.CreatorSuite
{
    /// <summary>
    /// Optional VRChat Avatars SDK access by reflection, so the suite compiles and runs in any
    /// Unity 2022.3 project. Every member returns "unknown" when the SDK is not installed.
    /// </summary>
    public static class VrcSdk
    {
        private static Type Find(string fullName) =>
            AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName, false)).FirstOrDefault(t => t != null);

        public static Type DescriptorType => Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
        public static bool Installed => DescriptorType != null;

        public static string Version
        {
            get
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.vrchat.avatars");
                return info != null ? info.version : (Installed ? "installed (version unknown)" : null);
            }
        }

        public static Component Descriptor(GameObject avatar)
        {
            var t = DescriptorType;
            return t == null || avatar == null ? null : avatar.GetComponent(t);
        }

        /// <summary>Eye position relative to the avatar root, from the descriptor.</summary>
        public static Vector3? ViewPosition(GameObject avatar)
        {
            var d = Descriptor(avatar);
            if (d == null) return null;
            var f = d.GetType().GetField("ViewPosition", BindingFlags.Public | BindingFlags.Instance);
            return f != null ? (Vector3?)(Vector3)f.GetValue(d) : null;
        }

        public static int CountComponents(GameObject avatar, string fullTypeName)
        {
            var t = Find(fullTypeName);
            return t == null ? -1 : avatar.GetComponentsInChildren(t, true).Length;
        }

        /// <summary>Why the last PerformanceRank call returned null (shown in diagnostics and tests).</summary>
        public static string LastRankError { get; private set; } = "";

        /// <summary>The SDK's own overall performance rank (as in its Builder panel), or null.</summary>
        public static string PerformanceRank(GameObject avatar, bool mobile)
        {
            LastRankError = "";
            try
            {
                var statsType = Find("VRC.SDKBase.Validation.Performance.Stats.AvatarPerformanceStats");
                var perfType = Find("VRC.SDKBase.Validation.Performance.AvatarPerformance");
                var catType = Find("VRC.SDKBase.Validation.Performance.AvatarPerformanceCategory");
                if (statsType == null || perfType == null || catType == null || Descriptor(avatar) == null)
                {
                    LastRankError = $"SDK types not found (stats {statsType != null}, performance {perfType != null}, category {catType != null})";
                    return null;
                }
                var stats = Activator.CreateInstance(statsType, new object[] { mobile });   // not the (Type, bool nonPublic) overload
                var calc = perfType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "CalculatePerformanceStats" && m.GetParameters().Length == 4);
                if (calc == null) { LastRankError = "CalculatePerformanceStats(4) not found"; return null; }
                calc.Invoke(null, new object[] { avatar.name, avatar, stats, mobile });
                var get = statsType.GetMethods().FirstOrDefault(m => m.Name == "GetPerformanceRatingForCategory" && m.GetParameters().Length == 1);
                if (get == null) { LastRankError = "GetPerformanceRatingForCategory not found"; return null; }
                return get.Invoke(stats, new[] { Enum.Parse(catType, "Overall") })?.ToString();
            }
            catch (Exception e) when (e is TargetInvocationException || e is MissingMethodException || e is ArgumentException || e is AmbiguousMatchException)
            {
                LastRankError = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
                return null;
            }
        }
    }
}
