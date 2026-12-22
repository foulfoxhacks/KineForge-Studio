// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace KineForge.CreatorSuite
{
    public sealed class Change
    {
        public string Kind, Path, Description;
        public bool Selected = true;
        public Change(string kind, string path, string description) { Kind = kind; Path = path; Description = description; }
    }

    public sealed class OptimizationResult
    {
        public GameObject Copy;
        public Analysis Before, After;
        public readonly List<string> Applied = new List<string>();
        public string Summary =>
            $"Missing scripts {Before.MissingScripts} → {After.MissingScripts}; 'Update When Offscreen' meshes {Before.OffscreenUpdates} → {After.OffscreenUpdates}; " +
            $"light probe anchors {Before.AnchorTargets} → {After.AnchorTargets}; transforms {Before.Transforms} → {After.Transforms}" +
            (Before.VrchatRankPc != null ? $"; VRChat rank (PC) {Before.VrchatRankPc} → {After.VrchatRankPc}" : "") +
            ". Triangles, materials and meshes are not changed by these steps.";
    }

    /// <summary>
    /// Proposes safe, reversible changes and applies the chosen ones to a duplicate of the avatar.
    /// The original object, its prefab and every asset stay untouched. Results are measured again,
    /// not estimated.
    /// </summary>
    public static class Optimizer
    {
        public static string PathOf(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) parts.Insert(0, x.name);
            return parts.Count == 0 ? "(root)" : string.Join("/", parts);
        }

        public static List<Transform> EmptyInactive(GameObject avatar) =>
            avatar.GetComponentsInChildren<Transform>(true)
                .Where(t => t != avatar.transform && !t.gameObject.activeSelf && t.childCount == 0 && t.GetComponents<Component>().Length == 1)
                .ToList();

        public static List<Change> Propose(GameObject avatar)
        {
            var list = new List<Change>();
            var root = avatar.transform;
            foreach (var t in avatar.GetComponentsInChildren<Transform>(true))
            {
                int n = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
                if (n > 0) list.Add(new Change("missing-script", PathOf(t, root), $"Remove {n} missing script component(s)"));
            }
            var skinned = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            foreach (var s in skinned.Where(x => x.updateWhenOffscreen))
                list.Add(new Change("offscreen", PathOf(s.transform, root), "Turn off 'Update When Offscreen'"));
            if (skinned.Length > 1 && skinned.Select(x => x.probeAnchor).Distinct().Count() > 1)
            {
                var anchor = AnchorFor(avatar);
                if (anchor != null) list.Add(new Change("anchor", PathOf(anchor, root), $"Use '{anchor.name}' as the light probe anchor of all {skinned.Length} skinned meshes"));
            }
            foreach (var t in EmptyInactive(avatar)) list.Add(new Change("empty", PathOf(t, root), "Delete disabled empty object"));
            return list;
        }

        private static Transform AnchorFor(GameObject avatar)
        {
            var a = AvatarRig.HumanAnimator(avatar);
            return a == null ? null : a.GetBoneTransform(HumanBodyBones.Chest) ?? a.GetBoneTransform(HumanBodyBones.Hips);
        }

        private static Transform Find(Transform root, string path) => path == "(root)" ? root : root.Find(path);

        /// <summary>Duplicates the avatar and applies the selected changes to the duplicate only.</summary>
        public static OptimizationResult ApplyToCopy(GameObject original, IEnumerable<Change> changes)
        {
            var res = new OptimizationResult { Before = AvatarAnalyzer.Analyze(original) };
            var copy = Object.Instantiate(original, original.transform.parent);
            copy.name = original.name + " (KineForge)";
            copy.transform.SetPositionAndRotation(original.transform.position, original.transform.rotation);
            Undo.RegisterCreatedObjectUndo(copy, "KineForge optimized copy");
            res.Copy = copy;
            var root = copy.transform;
            foreach (var c in changes.Where(x => x.Selected).OrderBy(x => x.Kind == "empty"))   // deletions last
            {
                var t = Find(root, c.Path);
                if (t == null) continue;
                switch (c.Kind)
                {
                    case "missing-script": GameObjectUtility.RemoveMonoBehavioursWithMissingScript(t.gameObject); break;
                    case "offscreen": t.GetComponent<SkinnedMeshRenderer>().updateWhenOffscreen = false; break;
                    case "anchor": foreach (var s in copy.GetComponentsInChildren<SkinnedMeshRenderer>(true)) s.probeAnchor = t; break;
                    case "empty": Object.DestroyImmediate(t.gameObject); break;
                    default: continue;
                }
                res.Applied.Add($"{c.Description} ({c.Path})");
            }
            res.After = AvatarAnalyzer.Analyze(copy);
            return res;
        }
    }
}
