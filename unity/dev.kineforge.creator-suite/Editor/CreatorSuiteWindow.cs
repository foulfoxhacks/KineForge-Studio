// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace KineForge.CreatorSuite
{
    public sealed class CreatorSuiteWindow : EditorWindow
    {
        public static readonly string[] Sections =
            { "Overview", "Avatar Analysis", "Rig Mapping", "Tracking Preparation", "Optimization", "Calibration", "Export", "Diagnostics", "Package Information" };

        [SerializeField] private GameObject _avatar;
        [SerializeField] private int _section;
        [SerializeField] private string _preset = "standard";
        [SerializeField] private string _profileName = "";
        [SerializeField] private float _knee = 155, _hipForward = 135, _spine = 40, _shoulder = 0.045f;
        [SerializeField] private bool _customLimits;
        [SerializeField] private int _diagPort = 9020;
        private Analysis _analysis;
        private List<Change> _changes;
        private OptimizationResult _lastResult;
        private Json.Obj _imported;
        private List<string> _importNotes = new List<string>();
        private string _message = "";
        private Vector2 _scroll;
        private readonly LiveDiagnostics _live = new LiveDiagnostics();

        [MenuItem("Tools/KineForge/Creator Suite")]
        public static void Open() => GetWindow<CreatorSuiteWindow>("KineForge Creator Suite").minSize = new Vector2(520, 420);

        private void OnEnable() { SceneView.duringSceneGui += DrawScene; EditorApplication.update += Tick; }
        private void OnDisable() { SceneView.duringSceneGui -= DrawScene; EditorApplication.update -= Tick; _live.Stop(); }
        private long _seen;
        private void Tick() { if (_live.Running && _live.Packets != _seen) { _seen = _live.Packets; Repaint(); SceneView.RepaintAll(); } }

        public void SetAvatar(GameObject avatar)
        {
            _avatar = avatar;
            _analysis = avatar != null ? AvatarAnalyzer.Analyze(avatar) : null;
            _changes = avatar != null ? Optimizer.Propose(avatar) : null;
            _lastResult = null;
            if (avatar != null)
            {
                _profileName = AvatarProfile.Clean(avatar.name);
                if (_analysis.Measurements != null) _preset = AvatarProfile.SuggestPreset(_analysis.Measurements);
            }
        }

        public Json.Obj Constraints()
        {
            if (!_customLimits) return AvatarProfile.PresetConstraints(_preset);
            var c = new Json.Obj();
            c["kneeMaxFlexionDeg"] = (double)_knee; c["hipFlexionDeg"] = (double)_hipForward; c["spineMaxBendDeg"] = (double)_spine; c["shoulderGirdle"] = (double)_shoulder;
            return c;
        }

        private void OnGUI()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            var picked = (GameObject)EditorGUILayout.ObjectField(_avatar, typeof(GameObject), true, GUILayout.MinWidth(200));
            if (picked != _avatar) SetAvatar(picked);
            if (GUILayout.Button("Use selection", EditorStyles.toolbarButton, GUILayout.Width(90)) && Selection.activeGameObject != null) SetAvatar(Selection.activeGameObject);
            if (GUILayout.Button("Analyse again", EditorStyles.toolbarButton, GUILayout.Width(90))) SetAvatar(_avatar);
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            _section = GUILayout.SelectionGrid(_section, Sections, 1, GUILayout.Width(160));
            EditorGUILayout.BeginVertical();
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.LabelField(Sections[_section], EditorStyles.boldLabel);
            switch (_section)
            {
                case 0: Overview(); break;
                case 1: AnalysisSection(); break;
                case 2: RigMapping(); break;
                case 3: Tracking(); break;
                case 4: Optimization(); break;
                case 5: Calibration(); break;
                case 6: Export(); break;
                case 7: Diagnostics(); break;
                case 8: PackageInfo(); break;
            }
            if (_message.Length > 0) EditorGUILayout.HelpBox(_message, MessageType.None);
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
        }

        private bool NeedAvatar()
        {
            if (_avatar != null && _analysis != null) return true;
            EditorGUILayout.HelpBox("Drag your avatar (the object with the Animator / VRC Avatar Descriptor) into the field above.", MessageType.Info);
            return false;
        }

        private void Overview()
        {
            EditorGUILayout.HelpBox("Prepares a humanoid avatar for full-body tracking with KineForge. Analysis is read only; optimization works on a copy after you confirm.", MessageType.None);
            if (!NeedAvatar()) return;
            EditorGUILayout.LabelField("Errors", _analysis.Count(Severity.Error).ToString());
            EditorGUILayout.LabelField("Warnings", _analysis.Count(Severity.Warning).ToString());
            EditorGUILayout.LabelField("Recommendations", _analysis.Count(Severity.Recommendation).ToString());
            var m = _analysis.Measurements;
            if (m != null)
            {
                EditorGUILayout.LabelField("Equivalent height", $"{m.Height:0.00} m ({m.EyeSource})");
                EditorGUILayout.LabelField("Leg type", AvatarRig.LegType(m));
                EditorGUILayout.LabelField("Suggested preset", AvatarProfile.SuggestPreset(m));
            }
            if (_analysis.VrchatRankPc != null) EditorGUILayout.LabelField("VRChat rank (SDK)", $"{_analysis.VrchatRankPc} PC · {_analysis.VrchatRankMobile} mobile");
        }

        private void AnalysisSection()
        {
            if (!NeedAvatar()) return;
            foreach (var sev in new[] { Severity.Error, Severity.Warning, Severity.Recommendation, Severity.Info })
                foreach (var f in _analysis.Findings.Where(x => x.Severity == sev))
                {
                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.HelpBox(f.Message, sev == Severity.Error ? MessageType.Error : sev == Severity.Warning ? MessageType.Warning : MessageType.Info);
                    if (f.Target != null && GUILayout.Button("Select", GUILayout.Width(52))) { Selection.activeObject = f.Target; EditorGUIUtility.PingObject(f.Target); }
                    EditorGUILayout.EndHorizontal();
                }
            if (GUILayout.Button("Copy report to clipboard"))
                EditorGUIUtility.systemCopyBuffer = string.Join("\n", _analysis.Findings.Select(f => f.ToString()));
        }

        private void RigMapping()
        {
            if (!NeedAvatar()) return;
            var a = AvatarRig.HumanAnimator(_avatar);
            if (a == null) { EditorGUILayout.HelpBox("Not a valid humanoid rig.", MessageType.Error); return; }
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var b = (HumanBodyBones)i;
                var t = a.GetBoneTransform(b);
                bool req = HumanTrait.RequiredBone(HumanTrait.BoneName.ToList().IndexOf(b.ToString()) is int k && k >= 0 ? k : 0);
                if (t == null && i >= (int)HumanBodyBones.LeftThumbProximal && i <= (int)HumanBodyBones.RightLittleDistal) continue;
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(b + (req ? " *" : ""), GUILayout.Width(170));
                if (t != null) EditorGUILayout.ObjectField(t, typeof(Transform), true);
                else EditorGUILayout.LabelField("(not mapped)");
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.LabelField("* required by Unity's humanoid rig. Fingers are listed only when mapped.", EditorStyles.miniLabel);
        }

        private void Tracking()
        {
            if (!NeedAvatar()) return;
            foreach (var p in TrackingPreparation.Points(_avatar))
                EditorGUILayout.LabelField(p.Joint, p.Present ? $"{p.Bone} at ({p.Position.x:0.00}, {p.Position.y:0.00}, {p.Position.z:0.00}) m · {p.Note}" : $"missing · {p.Note}");
            EditorGUILayout.HelpBox("Joints without a tracker are estimated by KineForge from the headset, controllers and the trackers you have. " +
                                    "In VRChat, stand straight in your tracker positions and use 'Calibrate FBT'. These points are saved in the avatar profile; the avatar itself is not changed.", MessageType.Info);
        }

        private void Optimization()
        {
            if (!NeedAvatar()) return;
            if (_changes == null || _changes.Count == 0) EditorGUILayout.HelpBox("Nothing to propose for this avatar.", MessageType.Info);
            else
            {
                EditorGUILayout.HelpBox("Chosen changes are applied to a duplicate named '<avatar> (KineForge)'. The original object, its prefab and all assets stay as they are.", MessageType.Info);
                foreach (var c in _changes) c.Selected = EditorGUILayout.ToggleLeft($"{c.Description} - {c.Path}", c.Selected);
                if (GUILayout.Button("Create optimized copy…") &&
                    EditorUtility.DisplayDialog("KineForge Creator Suite", $"Duplicate '{_avatar.name}' and apply {_changes.Count(x => x.Selected)} change(s) to the copy?", "Create copy", "Cancel"))
                {
                    _lastResult = Optimizer.ApplyToCopy(_avatar, _changes);
                    Selection.activeGameObject = _lastResult.Copy;
                }
            }
            if (_lastResult != null)
            {
                EditorGUILayout.LabelField("Last result (measured on the copy)", EditorStyles.boldLabel);
                EditorGUILayout.HelpBox(_lastResult.Summary, MessageType.None);
                foreach (var a in _lastResult.Applied) EditorGUILayout.LabelField("• " + a, EditorStyles.wordWrappedMiniLabel);
            }
        }

        private void Calibration()
        {
            if (!NeedAvatar()) return;
            int i = Array.IndexOf(AvatarProfile.Presets, _preset);
            _preset = AvatarProfile.Presets[EditorGUILayout.Popup("Proportion preset", Math.Max(0, i), AvatarProfile.Presets)];
            if (_analysis.Measurements != null)
            {
                foreach (var kv in AvatarRig.Scales(_analysis.Measurements)) EditorGUILayout.LabelField(kv.Key, $"{kv.Value:0.00} × reference");
                EditorGUILayout.HelpBox("KineForge applies these scales to the player's own height. The player's height is never taken from the avatar.", MessageType.None);
            }
            _customLimits = EditorGUILayout.ToggleLeft("Set joint limits myself (preset = custom)", _customLimits);
            using (new EditorGUI.DisabledScope(!_customLimits))
            {
                _knee = EditorGUILayout.Slider("Knee bend (°)", _knee, 60, 175);
                _hipForward = EditorGUILayout.Slider("Hip forward (°)", _hipForward, 45, 170);
                _spine = EditorGUILayout.Slider("Spine bend per segment (°)", _spine, 5, 90);
                _shoulder = EditorGUILayout.Slider("Shoulder reach (m)", _shoulder, 0, 0.12f);
            }
            if (_customLimits) _preset = "custom";
            EditorGUILayout.LabelField("Written to the profile", Json.Write(Constraints(), false), EditorStyles.wordWrappedLabel);
        }

        private void Export()
        {
            if (NeedAvatar())
            {
                _profileName = EditorGUILayout.TextField("Profile name", _profileName);
                EditorGUILayout.LabelField("Contains proportions, rig facts, tracker points and joint limits only.", EditorStyles.miniLabel);
                if (GUILayout.Button("Export KineForge Avatar Profile…"))
                {
                    var path = EditorUtility.SaveFilePanel("Export avatar profile", "", AvatarProfile.Clean(_profileName) + AvatarProfile.Extension, "json");
                    if (!string.IsNullOrEmpty(path))
                    {
                        try { AvatarProfile.Save(AvatarProfile.Build(_avatar, _profileName, _preset, Constraints()), path); _message = "Saved. In KineForge Studio: Profiles → Apply avatar profile."; }
                        catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is InvalidOperationException) { _message = "Export failed: " + e.Message; }
                    }
                }
            }
            EditorGUILayout.Space();
            if (GUILayout.Button("Open and check a profile…"))
            {
                var path = EditorUtility.OpenFilePanel("Open avatar profile", "", "json");
                if (!string.IsNullOrEmpty(path)) LoadProfile(File.ReadAllText(path));
            }
            if (_imported != null)
            {
                EditorGUILayout.LabelField("Profile", $"{_imported["name"]} · preset {_imported["preset"]}");
                foreach (var n in _importNotes) EditorGUILayout.HelpBox(n, MessageType.Warning);
                if (_importNotes.Count == 0) EditorGUILayout.HelpBox("Valid. Proportions match the selected avatar within 5 %.", MessageType.Info);
            }
        }

        public void LoadProfile(string text)
        {
            _importNotes = new List<string>();
            try
            {
                _imported = AvatarProfile.Load(text);
                if (_avatar != null && AvatarRig.Measure(_avatar) is Measurements m)
                    _importNotes.AddRange(AvatarProfile.Compare(AvatarProfile.MeasurementsOf(_imported), m).Select(x => "Differs from the selected avatar: " + x));
                _preset = Json.Str(_imported, "preset") ?? _preset;
            }
            catch (InvalidDataException e) { _imported = null; _message = "Not loaded: " + e.Message; }
        }

        private void Diagnostics()
        {
            EditorGUILayout.HelpBox("Shows the skeleton KineForge is sending, next to your avatar in the Scene view. In KineForge Studio, VRChat OSC page → Generic OSC output: enable it with host 127.0.0.1 and the port below. Nothing is sent from Unity.", MessageType.Info);
            _diagPort = EditorGUILayout.IntField("Port", _diagPort);
            if (!_live.Running) { if (GUILayout.Button("Start listening on 127.0.0.1")) _live.Start(_diagPort); }
            else if (GUILayout.Button("Stop")) _live.Stop();
            if (_live.Error.Length > 0) EditorGUILayout.HelpBox(_live.Error, MessageType.Error);
            if (!_live.Running) return;
            double age = (DateTime.UtcNow - _live.LastPacket).TotalSeconds;
            EditorGUILayout.LabelField("Packets", _live.Packets == 0 ? "none yet" : $"{_live.Packets} · last {age:0.0} s ago");
            var j = _live.Snapshot();
            for (int i = 0; i < j.Length; i++)
                if (j[i].Valid) EditorGUILayout.LabelField(LiveDiagnostics.Joints[i], $"({j[i].Position.x:0.00}, {j[i].Position.y:0.00}, {j[i].Position.z:0.00}) · {j[i].Confidence * 100:0} %");
        }

        private void DrawScene(SceneView view)
        {
            if (!_live.Running) return;
            var j = _live.Snapshot();
            var origin = _avatar != null ? _avatar.transform.position : Vector3.zero;
            for (int i = 0; i < j.Length; i++)
            {
                if (!j[i].Valid) continue;
                Handles.color = Color.Lerp(new Color(0.9f, 0.4f, 0.35f), new Color(0.55f, 0.36f, 0.96f), j[i].Confidence);
                Handles.SphereHandleCap(0, origin + j[i].Position, Quaternion.identity, 0.03f, EventType.Repaint);
                int p = LiveDiagnostics.Parent[i];
                if (p >= 0 && j[p].Valid) Handles.DrawLine(origin + j[i].Position, origin + j[p].Position);
            }
        }

        private void PackageInfo()
        {
            EditorGUILayout.LabelField("Package", "dev.kineforge.creator-suite " + AvatarProfile.PackageVersion);
            EditorGUILayout.LabelField("Avatar profile schema", AvatarProfile.SchemaVersion.ToString());
            EditorGUILayout.LabelField("Unity", Application.unityVersion);
            EditorGUILayout.LabelField("VRChat Avatars SDK", VrcSdk.Version ?? "not installed (optional)");
            EditorGUILayout.LabelField("License", "Apache-2.0");
            if (GUILayout.Button("Documentation")) Application.OpenURL("https://github.com/foulfoxhacks/KineForge-Studio/blob/main/docs/creator-suite.md");
        }
    }
}
