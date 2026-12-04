// 表情ワークベンチ：スライダーで表情を作って .anim で保存。強さ違い・左右反転を一括で作り、フォルダの表情を顔サムネで一覧する
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.Expression
{
    public class ExpressionWorkbench : EditorWindow
    {
        static readonly string[] GroupNames = { "目", "口", "眉", "頬・その他", "全部" };
        static readonly string[][] GroupKeys =
        {
            new[] { "eye", "目", "まぶた", "瞼", "wink", "ウィンク", "blink", "まばたき", "瞳", "pupil", "iris", "highlight", "ハイライト", "じと", "ジト", "笑い目", "なごみ", "close" },
            new[] { "mouth", "口", "lip", "唇", "teeth", "tooth", "歯", "tongue", "舌", "smile", "にやり", "ω", "△", "□", "∧" },
            new[] { "brow", "眉", "まゆ" },
        };
        const string LockKey = "KaihenKit.Expr.Locks";
        const string FolderKey = "KaihenKit.Expr.Folder";
        const string WideKey = "KaihenKit.Expr.Wide";
        // Range for "beyond 100" mode. Unity applies weights outside 0-100 unless the project clamps them
        const float WideMin = -100f, WideMax = 200f;

        GameObject _avatar;
        SkinnedMeshRenderer _face;
        AnimationClip _loadClip;
        bool _loadAdd;
        float[] _base;
        int _group = 4;
        string _filter = "";
        bool _changedOnly;
        bool _hideVrc = true;
        bool _wide;
        string _locks;
        string _folder = "";
        string _clipName = "新しい表情";
        int _saveMode;
        Vector2 _scrollL, _scrollR;
        float _thumbSize = 96f;
        readonly Dictionary<string, Texture2D> _thumbs = new Dictionary<string, Texture2D>();
        List<string> _clips = new List<string>();
        string _loaded;

        static readonly string[] SaveModes = { "基準から変えたキーだけ", "0以外のキーをすべて" };

        [MenuItem(KitUtil.MenuRoot + "表情ワークベンチ", priority = 55)]
        static void Open()
        {
            var w = GetWindow<ExpressionWorkbench>();
            w.titleContent = new GUIContent("表情ワークベンチ");
            w.minSize = new Vector2(520, 360);
            if (w._avatar == null) w.SetAvatar(KitUtil.GuessAvatar());
        }

        /// <summary>アバターとアニメーションを指定して開き、そのシェイプキーを読み込む（フェイスビューアーから）</summary>
        public static void OpenWith(GameObject avatar, AnimationClip clip)
        {
            Open();
            var w = GetWindow<ExpressionWorkbench>();
            if (avatar != null && w._avatar != avatar) w.SetAvatar(avatar);
            if (w._face != null && w._base != null)
            {
                w._loadClip = clip;
                w.LoadFromClip(clip, false);
            }
        }

        void OnEnable()
        {
            _locks = EditorPrefs.GetString(LockKey, "vrc.,輪郭,contour,Contour,cheek_line");
            _wide = EditorPrefs.GetBool(WideKey, false);
        }

        void OnDisable()
        {
            foreach (var t in _thumbs.Values) if (t != null) DestroyImmediate(t);
            _thumbs.Clear();
        }

        void OnDestroy()
        {
            if (_face == null || _base == null || !IsChanged()) return;
            if (EditorUtility.DisplayDialog("表情ワークベンチ", "顔のシェイプキーを、開いたときの状態（基準）に戻しますか？", "戻す", "このまま"))
                ResetToBase();
        }

        void SetAvatar(GameObject a)
        {
            _avatar = a;
            SetFace(KitUtil.FindFaceMesh(a));
            _folder = EditorPrefs.GetString(FolderKey + "." + (a != null ? a.name : ""), a != null ? "Assets/Expressions_" + KitUtil.SafeFileName(a.name) : "");
            RefreshClips();
        }

        void SetFace(SkinnedMeshRenderer f)
        {
            _face = f;
            TakeBase();
        }

        void TakeBase()
        {
            if (_face == null || _face.sharedMesh == null) { _base = null; return; }
            int n = _face.sharedMesh.blendShapeCount;
            _base = new float[n];
            for (int i = 0; i < n; i++) _base[i] = _face.GetBlendShapeWeight(i);
        }

        bool IsChanged()
        {
            if (_face == null || _base == null) return false;
            for (int i = 0; i < _base.Length && i < _face.sharedMesh.blendShapeCount; i++)
                if (Mathf.Abs(_face.GetBlendShapeWeight(i) - _base[i]) > 0.01f) return true;
            return false;
        }

        void ResetToBase()
        {
            if (_face == null || _base == null) return;
            Undo.RecordObject(_face, "表情");
            for (int i = 0; i < _base.Length; i++) _face.SetBlendShapeWeight(i, _base[i]);
        }

        bool Locked(string name)
        {
            foreach (var k in (_locks ?? "").Split(','))
            {
                string t = k.Trim();
                if (t.Length > 0 && name.StartsWith(t, StringComparison.OrdinalIgnoreCase)) return true;
                if (t.Length > 1 && !t.EndsWith(".") && KitUtil.Has(name, t)) return true;
            }
            return false;
        }

        int GroupOf(string name)
        {
            for (int g = 0; g < GroupKeys.Length; g++)
                if (KitUtil.HasAny(name, GroupKeys[g])) return g;
            return 3;
        }

        // ═════════════ 画面 ═════════════
        void OnGUI()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    var a = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
                    if (EditorGUI.EndChangeCheck()) SetAvatar(a != null ? KitUtil.FindAvatarRoot(a) : null);
                    EditorGUI.BeginChangeCheck();
                    var f = (SkinnedMeshRenderer)EditorGUILayout.ObjectField(_face, typeof(SkinnedMeshRenderer), true, GUILayout.Width(150));
                    if (EditorGUI.EndChangeCheck()) SetFace(f);
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    _locks = EditorGUILayout.TextField(new GUIContent("触らないキー", "カンマ区切り。この文字を含むキーはロックされます（例: 輪郭）"), _locks);
                    if (EditorGUI.EndChangeCheck()) EditorPrefs.SetString(LockKey, _locks);
                }
            }
            if (_avatar == null || _face == null || _base == null)
            {
                EditorGUILayout.HelpBox("アバター（と顔のメッシュ）を指定してください。", MessageType.Info);
                return;
            }

            float leftW = Mathf.Max(280, position.width * 0.5f);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(leftW))) DrawSliders();
                using (new EditorGUILayout.VerticalScope()) DrawSaveAndGallery();
            }
        }

        void DrawSliders()
        {
            _group = GUILayout.Toolbar(_group, GroupNames, EditorStyles.toolbarButton);
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _filter = GUILayout.TextField(_filter, EditorStyles.toolbarSearchField);
                _changedOnly = GUILayout.Toggle(_changedOnly, "変えた物だけ", EditorStyles.toolbarButton, GUILayout.Width(74));
                _hideVrc = GUILayout.Toggle(_hideVrc, "vrc.を隠す", EditorStyles.toolbarButton, GUILayout.Width(64));
                EditorGUI.BeginChangeCheck();
                _wide = GUILayout.Toggle(_wide, new GUIContent("100超え", "スライダーを -100〜200 まで動かせるようにします（100 より強く、またはマイナスで逆向きに）"), EditorStyles.toolbarButton, GUILayout.Width(56));
                if (EditorGUI.EndChangeCheck()) EditorPrefs.SetBool(WideKey, _wide);
            }
            if (_wide)
            {
                if (PlayerSettings.legacyClampBlendShapeWeights)
                {
                    EditorGUILayout.HelpBox("このプロジェクトは、シェイプキーを 0〜100 で止める設定（Clamp BlendShapes）になっているので、100 を超えても形が変わりません。", MessageType.Warning);
                    if (GUILayout.Button("止める設定を外す（Project Settings > Player）"))
                        PlayerSettings.legacyClampBlendShapeWeights = false;
                }
                else
                    GUILayout.Label("100 を超えると形が崩れやすいです。キーによっては、マイナスで逆向きに動きます。", EditorStyles.wordWrappedMiniLabel);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("基準に戻す")) ResetToBase();
                if (GUILayout.Button(new GUIContent("今の顔を基準にする", "まばたき用などで最初から値が入っているキーを、基準として扱います"))) TakeBase();
            }
            DrawLoadFromClip();

            var mesh = _face.sharedMesh;
            _scrollL = EditorGUILayout.BeginScrollView(_scrollL);
            int shown = 0;
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string name = mesh.GetBlendShapeName(i);
                if (_hideVrc && name.StartsWith("vrc.")) continue;
                if (_group < 4 && GroupOf(name) != _group) continue;
                if (!string.IsNullOrEmpty(_filter) && !KitUtil.Has(name, _filter)) continue;
                float w = _face.GetBlendShapeWeight(i);
                bool changed = i < _base.Length && Mathf.Abs(w - _base[i]) > 0.01f;
                if (_changedOnly && !changed) continue;
                bool locked = Locked(name);
                var r = EditorGUILayout.BeginHorizontal();
                if (changed) EditorGUI.DrawRect(r, new Color(0.3f, 0.7f, 1f, 0.15f));
                using (new EditorGUI.DisabledScope(locked))
                {
                    GUILayout.Label(new GUIContent((locked ? "🔒" : "") + name, name), GUILayout.Width(150));
                    EditorGUI.BeginChangeCheck();
                    // Rows already outside 0-100 (e.g. loaded from an animation) always show the wide range
                    float lo = _wide || w < 0f ? WideMin : 0f, hi = _wide || w > 100f ? WideMax : 100f;
                    float nw = EditorGUILayout.Slider(w, lo, hi);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(_face, "表情");
                        _face.SetBlendShapeWeight(i, nw);
                    }
                }
                EditorGUILayout.EndHorizontal();
                shown++;
            }
            if (shown == 0) GUILayout.Label("該当するキーがありません", EditorStyles.centeredGreyMiniLabel);
            EditorGUILayout.EndScrollView();
        }

        void DrawSaveAndGallery()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("保存先", GUILayout.Width(40));
                    GUILayout.Label(_folder, EditorStyles.miniLabel);
                    if (GUILayout.Button("変更", GUILayout.Width(40)))
                    {
                        string abs = EditorUtility.OpenFolderPanel("表情の保存先", Directory.Exists(_folder) ? _folder : "Assets", "");
                        if (!string.IsNullOrEmpty(abs))
                        {
                            string rel = ToAssetPath(abs);
                            if (rel != null)
                            {
                                _folder = rel;
                                EditorPrefs.SetString(FolderKey + "." + _avatar.name, _folder);
                                RefreshClips();
                            }
                        }
                    }
                }
                _clipName = EditorGUILayout.TextField("名前", _clipName);
                _saveMode = EditorGUILayout.Popup("書き込むキー", _saveMode, SaveModes);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("💾 保存", GUILayout.Height(26))) SaveClip(_clipName, 1f, false);
                    if (GUILayout.Button(new GUIContent("強さ違い", "50% と 75% の版を作ります"), GUILayout.Height(26)))
                    {
                        SaveClip(_clipName + "_50", 0.5f, false);
                        SaveClip(_clipName + "_75", 0.75f, false);
                    }
                    if (GUILayout.Button(new GUIContent("左右反転", "_L と _R などのキーを入れ替えた版を作ります"), GUILayout.Height(26)))
                        SaveClip(_clipName + "_反転", 1f, true);
                }
                if (GUILayout.Button(new GUIContent("😐 いつもの顔を保存（基準の顔）",
                        "基準の顔（開いたとき、または「今の顔を基準にする」を押したときの顔）を「いつもの顔」として保存します。\n" +
                        "値が入っているキーと、フォルダ内の表情で動かすキーを全部書くので、表情から元の顔に戻すのに使えます。\n" +
                        "口パク・まばたき・vrc. のキーは、VRChat の動きを止めないよう書きません。"), GUILayout.Height(24)))
                    SaveDefaultFace("いつもの顔");
                if (GUILayout.Button(new GUIContent("フォルダ内の表情のキーをそろえる（WD OFF 向け）",
                        "どれかの表情で使っているキーを、全部の表情に基準の値で書き込みます。表情を切り替えたときに前の表情が残る問題を防ぎます。")))
                    AlignKeys();
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label("表情一覧 " + _clips.Count + " 個（クリックで読み込み）", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("サムネ更新", EditorStyles.toolbarButton, GUILayout.Width(64))) { ClearThumbs(); RefreshClips(); }
                _thumbSize = GUILayout.HorizontalSlider(_thumbSize, 64, 160, GUILayout.Width(50));
            }
            _scrollR = EditorGUILayout.BeginScrollView(_scrollR);
            float w = position.width - Mathf.Max(280, position.width * 0.5f) - 30;
            int cols = Mathf.Max(1, Mathf.FloorToInt(w / (_thumbSize + 6)));
            int made = 0;
            for (int i = 0; i < _clips.Count; i += cols)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int j = i; j < Mathf.Min(_clips.Count, i + cols); j++)
                    {
                        string p = _clips[j];
                        Texture2D tex;
                        if (!_thumbs.TryGetValue(p, out tex) && made < 4)
                        {
                            tex = RenderThumb(p);
                            _thumbs[p] = tex;
                            made++;
                        }
                        using (new EditorGUILayout.VerticalScope(GUILayout.Width(_thumbSize)))
                        {
                            var style = new GUIStyle(GUI.skin.button) { padding = new RectOffset(1, 1, 1, 1) };
                            if (_loaded == p) GUI.backgroundColor = new Color(0.5f, 0.8f, 1f);
                            if (GUILayout.Button(new GUIContent(tex, p), style, GUILayout.Width(_thumbSize), GUILayout.Height(_thumbSize)))
                            {
                                if (Event.current.button == 1) EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<AnimationClip>(p));
                                else LoadClip(p);
                            }
                            GUI.backgroundColor = Color.white;
                            GUILayout.Label(Path.GetFileNameWithoutExtension(p), EditorStyles.miniLabel, GUILayout.Width(_thumbSize));
                        }
                    }
                }
            }
            if (made > 0) Repaint(); // 少しずつ撮影する
            EditorGUILayout.EndScrollView();
        }

        static string ToAssetPath(string abs)
        {
            abs = abs.Replace('\\', '/');
            string root = Application.dataPath.Replace('\\', '/');
            if (abs == root) return "Assets";
            if (abs.StartsWith(root + "/", StringComparison.Ordinal)) return "Assets" + abs.Substring(root.Length);
            return null;
        }

        // ═════════════ 保存・読み込み ═════════════
        string FacePath()
        {
            return KitUtil.RelativePath(_face.transform, _avatar.transform);
        }

        string MirrorName(string name, HashSet<string> all)
        {
            string[][] pairs = { new[] { "_L", "_R" }, new[] { ".L", ".R" }, new[] { "_l", "_r" }, new[] { "Left", "Right" }, new[] { "左", "右" }, new[] { "L_", "R_" } };
            foreach (var p in pairs)
            {
                string other = null;
                if (name.Contains(p[0])) other = name.Replace(p[0], p[1]);
                else if (name.Contains(p[1])) other = name.Replace(p[1], p[0]);
                if (other != null && all.Contains(other)) return other;
            }
            return name;
        }

        void SaveClip(string name, float strength, bool mirror)
        {
            if (string.IsNullOrEmpty(_folder)) return;
            KitUtil.EnsureFolder(_folder);
            string path = _folder + "/" + KitUtil.SafeFileName(name) + ".anim";
            if (File.Exists(path) && !EditorUtility.DisplayDialog("表情ワークベンチ", Path.GetFileName(path) + " は既にあります。上書きしますか？", "上書き", "やめる")) return;

            var mesh = _face.sharedMesh;
            var all = new HashSet<string>(Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName));
            var values = new Dictionary<string, float>();
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string n = mesh.GetBlendShapeName(i);
                if (n.StartsWith("vrc.") || Locked(n)) continue;
                float w = _face.GetBlendShapeWeight(i);
                float b = _base[i];
                bool use = _saveMode == 0 ? Mathf.Abs(w - b) > 0.01f : Mathf.Abs(w) > 0.01f;
                if (!use) continue;
                float v = b + (w - b) * strength;
                values[mirror ? MirrorName(n, all) : n] = Mathf.Clamp(v, WideMin, WideMax);
            }
            if (values.Count == 0)
            {
                ShowNotification(new GUIContent("基準から変えたキーがありません"));
                return;
            }

            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            bool isNew = clip == null;
            if (isNew) clip = new AnimationClip();
            else clip.ClearCurves();
            string fp = FacePath();
            foreach (var kv in values)
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(fp, typeof(SkinnedMeshRenderer), "blendShape." + kv.Key),
                    AnimationCurve.Constant(0f, 1f / 60f, kv.Value));
            if (isNew) AssetDatabase.CreateAsset(clip, path);
            else EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssets();
            _thumbs.Remove(path);
            RefreshClips();
            _loaded = path;
            ShowNotification(new GUIContent(Path.GetFileName(path) + " を保存しました（" + values.Count + " キー）"));
        }

        /// <summary>Shape keys VRChat itself drives on this mesh (lip sync visemes, blink / look up / look down)</summary>
        HashSet<string> VrcDrivenShapes()
        {
            var res = new HashSet<string>();
            var desc = _avatar != null ? _avatar.GetComponent("VRCAvatarDescriptor") : null;
            if (desc == null || _face == null || _face.sharedMesh == null) return res;
            var so = new SerializedObject(desc);
            var vm = so.FindProperty("VisemeSkinnedMesh");
            var vs = so.FindProperty("VisemeBlendShapes");
            if (vm != null && vm.objectReferenceValue == _face && vs != null && vs.isArray)
                for (int i = 0; i < vs.arraySize; i++)
                {
                    var n = vs.GetArrayElementAtIndex(i).stringValue;
                    if (!string.IsNullOrEmpty(n)) res.Add(n);
                }
            var em = so.FindProperty("customEyeLookSettings.eyelidsSkinnedMesh");
            var es = so.FindProperty("customEyeLookSettings.eyelidsBlendshapes");
            if (em != null && em.objectReferenceValue == _face && es != null && es.isArray)
                for (int i = 0; i < es.arraySize; i++)
                {
                    int idx = es.GetArrayElementAtIndex(i).intValue;
                    if (idx >= 0 && idx < _face.sharedMesh.blendShapeCount) res.Add(_face.sharedMesh.GetBlendShapeName(idx));
                }
            return res;
        }

        /// <summary>
        /// Saves the base face as a clip: keys that are not 0, plus every key the folder's expressions move (so it resets them).
        /// Skips vrc.*, locked keys, and the keys VRChat drives (lip sync / blink), so those keep working.
        /// </summary>
        void SaveDefaultFace(string name)
        {
            if (string.IsNullOrEmpty(_folder)) return;
            KitUtil.EnsureFolder(_folder);
            string path = _folder + "/" + KitUtil.SafeFileName(name) + ".anim";
            if (File.Exists(path) && !EditorUtility.DisplayDialog("表情ワークベンチ", Path.GetFileName(path) + " は既にあります。上書きしますか？", "上書き", "やめる")) return;

            var mesh = _face.sharedMesh;
            var driven = VrcDrivenShapes();
            RefreshClips();
            var used = new HashSet<string>();
            foreach (var p in _clips)
                if (p != path)
                    foreach (var k in ReadClip(p).Keys) used.Add(k);

            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            bool isNew = clip == null;
            if (isNew) clip = new AnimationClip();
            else clip.ClearCurves();
            string fp = FacePath();
            int n = 0;
            for (int i = 0; i < mesh.blendShapeCount && i < _base.Length; i++)
            {
                string key = mesh.GetBlendShapeName(i);
                if (key.StartsWith("vrc.") || Locked(key) || driven.Contains(key)) continue;
                if (Mathf.Abs(_base[i]) <= 0.01f && !used.Contains(key)) continue;
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(fp, typeof(SkinnedMeshRenderer), "blendShape." + key),
                    AnimationCurve.Constant(0f, 1f / 60f, Mathf.Clamp(_base[i], WideMin, WideMax)));
                n++;
            }
            if (n == 0)
            {
                if (isNew) DestroyImmediate(clip);
                ShowNotification(new GUIContent("書き込むキーがありません（基準の顔がすべて 0 で、フォルダに表情もありません）"));
                return;
            }
            if (isNew) AssetDatabase.CreateAsset(clip, path);
            else EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssets();
            _thumbs.Remove(path);
            RefreshClips();
            _loaded = path;
            ShowNotification(new GUIContent(Path.GetFileName(path) + " を保存しました（" + n + " キー）"));
        }

        Dictionary<string, float> ReadClip(string path) => ReadClip(AssetDatabase.LoadAssetAtPath<AnimationClip>(path));

        /// <summary>アニメーションの顔のシェイプキーを読む。顔メッシュ宛てのキーがあればそれだけ、無ければ全メッシュ分</summary>
        Dictionary<string, float> ReadClip(AnimationClip clip)
        {
            var result = new Dictionary<string, float>();
            if (clip == null) return result;
            var all = AnimationUtility.GetCurveBindings(clip)
                .Where(b => b.type == typeof(SkinnedMeshRenderer) && b.propertyName.StartsWith("blendShape.")).ToList();
            string facePath = _face != null && _avatar != null ? KitUtil.RelativePath(_face.transform, _avatar.transform) : null;
            if (facePath != null && all.Any(b => b.path == facePath)) all = all.Where(b => b.path == facePath).ToList();
            foreach (var b in all)
            {
                var c = AnimationUtility.GetEditorCurve(clip, b);
                if (c == null) continue;
                result[b.propertyName.Substring("blendShape.".Length)] = c.Evaluate(0f);
            }
            return result;
        }

        void ApplyValues(Dictionary<string, float> values)
        {
            var mesh = _face.sharedMesh;
            for (int i = 0; i < _base.Length && i < mesh.blendShapeCount; i++) _face.SetBlendShapeWeight(i, _base[i]);
            foreach (var kv in values)
            {
                int idx = mesh.GetBlendShapeIndex(kv.Key);
                if (idx >= 0) _face.SetBlendShapeWeight(idx, kv.Value);
            }
        }

        /// <summary>どこにあるアニメーションでも、そのシェイプキーを今の顔に読み込む（add = 今の顔に足す）</summary>
        void LoadFromClip(AnimationClip clip, bool add)
        {
            if (clip == null || _face == null) return;
            var values = ReadClip(clip);
            var mesh = _face.sharedMesh;
            var missing = values.Keys.Where(k => mesh.GetBlendShapeIndex(k) < 0).ToList();
            Undo.RecordObject(_face, "アニメーションから読み込み");
            if (add)
            {
                foreach (var kv in values)
                {
                    int idx = mesh.GetBlendShapeIndex(kv.Key);
                    if (idx >= 0) _face.SetBlendShapeWeight(idx, kv.Value);
                }
            }
            else ApplyValues(values);
            _clipName = clip.name;
            // 保存先フォルダの中のアニメーションなら上書き保存の対象にする。外の物（ショップの物など）は上書きしない
            string path = AssetDatabase.GetAssetPath(clip);
            _loaded = path.StartsWith(_folder + "/") ? path : null;
            var msg = clip.name + " から " + (values.Count - missing.Count) + " 個のシェイプキーを読み込みました";
            if (missing.Count > 0)
            {
                msg += "（この顔に無いもの " + missing.Count + " 個は飛ばしました）";
                Debug.Log("[表情ワークベンチ] 顔に無いシェイプキー: " + string.Join(", ", missing));
            }
            ShowNotification(new GUIContent(msg));
        }

        void DrawLoadFromClip()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("アニメーションから読み込む", EditorStyles.miniBoldLabel, GUILayout.Width(150));
                    _loadAdd = GUILayout.Toolbar(_loadAdd ? 1 : 0, new[] { "置き換え", "今の顔に足す" }, EditorStyles.miniButton) == 1;
                }
                var r = GUILayoutUtility.GetRect(0, 26, GUILayout.ExpandWidth(true));
                EditorGUI.BeginChangeCheck();
                var clip = (AnimationClip)EditorGUI.ObjectField(r, _loadClip, typeof(AnimationClip), false);
                if (EditorGUI.EndChangeCheck() && clip != null)
                {
                    _loadClip = clip;
                    LoadFromClip(clip, _loadAdd);
                }
                GUILayout.Label("表情アニメーション（ショップの物やフェイスビューアーからも）をここへドラッグすると、そのシェイプキーがスライダーに入ります。直して別名で保存できます。",
                    EditorStyles.wordWrappedMiniLabel);
            }
        }

        void LoadClip(string path)
        {
            Undo.RecordObject(_face, "表情読み込み");
            ApplyValues(ReadClip(path));
            _clipName = Path.GetFileNameWithoutExtension(path);
            _loaded = path;
        }

        void AlignKeys()
        {
            RefreshClips();
            if (_clips.Count == 0) return;
            var union = new HashSet<string>();
            var data = _clips.ToDictionary(p => p, ReadClip);
            foreach (var d in data.Values) foreach (var k in d.Keys) union.Add(k);
            var mesh = _face.sharedMesh;
            string fp = FacePath();
            int added = 0;
            foreach (var kv in data)
            {
                var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(kv.Key);
                if (clip == null) continue;
                foreach (var k in union)
                {
                    if (kv.Value.ContainsKey(k)) continue;
                    int idx = mesh.GetBlendShapeIndex(k);
                    float v = idx >= 0 && idx < _base.Length ? _base[idx] : 0f;
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(fp, typeof(SkinnedMeshRenderer), "blendShape." + k),
                        AnimationCurve.Constant(0f, 1f / 60f, v));
                    added++;
                }
                EditorUtility.SetDirty(clip);
            }
            AssetDatabase.SaveAssets();
            ShowNotification(new GUIContent(_clips.Count + " 個の表情に、足りないキーを " + added + " 件書き込みました"));
        }

        void RefreshClips()
        {
            _clips.Clear();
            if (string.IsNullOrEmpty(_folder) || !AssetDatabase.IsValidFolder(_folder)) return;
            _clips = AssetDatabase.FindAssets("t:AnimationClip", new[] { _folder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => Path.GetDirectoryName(p).Replace('\\', '/') == _folder)
                .OrderBy(p => p).ToList();
        }

        void ClearThumbs()
        {
            foreach (var t in _thumbs.Values) if (t != null) DestroyImmediate(t);
            _thumbs.Clear();
        }

        Texture2D RenderThumb(string path)
        {
            var anim = _avatar.GetComponent<Animator>();
            Transform head = anim != null && anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Head) : null;
            if (head == null) return null;
            var current = new float[_face.sharedMesh.blendShapeCount];
            for (int i = 0; i < current.Length; i++) current[i] = _face.GetBlendShapeWeight(i);
            try
            {
                ApplyValues(ReadClip(path));
                return IconCapture.CaptureFace(_avatar, 160, new Color(0.18f, 0.18f, 0.2f, 1f));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[表情ワークベンチ] サムネを作れませんでした: " + ex.Message);
                return null;
            }
            finally
            {
                for (int i = 0; i < current.Length; i++) _face.SetBlendShapeWeight(i, current[i]);
            }
        }
    }
}
#endif
