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

        /// <summary>前の版の「ボーンごと」の体型プリセット（全プロジェクト共通。今は かんたん体型 のプリセットへ引っ越す）</summary>
        static string PresetFile
        {
            get
            {
                try
                {
                    string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AssetCatalogTool");
                    Directory.CreateDirectory(d);
                    string f = Path.Combine(d, "body_presets.json");
                    if (!File.Exists(f) && !File.Exists(Path.ChangeExtension(f, ".moved.json")) && File.Exists(LegacyPresetFile)) File.Copy(LegacyPresetFile, f);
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
            public string name = "";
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
            EndCompare(); // the avatar being left keeps its shape
            _avatar = a;
            _anim = a != null ? a.GetComponent<Animator>() : null;
            _extra.Clear();
            if (_anim != null && _anim.isHuman)
            {
                // 胸・お尻など、よく使う非ヒューマノイドのボーンを名前で探す（Breast_root の下の Breast_L/R のように深くても）
                foreach (var t in FindExtraBones(true).Concat(FindExtraBones(false)))
                    if (!_extra.Contains(t)) _extra.Add(t);
            }
        }

        /// <summary>大きさのスライダー（0.5〜1.5。範囲外の値が入っていても切り詰めない）</summary>
        static float ScaleSlider(string label, float v)
        {
            float min = Mathf.Min(0.5f, v), max = Mathf.Max(1.5f, v);
            return label == null ? EditorGUILayout.Slider(v, min, max) : EditorGUILayout.Slider(label, v, min, max);
        }

        static readonly string[] BreastWords = { "breast", "bust", "oppai", "chichi", "胸", "乳" };
        // 衣装やギミックが足した骨（コライダー・コンタクト・調整用など）は胸そのものではない
        static readonly string[] NotBodyWords = { "collider", "contact", "target", "constraint", "adjust", "inter_", "rotation", "physbone", "sender", "receiver" };
        // 「Breast_L」「Breast.R」「Left_Breast」など、胸そのものの骨の名前
        static readonly System.Text.RegularExpressions.Regex BreastExact = new System.Text.RegularExpressions.Regex(
            @"^((breast|bust|oppai|chichi)[\s_.\-]?(l|r|left|right)|(left|right)[\s_.\-]?(breast|bust))$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        static readonly string[] ButtWords = { "butt", "hip_", "尻", "oshiri", "ketsu", "glute" };
        static readonly string[] EndWords = { "end", "tip", "nub", "_null" };

        /// <summary>胸（breast=true）かお尻のボーン。左右のペアがあれば、いちばん浅いペアを選ぶ</summary>
        List<Transform> FindExtraBones(bool breast)
        {
            // 胸は、体の骨（衣装の骨は除く）の中の「Breast_L」「Breast_R」をそのまま使う
            if (breast)
            {
                var named = BodyBones().Where(t => t.name.Trim() == "Breast_L" || t.name.Trim() == "Breast_R").ToList();
                if (named.Count == 0)
                    named = BodyBones().Where(t => string.Equals(t.name.Trim(), "Breast_L", StringComparison.OrdinalIgnoreCase)
                                                   || string.Equals(t.name.Trim(), "Breast_R", StringComparison.OrdinalIgnoreCase)).ToList();
                if (named.Count > 0)
                {
                    // 同じ名前が何個かあれば、いちばん浅い物
                    return named.GroupBy(t => t.name.Trim().ToUpperInvariant())
                        .Select(g => g.OrderBy(Depth).First()).ToList();
                }
            }
            var root = breast
                ? (_anim.GetBoneTransform(HumanBodyBones.Chest) ?? _anim.GetBoneTransform(HumanBodyBones.UpperChest) ?? _anim.GetBoneTransform(HumanBodyBones.Spine))
                : _anim.GetBoneTransform(HumanBodyBones.Hips);
            if (root == null) return new List<Transform>();
            // 首・肩・腕（胸の場合）、背骨・脚（お尻の場合）の下は探さない
            var skip = (breast
                    ? new[] { HumanBodyBones.Neck, HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm }
                    : new[] { HumanBodyBones.Spine, HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg })
                .Select(b => _anim.GetBoneTransform(b)).Where(t => t != null).ToList();
            var words = breast ? BreastWords : ButtWords;
            var body = new HashSet<Transform>(BodyBones());
            var m = root.GetComponentsInChildren<Transform>(true)
                .Where(t => t != root && body.Contains(t) && !skip.Any(k => t.IsChildOf(k)))
                .Where(t => KitUtil.HasAny(t.name, words) && !KitUtil.HasAny(t.name, EndWords) && !KitUtil.HasAny(t.name, NotBodyWords))
                .ToList();
            if (m.Count == 0) return m;
            if (breast)
            {
                // 胸を大きくするのは基本 Breast_L / Breast_R。名前がぴったりの左右ペアがあれば、それを最優先にする
                var exact = m.Where(t => BreastExact.IsMatch(t.name.Trim())).ToList();
                var exactPaired = exact.Where(t => { var o = MirrorOf(t); return o != null && o != t && exact.Contains(o); }).ToList();
                if (exactPaired.Count > 0)
                {
                    int ed = exactPaired.Min(Depth);
                    return exactPaired.Where(t => Depth(t) == ed).ToList();
                }
            }
            var paired = m.Where(t => { var o = MirrorOf(t); return o != null && o != t && m.Contains(o); }).ToList();
            if (paired.Count > 0)
            {
                int d = paired.Min(Depth);
                return paired.Where(t => Depth(t) == d).ToList();
            }
            // ペアが無ければ、いちばん上の物
            return m.Where(t => !m.Any(o => o != t && t.IsChildOf(o))).ToList();
        }

        /// <summary>アバター本体の骨（Hips の下。着せた衣装の Merge Armature の骨は含めない）</summary>
        List<Transform> BodyBones()
        {
            var hips = _anim != null ? _anim.GetBoneTransform(HumanBodyBones.Hips) : null;
            if (hips == null) return new List<Transform>();
            var outfits = _avatar.GetComponentsInChildren<ModularAvatarMergeArmature>(true).Select(m => m.transform).ToList();
            return hips.GetComponentsInChildren<Transform>(true)
                .Where(t => !outfits.Any(o => t.IsChildOf(o)))
                .ToList();
        }

        void OnSelectionChange()
        {
            Repaint();
        }

        void OnGUI()
        {
            if (GUIUtility.hotControl == 0) _dragGroup = -1;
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
                bool managed = EasyManages(t);
                var lc = new GUIContent(managed ? label + " ＊" : label,
                    managed ? "かんたん体型でも変えている骨です。ここで変えた分は、かんたん体型の上に足されます（かんたん体型を動かしても消えません）" : null);
                if (GUILayout.Button(lc, EditorStyles.label, GUILayout.Width(130))) { Selection.activeTransform = t; EditorGUIUtility.PingObject(t); }
                EditorGUI.BeginChangeCheck();
                Vector3 ns = s;
                if (_axis)
                {
                    // 数値を打たずに済むよう、XYZ もそれぞれスライダーにする
                    using (new EditorGUILayout.VerticalScope())
                    {
                        float lw = EditorGUIUtility.labelWidth;
                        EditorGUIUtility.labelWidth = 14;
                        ns.x = ScaleSlider("X", s.x);
                        ns.y = ScaleSlider("Y", s.y);
                        ns.z = ScaleSlider("Z", s.z);
                        EditorGUIUtility.labelWidth = lw;
                    }
                }
                else
                {
                    float avg = (s.x + s.y + s.z) / 3f;
                    float u = ScaleSlider(null, avg);
                    if (Mathf.Abs(u - avg) > 1e-5f) ns = new Vector3(u, u, u);
                }
                var mt = _mirror ? MirrorOf(t) : null;
                if (EditorGUI.EndChangeCheck())
                    ManualEdit(new[] { t, mt }, () =>
                    {
                        SetScale(t, ns);
                        SetScale(mt, ns);
                    }, "体型");
                if (GUILayout.Button("1", EditorStyles.miniButton, GUILayout.Width(20)))
                    ManualEdit(new[] { t, mt }, () =>
                    {
                        SetScale(t, Vector3.one);
                        SetScale(mt, Vector3.one);
                    }, "体型");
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
            EditorGUILayout.HelpBox("体型プリセット（ここで変えた大きさも含めて保存できます）は「かんたん体型」タブにまとめました。", MessageType.None);
            if (GUILayout.Button("全部リセット（Scale Adjuster を外す）"))
            {
                if (EditorUtility.DisplayDialog("体型", "このアバターの Scale Adjuster を全部外しますか？", "外す", "やめる"))
                {
                    var all = _avatar.GetComponentsInChildren<ModularAvatarScaleAdjuster>(true);
                    ManualEdit(all.Select(a => a.transform), () =>
                    {
                        foreach (var a in all) Undo.DestroyObjectImmediate(a);
                    }, "体型");
                }
            }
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
                if (GUILayout.Button("1% 大きく")) ManualEdit(new[] { t }, () => { Undo.RecordObject(t, "位置調整"); t.localScale *= 1.01f; }, "位置調整");
                if (GUILayout.Button("1% 小さく")) ManualEdit(new[] { t }, () => { Undo.RecordObject(t, "位置調整"); t.localScale /= 1.01f; }, "位置調整");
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
                        ManualEdit(Selection.transforms, () =>
                        {
                            foreach (var x in Selection.transforms)
                            {
                                Undo.RecordObject(x, "位置調整");
                                x.localPosition = s_copyPos; x.localEulerAngles = s_copyRot; x.localScale = s_copyScale;
                            }
                        }, "位置調整");
                    }
                }
            }
            using (new EditorGUI.DisabledScope(!PrefabUtility.IsPartOfPrefabInstance(t)))
            {
                if (GUILayout.Button("Prefab の元の位置に戻す"))
                {
                    ManualEdit(new[] { t }, () => PrefabUtility.RevertObjectOverride(t, InteractionMode.UserAction), "位置調整");
                }
            }
            GUILayout.Space(6);
            DrawFollowOptions();
            EditorGUILayout.HelpBox("髪を動かすと、髪がアバターの「バウンズ（表示範囲の箱）」からはみ出して、角度によって消えることがあります。\n" +
                                    "その場合は Tools > 改変キット > バウンズ・明るさ統一 で直せます。", MessageType.None);
        }

        void PadButton(string label, Transform t, Vector3 worldDelta)
        {
            if (!GUILayout.Button(label, GUILayout.Height(28))) return;
            ManualEdit(Selection.transforms, () =>
            {
                foreach (var x in Selection.transforms)
                {
                    Undo.RecordObject(x, "位置調整");
                    x.position += worldDelta;
                }
            }, "位置調整");
        }

        void RotButton(string label, Transform t, Vector3 axis, float deg)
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
