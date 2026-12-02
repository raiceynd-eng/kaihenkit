// マテリアル：アバターのマテリアルを一覧して、テクスチャの差し替え・MatCap・設定の一括コピー・改変用コピーをする
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.MaterialTool
{
    public partial class MaterialWindow : EditorWindow
    {
        static readonly string[] TabNames = { "🖼 テクスチャ差し替え", "🎨 MatCap", "📋 設定の一括コピー", "🗂 一覧・改変用コピー" };

        class MatRow
        {
            public Material mat;
            public bool on;
            public List<Renderer> users = new List<Renderer>();
        }

        GameObject _avatar;
        int _tab;
        List<MatRow> _mats = new List<MatRow>();
        string _filter = "";
        Vector2 _scrollL, _scrollR;
        float _thumb = 64f;

        // MatCap
        List<Texture2D> _matcaps = new List<Texture2D>();
        string _matcapSearch = "";
        int _slot;
        bool _matcapScanned;

        // 一括コピー
        Material _source;
        string _propFilter = "";
        readonly HashSet<string> _props = new HashSet<string>();

        [MenuItem(KitUtil.MenuRoot + "マテリアル・テクスチャ", priority = 40)]
        static void Open()
        {
            var w = GetWindow<MaterialWindow>();
            w.titleContent = new GUIContent("マテリアル");
            w.minSize = new Vector2(480, 300);
            if (w._avatar == null) w._avatar = KitUtil.GuessAvatar();
            w.Scan();
        }

        void OnFocus()
        {
            if (_avatar != null && _mats.Count == 0) Scan();
        }

        GameObject _folderFor;
        string _folderCache;

        /// <summary>Folder for this avatar's material copies (separate per avatar, even when names match). Cached per avatar</summary>
        string MaterialFolder()
        {
            if (_folderFor != _avatar || _folderCache == null)
            {
                _folderFor = _avatar;
                _folderCache = KitUtil.AvatarAssetPath(_avatar, n => KitUtil.GeneratedDir + "/Materials/" + n);
            }
            return _folderCache;
        }

        void Scan()
        {
            _folderCache = null; // the avatar's materials may have changed
            var prevOn = new HashSet<Material>(_mats.Where(m => m.on).Select(m => m.mat));
            _mats.Clear();
            if (_avatar == null) return;
            var map = new Dictionary<Material, MatRow>();
            foreach (var r in _avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (r.CompareTag("EditorOnly")) continue;
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null) continue;
                    MatRow row;
                    if (!map.TryGetValue(m, out row)) map[m] = row = new MatRow { mat = m, on = prevOn.Contains(m) };
                    if (!row.users.Contains(r)) row.users.Add(r);
                }
            }
            _mats = map.Values.OrderBy(m => m.users[0].name).ThenBy(m => m.mat.name).ToList();
        }

        IEnumerable<MatRow> Filtered()
        {
            if (string.IsNullOrEmpty(_filter)) return _mats;
            return _mats.Where(m => KitUtil.Has(m.mat.name, _filter) || m.users.Any(u => KitUtil.Has(u.name, _filter)) || KitUtil.Has(m.mat.shader.name, _filter));
        }

        static string ShaderKind(Material m)
        {
            string s = m.shader != null ? m.shader.name : "";
            if (KitUtil.Has(s, "liltoon")) return "lilToon";
            if (KitUtil.Has(s, "poiyomi")) return "Poiyomi";
            return s.Split('/').Last();
        }

        static List<string> TexProps(Material m, Func<string, bool> pred)
        {
            var list = new List<string>();
            var sh = m.shader;
            if (sh == null) return list;
            int n = sh.GetPropertyCount();
            for (int i = 0; i < n; i++)
            {
                if (sh.GetPropertyType(i) != UnityEngine.Rendering.ShaderPropertyType.Texture) continue;
                string name = sh.GetPropertyName(i);
                if (pred(name)) list.Add(name);
            }
            return list;
        }

        static List<string> MatcapSlots(Material m)
        {
            return TexProps(m, n => KitUtil.Has(n, "matcap") && !KitUtil.Has(n, "mask") && !KitUtil.Has(n, "blendmask"));
        }

        /// <summary>MatCap を使う設定（_UseMatCap など）を ON にする</summary>
        static void EnableMatcap(Material m, string texProp)
        {
            var sh = m.shader;
            int n = sh.GetPropertyCount();
            bool second = texProp.Contains("2nd") || texProp.Contains("2");
            for (int i = 0; i < n; i++)
            {
                var t = sh.GetPropertyType(i);
                if (t != UnityEngine.Rendering.ShaderPropertyType.Float && t != UnityEngine.Rendering.ShaderPropertyType.Range) continue;
                string name = sh.GetPropertyName(i);
                if (!KitUtil.Has(name, "matcap")) continue;
                if (!(KitUtil.Has(name, "use") || KitUtil.Has(name, "enable"))) continue;
                bool nameSecond = name.Contains("2nd") || name.Contains("2");
                if (nameSecond != second) continue;
                m.SetFloat(name, 1f);
            }
        }

        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                _avatar = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
                if (EditorGUI.EndChangeCheck()) { if (_avatar != null) _avatar = KitUtil.FindAvatarRoot(_avatar); Scan(); }
                if (GUILayout.Button("選択中", GUILayout.Width(52)) && Selection.activeGameObject != null)
                {
                    _avatar = KitUtil.FindAvatarRoot(Selection.activeGameObject);
                    Scan();
                }
                if (GUILayout.Button("再読込", GUILayout.Width(52))) Scan();
            }
            _tab = GUILayout.Toolbar(_tab, TabNames, GUILayout.Height(24));
            if (_avatar == null) { EditorGUILayout.HelpBox("アバターを指定してください。", MessageType.Info); return; }

            float leftW = Mathf.Max(220, position.width * 0.42f);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(leftW)))
                    DrawMaterialList();
                using (new EditorGUILayout.VerticalScope())
                {
                    if (_tab == 0) DrawTextureSwap();
                    else if (_tab == 1) DrawMatcap();
                    else if (_tab == 2) DrawCopy();
                    else DrawDuplicate();
                }
            }
        }

        void DrawMaterialList()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _filter = GUILayout.TextField(_filter, EditorStyles.toolbarSearchField);
                if (GUILayout.Button("全選択", EditorStyles.toolbarButton, GUILayout.Width(44))) foreach (var m in Filtered()) m.on = true;
                if (GUILayout.Button("解除", EditorStyles.toolbarButton, GUILayout.Width(34))) foreach (var m in _mats) m.on = false;
            }
            GUILayout.Label("マテリアル " + _mats.Count + " 個（選択 " + _mats.Count(m => m.on) + "）　※クリックでInspectorに表示", EditorStyles.miniLabel);
            _scrollL = EditorGUILayout.BeginScrollView(_scrollL);
            int i = 0;
            foreach (var m in Filtered())
            {
                var r = EditorGUILayout.BeginHorizontal(GUILayout.Height(34));
                bool isSrc = _tab == 0 && _swapSrc != null && m.mat == _swapSrc;
                if (isSrc) EditorGUI.DrawRect(r, new Color(SrcColor.r, SrcColor.g, SrcColor.b, 0.22f));
                else if (m.on) EditorGUI.DrawRect(r, new Color(0.3f, 0.6f, 1f, 0.2f));
                else if (i % 2 == 0) EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.06f));

                i++;
                m.on = EditorGUILayout.Toggle(m.on, GUILayout.Width(16));
                var tex = AssetPreview.GetAssetPreview(m.mat) ?? AssetPreview.GetMiniThumbnail(m.mat);
                GUILayout.Label(tex, GUILayout.Width(32), GUILayout.Height(32));
                using (new EditorGUILayout.VerticalScope())
                {
                    if (GUILayout.Button(m.mat.name, EditorStyles.label)) { Selection.activeObject = m.mat; }
                    GUILayout.Label(ShaderKind(m.mat) + "　" + string.Join(", ", m.users.Select(u => u.name).Take(2).ToArray()) + (m.users.Count > 2 ? " …" : ""), EditorStyles.miniLabel);
                }
                EditorGUILayout.EndHorizontal();
                // テクスチャ差し替えでは、どれが「元」でどれが「先」か札を付ける（行の右端）
                if (_tab == 0 && Event.current.type == EventType.Repaint)
                {
                    if (isSrc) Badge(new Rect(r.xMax - 24, r.y + 9, 22, 16), "元", SrcColor);
                    else if (m.on) Badge(new Rect(r.xMax - 24, r.y + 9, 22, 16), "先", DstColor);
                }
            }
            EditorGUILayout.EndScrollView();
            if (AssetPreview.IsLoadingAssetPreviews()) Repaint();
        }

        // ───── MatCap ─────
        void ScanMatcaps()
        {
            _matcapScanned = true;
            var set = new HashSet<string>();
            foreach (var q in new[] { "matcap t:Texture2D", "マットキャップ t:Texture2D", "mc_ t:Texture2D" })
                foreach (var g in AssetDatabase.FindAssets(q)) set.Add(AssetDatabase.GUIDToAssetPath(g));
            // フォルダ名に matcap を含むもの
            foreach (var g in AssetDatabase.FindAssets("t:Texture2D"))
            {
                string p = AssetDatabase.GUIDToAssetPath(g);
                if (KitUtil.Has(p, "/matcap") || KitUtil.Has(p, "matcap/")) set.Add(p);
            }
            _matcaps = set.Where(p => p.StartsWith("Assets/", StringComparison.Ordinal) || p.StartsWith("Packages/", StringComparison.Ordinal))
                .Select(p => AssetDatabase.LoadAssetAtPath<Texture2D>(p)).Where(t => t != null)
                .OrderBy(t => t.name).ToList();
        }

        void DrawMatcap()
        {
            if (!_matcapScanned) ScanMatcaps();
            var sel = _mats.Where(m => m.on).ToList();
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _matcapSearch = GUILayout.TextField(_matcapSearch, EditorStyles.toolbarSearchField);
                _slot = GUILayout.Toolbar(_slot, new[] { "1つ目", "2つ目" }, EditorStyles.toolbarButton, GUILayout.Width(100));
                if (GUILayout.Button("再検索", EditorStyles.toolbarButton, GUILayout.Width(44))) ScanMatcaps();
                _thumb = GUILayout.HorizontalSlider(_thumb, 40, 120, GUILayout.Width(50));
            }
            if (sel.Count == 0)
            {
                EditorGUILayout.HelpBox("左でマテリアルを選んでから、MatCap をクリックすると差し替わります（すぐ見た目に反映・Undo 可）。\n" +
                                        "※Poiyomi はシェーダーをロック中だと反映されません（Unlock してから）。", MessageType.Info);
            }
            else
            {
                var slots = sel.Select(m => MatcapSlots(m.mat)).ToList();
                GUILayout.Label("選択中 " + sel.Count + " 個 ／ MatCap の差し込み口があるもの " + slots.Count(s => s.Count > _slot), EditorStyles.miniLabel);
                var cur = sel.Select((m, i) => slots[i].Count > _slot ? m.mat.GetTexture(slots[i][_slot]) : null).FirstOrDefault(t => t != null);
                if (cur != null) GUILayout.Label("今の MatCap: " + cur.name, EditorStyles.miniLabel);
            }

            var list = string.IsNullOrEmpty(_matcapSearch) ? _matcaps : _matcaps.Where(t => KitUtil.Has(t.name, _matcapSearch) || KitUtil.Has(AssetDatabase.GetAssetPath(t), _matcapSearch)).ToList();
            GUILayout.Label("プロジェクト内の MatCap " + list.Count + " 枚（名前かフォルダに matcap を含む画像）", EditorStyles.miniLabel);
            _scrollR = EditorGUILayout.BeginScrollView(_scrollR);
            float w = position.width - Mathf.Max(220, position.width * 0.42f) - 30;
            int cols = Mathf.Max(1, Mathf.FloorToInt(w / (_thumb + 6)));
            for (int i = 0; i < list.Count; i += cols)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int j = i; j < Mathf.Min(list.Count, i + cols); j++)
                    {
                        var t = list[j];
                        using (new EditorGUILayout.VerticalScope(GUILayout.Width(_thumb)))
                        {
                            if (GUILayout.Button(new GUIContent(AssetPreview.GetAssetPreview(t) ?? (Texture)t, AssetDatabase.GetAssetPath(t)), GUILayout.Width(_thumb), GUILayout.Height(_thumb)))
                                ApplyMatcap(t, sel);
                            GUILayout.Label(t.name, EditorStyles.miniLabel, GUILayout.Width(_thumb));
                        }
                    }
                }
            }
            EditorGUILayout.EndScrollView();
            using (new EditorGUILayout.HorizontalScope())
            {
                var add = (Texture2D)EditorGUILayout.ObjectField("ほかの画像を使う", null, typeof(Texture2D), false);
                if (add != null) ApplyMatcap(add, sel);
            }
        }

        void ApplyMatcap(Texture2D tex, List<MatRow> sel)
        {
            if (sel.Count == 0) { ShowNotification(new GUIContent("先に左でマテリアルを選んでください")); return; }
            int n = 0;
            Undo.RecordObjects(sel.Select(m => (UnityEngine.Object)m.mat).ToArray(), "MatCap 差し替え");
            foreach (var m in sel)
            {
                var slots = MatcapSlots(m.mat);
                if (slots.Count <= _slot) continue;
                m.mat.SetTexture(slots[_slot], tex);
                EnableMatcap(m.mat, slots[_slot]);
                EditorUtility.SetDirty(m.mat);
                n++;
            }
            ShowNotification(new GUIContent(n + " 個のマテリアルに設定しました"));
        }

        // ───── 一括コピー ─────
        void DrawCopy()
        {
            EditorGUILayout.HelpBox("「コピー元」の設定のうち、チェックした項目だけを、左で選んだマテリアルにコピーします。\n影の色・明るさの下限・輪郭線・リムライトなどを、ショップの違う衣装間でそろえるのに便利です。", MessageType.None);
            _source = (Material)EditorGUILayout.ObjectField("コピー元", _source, typeof(Material), false);
            if (_source == null || _source.shader == null) return;

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _propFilter = GUILayout.TextField(_propFilter, EditorStyles.toolbarSearchField);
                if (GUILayout.Button("解除", EditorStyles.toolbarButton, GUILayout.Width(34))) _props.Clear();
            }
            var sh = _source.shader;
            _scrollR = EditorGUILayout.BeginScrollView(_scrollR);
            int n = sh.GetPropertyCount();
            for (int i = 0; i < n; i++)
            {
                if ((sh.GetPropertyFlags(i) & UnityEngine.Rendering.ShaderPropertyFlags.HideInInspector) != 0) continue;
                string name = sh.GetPropertyName(i);
                string desc = sh.GetPropertyDescription(i);
                if (!string.IsNullOrEmpty(_propFilter) && !KitUtil.Has(name, _propFilter) && !KitUtil.Has(desc, _propFilter)) continue;
                bool on = _props.Contains(name);
                bool nv = EditorGUILayout.ToggleLeft(new GUIContent(desc + "  (" + name + ")  = " + Describe(_source, sh, i)), on);
                if (nv && !on) _props.Add(name);
                if (!nv && on) _props.Remove(name);
            }
            EditorGUILayout.EndScrollView();

            var targets = _mats.Where(m => m.on && m.mat != _source).Select(m => m.mat).ToList();
            using (new EditorGUI.DisabledScope(targets.Count == 0 || _props.Count == 0))
            {
                if (GUILayout.Button("選んだ " + targets.Count + " 個に、" + _props.Count + " 項目をコピー", GUILayout.Height(28)))
                {
                    Undo.RecordObjects(targets.ToArray(), "マテリアル設定コピー");
                    int copied = 0;
                    foreach (var t in targets)
                    {
                        foreach (var p in _props)
                        {
                            if (!t.HasProperty(p)) continue;
                            int idx = sh.FindPropertyIndex(p);
                            switch (sh.GetPropertyType(idx))
                            {
                                case UnityEngine.Rendering.ShaderPropertyType.Color: t.SetColor(p, _source.GetColor(p)); break;
                                case UnityEngine.Rendering.ShaderPropertyType.Vector: t.SetVector(p, _source.GetVector(p)); break;
                                case UnityEngine.Rendering.ShaderPropertyType.Float:
                                case UnityEngine.Rendering.ShaderPropertyType.Range: t.SetFloat(p, _source.GetFloat(p)); break;
                                case UnityEngine.Rendering.ShaderPropertyType.Texture: t.SetTexture(p, _source.GetTexture(p)); break;
                                case UnityEngine.Rendering.ShaderPropertyType.Int: t.SetInteger(p, _source.GetInteger(p)); break;
                            }
                            copied++;
                        }
                        EditorUtility.SetDirty(t);
                    }
                    ShowNotification(new GUIContent(copied + " 件コピーしました"));
                }
            }
        }

        static string Describe(Material m, Shader sh, int i)
        {
            string p = sh.GetPropertyName(i);
            switch (sh.GetPropertyType(i))
            {
                case UnityEngine.Rendering.ShaderPropertyType.Color: return "#" + ColorUtility.ToHtmlStringRGBA(m.GetColor(p));
                case UnityEngine.Rendering.ShaderPropertyType.Vector: return m.GetVector(p).ToString("0.##");
                case UnityEngine.Rendering.ShaderPropertyType.Float:
                case UnityEngine.Rendering.ShaderPropertyType.Range: return m.GetFloat(p).ToString("0.###");
                case UnityEngine.Rendering.ShaderPropertyType.Texture: var t = m.GetTexture(p); return t != null ? t.name : "なし";
                case UnityEngine.Rendering.ShaderPropertyType.Int: return m.GetInteger(p).ToString();
            }
            return "";
        }

        // ───── 一覧・改変用コピー ─────
        void DrawDuplicate()
        {
            EditorGUILayout.HelpBox(
                "ショップのマテリアルを直接いじると、同じマテリアルを使う他のアバターや Prefab まで変わってしまいます。\n" +
                "「改変用にコピー」すると、選んだマテリアルを複製して、このアバターだけ差し替えます（Undo 可）。", MessageType.None);
            var sel = _mats.Where(m => m.on).ToList();
            string folder = MaterialFolder();
            GUILayout.Label("保存先: " + folder, EditorStyles.miniLabel);
            using (new EditorGUI.DisabledScope(sel.Count == 0))
            {
                if (GUILayout.Button("選んだ " + sel.Count + " 個を改変用にコピーして差し替え", GUILayout.Height(28))) Duplicate(sel, folder);
            }

            GUILayout.Space(6);
            GUILayout.Label("使っているテクスチャ（選んだマテリアル）", EditorStyles.boldLabel);
            _scrollR = EditorGUILayout.BeginScrollView(_scrollR);
            foreach (var m in sel)
            {
                GUILayout.Label(m.mat.name, EditorStyles.miniBoldLabel);
                foreach (var p in TexProps(m.mat, n => true))
                {
                    var t = m.mat.GetTexture(p);
                    if (t == null) continue;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(AssetPreview.GetMiniThumbnail(t), GUILayout.Width(20), GUILayout.Height(20));
                        GUILayout.Label(p, EditorStyles.miniLabel, GUILayout.Width(140));
                        EditorGUI.BeginChangeCheck();
                        var nt = (Texture)EditorGUILayout.ObjectField(t, typeof(Texture), false);
                        if (EditorGUI.EndChangeCheck())
                        {
                            Undo.RecordObject(m.mat, "テクスチャ差し替え");
                            m.mat.SetTexture(p, nt);
                            EditorUtility.SetDirty(m.mat);
                        }
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        int Duplicate(List<MatRow> sel, string folder, bool notify = true)
        {
            KitUtil.EnsureFolder(folder);
            int n = 0;
            foreach (var row in sel)
            {
                string src = AssetDatabase.GetAssetPath(row.mat);
                // Already this avatar's own copy (and no other avatar in the open scenes shares it)
                if (!string.IsNullOrEmpty(src) && src.StartsWith(folder + "/", StringComparison.Ordinal) && !KitUtil.MaterialUsedOutside(row.mat, _avatar)) continue;
                string dst = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + KitUtil.SafeFileName(row.mat.name) + ".mat");
                var copy = new Material(row.mat);
                AssetDatabase.CreateAsset(copy, dst);
                foreach (var r in row.users)
                {
                    Undo.RecordObject(r, "改変用コピー");
                    var arr = r.sharedMaterials;
                    for (int i = 0; i < arr.Length; i++)
                        if (arr[i] == row.mat) arr[i] = copy;
                    r.sharedMaterials = arr;
                    EditorUtility.SetDirty(r);
                }
                n++;
            }
            AssetDatabase.SaveAssets();
            Scan();
            if (notify) ShowNotification(new GUIContent(n + " 個をコピーして差し替えました"));
            return n;
        }
    }
}
#endif
