// 体型・位置調整：ボーンの拡大縮小（MA Scale Adjuster）を一覧でいじる＋左右同時、体型プリセット、髪などの位置を細かく動かすパッド
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KaihenKit.Core;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.Body
{
    public partial class BodyWindow : EditorWindow
    {
        static readonly string[] TabNames = { "✨ かんたん体型", "🦴 ボーンごと（くわしく）", "✋ 位置調整パッド" };

        static readonly (string group, HumanBodyBones[] bones)[] Groups =
        {
            ("体幹", new[] { HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck, HumanBodyBones.Head }),
            ("腕", new[] { HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand }),
            ("脚", new[] { HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes }),
        };

        static readonly Dictionary<HumanBodyBones, HumanBodyBones> Mirror = new Dictionary<HumanBodyBones, HumanBodyBones>
        {
            { HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder }, { HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm },
            { HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm }, { HumanBodyBones.LeftHand, HumanBodyBones.RightHand },
            { HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg }, { HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg },
            { HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot }, { HumanBodyBones.LeftToes, HumanBodyBones.RightToes },
        };

        static readonly string[] BoneNamesJa =
        {
            "腰 (Hips)", "背骨 (Spine)", "胸 (Chest)", "上胸 (UpperChest)", "首 (Neck)", "頭 (Head)"
        };

        static readonly string[] StepNames = { "0.5mm", "1mm", "5mm", "1cm" };
        static readonly float[] Steps = { 0.0005f, 0.001f, 0.005f, 0.01f };
        const string LegacyPresetFile = "ProjectSettings/KaihenKit_BodyPresets.json";

        /// <summary>体型プリセットは全プロジェクト共通（%LOCALAPPDATA%/AssetCatalogTool）</summary>
        static string PresetFile
        {
            get
            {
                try
                {
                    string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AssetCatalogTool");
                    Directory.CreateDirectory(d);
                    string f = Path.Combine(d, "body_presets.json");
                    if (!File.Exists(f) && File.Exists(LegacyPresetFile)) File.Copy(LegacyPresetFile, f);
                    return f;
                }
                catch
                {
                    return LegacyPresetFile;
                }
            }
        }

        [Serializable]
        class BoneScale
        {
            public string path;
            public Vector3 scale;
        }

        [Serializable]
        class Preset
        {
            public string name;
            public List<BoneScale> bones = new List<BoneScale>();
        }

        [Serializable]
        class PresetData
        {
            public List<Preset> presets = new List<Preset>();
        }

        GameObject _avatar;
        Animator _anim;
        int _tab;
        bool _mirror = true;
        bool _axis;
        Vector2 _scroll;
        readonly List<Transform> _extra = new List<Transform>();
        PresetData _presets;
        string _presetName = "体型1";
        int _step = 1;
        bool _worldSpace;
        static Vector3 s_copyPos, s_copyRot, s_copyScale;
        static bool s_hasCopy;

        [MenuItem(KitUtil.MenuRoot + "体型・位置調整", priority = 50)]
        static void Open()
        {
            var w = GetWindow<BodyWindow>();
            w.titleContent = new GUIContent("体型・位置調整");
            w.minSize = new Vector2(360, 320);
            if (w._avatar == null) w.SetAvatar(KitUtil.GuessAvatar());
        }

        void SetAvatar(GameObject a)
        {
            _avatar = a;
            _anim = a != null ? a.GetComponent<Animator>() : null;
            _extra.Clear();
            if (_anim != null && _anim.isHuman)
            {
                // 胸・お尻など、よく使う非ヒューマノイドのボーンを名前で探す
                var chest = _anim.GetBoneTransform(HumanBodyBones.UpperChest) ?? _anim.GetBoneTransform(HumanBodyBones.Chest);
                var hips = _anim.GetBoneTransform(HumanBodyBones.Hips);
                foreach (var t in a.GetComponentsInChildren<Transform>(true))
                {
                    if (t.parent != chest && t.parent != hips) continue;
                    if (KitUtil.HasAny(t.name, new[] { "breast", "bust", "oppai", "胸", "butt", "hip_", "尻" }) && !_extra.Contains(t)) _extra.Add(t);
                }
            }
        }

        void OnSelectionChange()
        {
            Repaint();
        }

        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                var a = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
                if (EditorGUI.EndChangeCheck()) SetAvatar(a != null ? KitUtil.FindAvatarRoot(a) : null);
                if (GUILayout.Button("選択中", GUILayout.Width(52)) && Selection.activeGameObject != null)
                    SetAvatar(KitUtil.FindAvatarRoot(Selection.activeGameObject));
            }
            _tab = GUILayout.Toolbar(_tab, TabNames, GUILayout.Height(24));
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            if (_tab == 0) DrawEasy();
            else if (_tab == 1) DrawScale();
            else DrawPad();
            EditorGUILayout.EndScrollView();
        }

        // ═════════════ 体型 ═════════════
        static ModularAvatarScaleAdjuster Adjuster(Transform t)
        {
            return t == null ? null : t.GetComponent<ModularAvatarScaleAdjuster>();
        }

        static Vector3 ScaleOf(Transform t)
        {
            var a = Adjuster(t);
            return a != null ? a.Scale : Vector3.one;
        }

        static void SetScale(Transform t, Vector3 s)
        {
            if (t == null) return;
            var a = Adjuster(t);
            if (a == null)
            {
                if ((s - Vector3.one).sqrMagnitude < 1e-8f) return;
                a = Undo.AddComponent<ModularAvatarScaleAdjuster>(t.gameObject);
            }
            Undo.RecordObject(a, "体型");
            a.Scale = s;
            EditorUtility.SetDirty(a);
        }

        Transform MirrorOf(Transform t)
        {
            if (_anim == null || !_anim.isHuman) return null;
            foreach (var kv in Mirror)
            {
                if (_anim.GetBoneTransform(kv.Key) == t) return _anim.GetBoneTransform(kv.Value);
                if (_anim.GetBoneTransform(kv.Value) == t) return _anim.GetBoneTransform(kv.Key);
            }
            // 名前で左右を探す（Breast_L ↔ Breast_R など）
            string n = t.name;
            string[][] pairs = { new[] { "_L", "_R" }, new[] { ".L", ".R" }, new[] { "Left", "Right" }, new[] { "_l", "_r" }, new[] { "左", "右" } };
            foreach (var p in pairs)
            {
                string other = null;
                if (n.Contains(p[0])) other = n.Replace(p[0], p[1]);
                else if (n.Contains(p[1])) other = n.Replace(p[1], p[0]);
                if (other == null || t.parent == null) continue;
                var o = t.parent.Find(other);
                if (o != null) return o;
            }
            return null;
        }

        void BoneRow(string label, Transform t)
        {
            if (t == null) return;
            var s = ScaleOf(t);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(label, EditorStyles.label, GUILayout.Width(130))) { Selection.activeTransform = t; EditorGUIUtility.PingObject(t); }
                EditorGUI.BeginChangeCheck();
                Vector3 ns = s;
                if (_axis)
                {
                    ns = EditorGUILayout.Vector3Field(GUIContent.none, s);
                }
                else
                {
                    float u = EditorGUILayout.Slider((s.x + s.y + s.z) / 3f, 0.5f, 1.5f);
                    if (Mathf.Abs(u - (s.x + s.y + s.z) / 3f) > 1e-5f) ns = new Vector3(u, u, u);
                }
                if (EditorGUI.EndChangeCheck())
                {
                    SetScale(t, ns);
                    if (_mirror) SetScale(MirrorOf(t), ns);
                }
                if (GUILayout.Button("1", EditorStyles.miniButton, GUILayout.Width(20)))
                {
                    SetScale(t, Vector3.one);
                    if (_mirror) SetScale(MirrorOf(t), Vector3.one);
                }
            }
        }

        void DrawScale()
        {
            if (_avatar == null) { EditorGUILayout.HelpBox("アバターを指定してください。", MessageType.Info); return; }
            if (_anim == null || !_anim.isHuman) { EditorGUILayout.HelpBox("ヒューマノイドの Animator が見つかりません。", MessageType.Warning); return; }

            EditorGUILayout.HelpBox("MA Scale Adjuster でボーンの大きさを変えます。子ボーンや服には影響しない（その部分だけ太く・細く）非破壊の方法です。", MessageType.None);
            using (new EditorGUILayout.HorizontalScope())
            {
                _mirror = EditorGUILayout.ToggleLeft("左右同時", _mirror, GUILayout.Width(80));
                _axis = EditorGUILayout.ToggleLeft("XYZ別に", _axis, GUILayout.Width(80));
            }

            foreach (var g in Groups)
            {
                GUILayout.Label(g.group, EditorStyles.boldLabel);
                for (int i = 0; i < g.bones.Length; i++)
                {
                    var b = g.bones[i];
                    string label = g.group == "体幹" ? BoneNamesJa[i] : b.ToString().Replace("Left", "").Replace("Upper", "上").Replace("Lower", "下") + (_mirror ? "（左右）" : "（左）");
                    BoneRow(label, _anim.GetBoneTransform(b));
                    if (!_mirror && Mirror.ContainsKey(b)) BoneRow(label.Replace("（左）", "（右）"), _anim.GetBoneTransform(Mirror[b]));
                }
            }
            GUILayout.Label("そのほか（胸・お尻など）", EditorStyles.boldLabel);
            foreach (var t in _extra.ToList()) BoneRow(t.name, t);
            using (new EditorGUILayout.HorizontalScope())
            {
                var add = (Transform)EditorGUILayout.ObjectField("ボーンを追加", null, typeof(Transform), true);
                if (add != null && !_extra.Contains(add)) _extra.Add(add);
            }

            GUILayout.Space(6);
            GUILayout.Label("体型プリセット", EditorStyles.boldLabel);
            LoadPresets();
            using (new EditorGUILayout.HorizontalScope())
            {
                _presetName = EditorGUILayout.TextField(_presetName);
                if (GUILayout.Button("今の体型を保存", GUILayout.Width(110))) SavePreset(_presetName);
            }
            foreach (var p in _presets.presets.ToList())
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(p.name + "（" + p.bones.Count + "）");
                    if (GUILayout.Button("適用", GUILayout.Width(50))) ApplyPreset(p);
                    if (GUILayout.Button("×", GUILayout.Width(22)))
                    {
                        _presets.presets.Remove(p);
                        WritePresets();
                    }
                }
            }
            if (GUILayout.Button("全部リセット（Scale Adjuster を外す）"))
            {
                if (EditorUtility.DisplayDialog("体型", "このアバターの Scale Adjuster を全部外しますか？", "外す", "やめる"))
                    foreach (var a in _avatar.GetComponentsInChildren<ModularAvatarScaleAdjuster>(true)) Undo.DestroyObjectImmediate(a);
            }
        }

        void LoadPresets()
        {
            if (_presets != null) return;
            try
            {
                _presets = File.Exists(PresetFile) ? JsonUtility.FromJson<PresetData>(File.ReadAllText(PresetFile)) : null;
            }
            catch
            {
                _presets = null;
            }
            if (_presets == null) _presets = new PresetData();
        }

        void WritePresets()
        {
            try
            {
                File.WriteAllText(PresetFile, JsonUtility.ToJson(_presets, true));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[体型] プリセットを保存できませんでした: " + ex.Message);
            }
        }

        void SavePreset(string name)
        {
            var p = new Preset { name = string.IsNullOrEmpty(name) ? "体型" : name };
            foreach (var a in _avatar.GetComponentsInChildren<ModularAvatarScaleAdjuster>(true))
                p.bones.Add(new BoneScale { path = KitUtil.RelativePath(a.transform, _avatar.transform), scale = a.Scale });
            _presets.presets.RemoveAll(x => x.name == p.name);
            _presets.presets.Add(p);
            WritePresets();
            ShowNotification(new GUIContent("保存しました"));
        }

        void ApplyPreset(Preset p)
        {
            foreach (var a in _avatar.GetComponentsInChildren<ModularAvatarScaleAdjuster>(true))
                if (!p.bones.Any(b => b.path == KitUtil.RelativePath(a.transform, _avatar.transform)))
                    SetScale(a.transform, Vector3.one);
            int missing = 0;
            foreach (var b in p.bones)
            {
                var t = _avatar.transform.Find(b.path);
                if (t == null) { missing++; continue; }
                SetScale(t, b.scale);
            }
            ShowNotification(new GUIContent(missing > 0 ? "適用しました（見つからないボーン " + missing + " 個）" : "適用しました"));
        }

        // ═════════════ 位置調整パッド ═════════════
        void DrawPad()
        {
            var t = Selection.activeTransform;
            EditorGUILayout.HelpBox("Hierarchy で動かしたい物（髪・アクセなど）を選んでください。ボタン1回で決まった量だけ動きます（Undo 可）。\n" +
                                    "向きはアバターから見た「上下・左右・前後」です。", MessageType.None);
            if (t == null) { EditorGUILayout.HelpBox("何も選択されていません。", MessageType.Info); return; }

            GUILayout.Label(t.name, EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("1回の量", GUILayout.Width(50));
                _step = GUILayout.Toolbar(_step, StepNames);
            }
            _worldSpace = EditorGUILayout.ToggleLeft("ワールド座標で動かす（オフ: アバターの向き基準）", _worldSpace);

            var basis = _worldSpace || _avatar == null ? Quaternion.identity : _avatar.transform.rotation;
            float st = Steps[_step];
            using (new EditorGUILayout.HorizontalScope())
            {
                PadButton("↑ 上", t, basis * Vector3.up * st);
                PadButton("↓ 下", t, basis * Vector3.down * st);
                PadButton("← 左", t, basis * Vector3.left * st);
                PadButton("→ 右", t, basis * Vector3.right * st);
                PadButton("前へ", t, basis * Vector3.forward * st);
                PadButton("後ろへ", t, basis * Vector3.back * st);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                RotButton("前に傾ける", t, basis * Vector3.right, 1f);
                RotButton("後ろに傾ける", t, basis * Vector3.right, -1f);
                RotButton("左回り", t, basis * Vector3.up, -1f);
                RotButton("右回り", t, basis * Vector3.up, 1f);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("1% 大きく")) { Undo.RecordObject(t, "位置調整"); t.localScale *= 1.01f; }
                if (GUILayout.Button("1% 小さく")) { Undo.RecordObject(t, "位置調整"); t.localScale /= 1.01f; }
            }

            GUILayout.Space(6);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("位置・回転・大きさをコピー"))
                {
                    s_copyPos = t.localPosition; s_copyRot = t.localEulerAngles; s_copyScale = t.localScale; s_hasCopy = true;
                }
                using (new EditorGUI.DisabledScope(!s_hasCopy))
                {
                    if (GUILayout.Button("貼り付け"))
                    {
                        foreach (var x in Selection.transforms)
                        {
                            Undo.RecordObject(x, "位置調整");
                            x.localPosition = s_copyPos; x.localEulerAngles = s_copyRot; x.localScale = s_copyScale;
                        }
                    }
                }
            }
            using (new EditorGUI.DisabledScope(!PrefabUtility.IsPartOfPrefabInstance(t)))
            {
                if (GUILayout.Button("Prefab の元の位置に戻す"))
                {
                    PrefabUtility.RevertObjectOverride(t, InteractionMode.UserAction);
                }
            }
            EditorGUILayout.HelpBox("髪を動かすと、髪がアバターの「バウンズ（表示範囲の箱）」からはみ出して、角度によって消えることがあります。\n" +
                                    "その場合は Tools > 改変キット > バウンズ・明るさ統一 で直せます。", MessageType.None);
        }

        static void PadButton(string label, Transform t, Vector3 worldDelta)
        {
            if (!GUILayout.Button(label, GUILayout.Height(28))) return;
            foreach (var x in Selection.transforms)
            {
                Undo.RecordObject(x, "位置調整");
                x.position += worldDelta;
            }
        }

        static void RotButton(string label, Transform t, Vector3 axis, float deg)
        {
            if (!GUILayout.Button(label)) return;
            foreach (var x in Selection.transforms)
            {
                Undo.RecordObject(x, "位置調整");
                x.Rotate(axis, deg, Space.World);
            }
        }
    }
}
#endif
