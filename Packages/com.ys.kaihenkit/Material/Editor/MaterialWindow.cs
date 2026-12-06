// マテリアル：アバターのマテリアルを一覧して、テクスチャ（MatCap も）の差し替え・色の変更・色違いへの着せ替え・ゲーム内で切り替えるメニュー・設定の一括コピー・改変用コピーをする
// 「元のマテリアルを守る」がオンのときは、このアバター用のコピーを作ってから変える（ショップの元のマテリアルや、ほかのアバターは変わらない）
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
        const int TabSwap = 0, TabColor = 1, TabVariant = 2, TabMenu = 3, TabCopy = 4, TabList = 5;
        static readonly GUIContent[] TabNames =
        {
            new GUIContent("🖼 テクスチャ", "テクスチャを別のマテリアルから移す・MatCap をサムネから選ぶ"),
            new GUIContent("🌈 色を変える", "色合い・鮮やかさ・明るさをスライダーで変える"),
            new GUIContent("👗 色違い", "衣装に付いている色違いのマテリアルに着せ替える"),
            new GUIContent("🎮 ゲーム内で切替", "ゲームの中でメニューから色を切り替えられるようにする"),
            new GUIContent("📋 設定コピー", "影・明るさ・輪郭線などの設定を、ほかのマテリアルへコピーする"),
            new GUIContent("🗂 コピー管理", "改変用コピーを作る・元のマテリアルに戻す"),
        };

        const string ProtectKey = "KaihenKit.Mat.Protect";
        const string SourceTag = "KaihenKitSource:";

        class MatRow
        {
            public Material mat;
            public bool on;
            public List<Renderer> users = new List<Renderer>();
            public HashSet<GameObject> outfits = new HashSet<GameObject>(); // avatar's direct children that use it
        }

        GameObject _avatar;
        int _tab;
        bool _texMatcap; // texture tab: false = move textures from a material, true = pick a MatCap
        List<MatRow> _mats = new List<MatRow>();
        string _filter = "";
        GameObject _outfit; // null = every outfit
        Vector2 _scrollL, _scrollR;
        float _thumb = 64f;
        bool _protect = true;

        // MatCap
        List<Texture2D> _matcaps = new List<Texture2D>();
        string _matcapSearch = "";
        int _slot;
        bool _matcapScanned;

        // 一括コピー
        Material _source;
        string _propFilter = "";
        bool _diffOnly;
        readonly HashSet<string> _props = new HashSet<string>();

        [MenuItem(KitUtil.MenuRoot + "マテリアル・テクスチャ", priority = 40)]
        static void Open()
        {
            var w = GetWindow<MaterialWindow>();
            w.titleContent = new GUIContent("マテリアル");
            w.minSize = new Vector2(520, 320);
            if (w._avatar == null) w._avatar = KitUtil.GuessAvatar();
            w.Scan();
        }

        void OnEnable()
        {
            _protect = EditorPrefs.GetBool(ProtectKey, true);
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            EndMenuPreview();
        }

        /// <summary>Undo may put the original materials back on the renderers: rescan, keeping the selection (also on the originals)</summary>
        void OnUndoRedo()
        {
            if (_avatar == null) return;
            EndMenuPreview(false);
            var keep = _mats.Where(m => m.on && m.mat != null).Select(m => m.mat).ToList();
            keep.AddRange(keep.Select(SourceOf).Where(m => m != null).ToList());
            ScanKeeping(keep);
            _colorKey = null;
            _varFor = null;
            Repaint();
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
                var top = TopChild(r.transform);
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null) continue;
                    MatRow row;
                    if (!map.TryGetValue(m, out row)) map[m] = row = new MatRow { mat = m, on = prevOn.Contains(m) };
                    if (!row.users.Contains(r)) row.users.Add(r);
                    if (top != null) row.outfits.Add(top);
                }
            }
            _mats = map.Values.OrderBy(m => m.users[0].name).ThenBy(m => m.mat.name).ToList();
            if (_outfit != null && !_mats.Any(m => m.outfits.Contains(_outfit))) _outfit = null;
        }

        /// <summary>The avatar's direct child that t is under (null for the avatar itself)</summary>
        GameObject TopChild(Transform t)
        {
            if (_avatar == null || t == null || t == _avatar.transform) return null;
            while (t.parent != null && t.parent != _avatar.transform) t = t.parent;
            return t.parent == _avatar.transform ? t.gameObject : null;
        }

        IEnumerable<MatRow> Filtered()
        {
            IEnumerable<MatRow> list = _mats;
            if (_outfit != null) list = list.Where(m => m.outfits.Contains(_outfit));
            if (!string.IsNullOrEmpty(_filter))
                list = list.Where(m => KitUtil.Has(m.mat.name, _filter) || m.users.Any(u => KitUtil.Has(u.name, _filter)) || KitUtil.Has(m.mat.shader.name, _filter));
            return list;
        }

        List<MatRow> Selected() => _mats.Where(m => m.on).ToList();

        static string ShaderKind(Material m)
        {
            string s = m.shader != null ? m.shader.name : "";
            if (KitUtil.Has(s, "liltoon")) return "lilToon";
            if (KitUtil.Has(s, "poiyomi") || s.StartsWith("Hidden/Locked", StringComparison.Ordinal)) return "Poiyomi";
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
            // Leave out masks and the MatCap normal maps (lilToon _MatCapBumpMap, Poiyomi _Matcap0NormalMap)
            return TexProps(m, n => KitUtil.Has(n, "matcap") && !KitUtil.Has(n, "mask") && !KitUtil.Has(n, "bump") && !KitUtil.Has(n, "normal"));
        }

        /// <summary>Which MatCap a property belongs to: 1 for _MatCapTex / _Matcap, 2 for _MatCap2ndTex / _Matcap2Enable, …</summary>
        static int MatcapIndex(string name)
        {
            if (name.Contains("2nd")) return 2;
            if (name.Contains("3rd")) return 3;
            int i = name.IndexOf("atcap", StringComparison.OrdinalIgnoreCase);
            if (i >= 0 && i + 5 < name.Length && char.IsDigit(name[i + 5]))
            {
                int d = name[i + 5] - '0';
                return d == 0 ? 1 : d;
            }
            return 1;
        }

        /// <summary>MatCap を使う設定（_UseMatCap など）を ON / OFF にする</summary>
        static void SetMatcapEnabled(Material m, string texProp, bool on)
        {
            var sh = m.shader;
            int n = sh.GetPropertyCount();
            int index = MatcapIndex(texProp);
            for (int i = 0; i < n; i++)
            {
                var t = sh.GetPropertyType(i);
                if (t != UnityEngine.Rendering.ShaderPropertyType.Float && t != UnityEngine.Rendering.ShaderPropertyType.Range) continue;
                string name = sh.GetPropertyName(i);
                if (!KitUtil.Has(name, "matcap")) continue;
                if (!(KitUtil.Has(name, "use") || KitUtil.Has(name, "enable"))) continue;
                if (MatcapIndex(name) != index) continue;
                m.SetFloat(name, on ? 1f : 0f);
            }
        }

        // ───── 元のマテリアルを守る（コピーしてから変える） ─────

        /// <summary>This avatar's own copy made by the kit</summary>
        bool IsOwnCopy(Material m)
        {
            string p = AssetDatabase.GetAssetPath(m);
            return !string.IsNullOrEmpty(p) && p.StartsWith(MaterialFolder() + "/", StringComparison.Ordinal) && !KitUtil.MaterialUsedOutside(m, _avatar);
        }

        /// <summary>A copy made by the kit (any avatar). Cheap check for the list</summary>
        static bool IsKitCopy(Material m)
        {
            string p = AssetDatabase.GetAssetPath(m);
            return !string.IsNullOrEmpty(p) && p.StartsWith(KitUtil.GeneratedDir + "/Materials/", StringComparison.Ordinal);
        }

        /// <summary>The material a kit copy was made from (null if unknown)</summary>
        static Material SourceOf(Material m)
        {
            string p = AssetDatabase.GetAssetPath(m);
            if (string.IsNullOrEmpty(p)) return null;
            var imp = AssetImporter.GetAtPath(p);
            if (imp == null || string.IsNullOrEmpty(imp.userData) || !imp.userData.StartsWith(SourceTag, StringComparison.Ordinal)) return null;
            string guid = imp.userData.Substring(SourceTag.Length).Trim();
            return AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
        }

        /// <summary>The original shop material (follows kit copies back to where they came from)</summary>
        static Material OriginOf(Material m)
        {
            var cur = m;
            for (int i = 0; i < 8; i++)
            {
                var src = SourceOf(cur);
                if (src == null || src == cur) break;
                cur = src;
            }
            return cur;
        }

        /// <summary>Copy one material for this avatar and use the copy on its renderers (Undo for the renderers)</summary>
        Material CopyFor(MatRow row, string folder)
        {
            KitUtil.EnsureFolder(folder);
            var copy = new Material(row.mat);
            string dst = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + KitUtil.SafeFileName(row.mat.name) + ".mat");
            AssetDatabase.CreateAsset(copy, dst);
            string srcGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(row.mat));
            var imp = AssetImporter.GetAtPath(dst);
            if (imp != null && !string.IsNullOrEmpty(srcGuid))
            {
                imp.userData = SourceTag + srcGuid;
                EditorUtility.SetDirty(imp);
                AssetDatabase.WriteImportSettingsIfDirty(dst);
            }
            foreach (var r in row.users)
            {
                Undo.RecordObject(r, "改変用コピー");
                var arr = r.sharedMaterials;
                for (int i = 0; i < arr.Length; i++)
                    if (arr[i] == row.mat) arr[i] = copy;
                r.sharedMaterials = arr;
                EditorUtility.SetDirty(r);
            }
            return copy;
        }

        /// <summary>
        /// The materials to change for these rows. With「元のマテリアルを守る」on, rows that are not this avatar's own copy
        /// are copied first (the copies are swapped in on the renderers and stay checked in the list).
        /// </summary>
        List<Material> Editable(List<MatRow> rows)
        {
            if (!_protect) return rows.Select(r => r.mat).ToList();
            var result = new List<Material>();
            bool copied = false;
            string folder = MaterialFolder();
            foreach (var row in rows)
            {
                if (IsOwnCopy(row.mat))
                {
                    result.Add(row.mat);
                    continue;
                }
                result.Add(CopyFor(row, folder));
                copied = true;
            }
            if (copied)
            {
                AssetDatabase.SaveAssets();
                ScanKeeping(result);
            }
            return result;
        }

        /// <summary>Rescan and keep these materials checked</summary>
        void ScanKeeping(IEnumerable<Material> keepOn)
        {
            Scan();
            var set = new HashSet<Material>(keepOn);
            foreach (var m in _mats)
                if (set.Contains(m.mat)) m.on = true;
        }

        /// <summary>Put renderers back to the original material (Undo). Returns how many were put back</summary>
        int RevertToSource(List<MatRow> rows)
        {
            int n = 0;
            var back = new List<Material>();
            foreach (var row in rows)
            {
                var src = SourceOf(row.mat);
                if (src == null) continue;
                foreach (var r in row.users)
                {
                    Undo.RecordObject(r, "元のマテリアルに戻す");
                    var arr = r.sharedMaterials;
                    for (int i = 0; i < arr.Length; i++)
                        if (arr[i] == row.mat) arr[i] = src;
                    r.sharedMaterials = arr;
                    EditorUtility.SetDirty(r);
                }
                back.Add(src);
                n++;
            }
            if (n > 0) ScanKeeping(back);
            return n;
        }

        // ───── 画面 ─────
        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                _avatar = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
                if (EditorGUI.EndChangeCheck()) { if (_avatar != null) _avatar = KitUtil.FindAvatarRoot(_avatar); _outfit = null; Scan(); }
                if (GUILayout.Button("選択中", GUILayout.Width(52)) && Selection.activeGameObject != null)
                {
                    _avatar = KitUtil.FindAvatarRoot(Selection.activeGameObject);
                    _outfit = null;
                    Scan();
                }
                if (GUILayout.Button("再読込", GUILayout.Width(52))) Scan();
            }
            DrawProtectBar();
            int newTab = GUILayout.Toolbar(_tab, TabNames, GUILayout.Height(24));
            if (newTab != _tab)
            {
                if (_tab == TabMenu) EndMenuPreview();
                _tab = newTab;
            }
            if (_avatar == null) { EditorGUILayout.HelpBox("アバターを指定してください。", MessageType.Info); return; }

            float leftW = Mathf.Max(230, position.width * 0.4f);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(leftW)))
                    DrawMaterialList();
                using (new EditorGUILayout.VerticalScope())
                {
                    switch (_tab)
                    {
                        case TabSwap: DrawTextureTab(); break;
                        case TabColor: DrawColor(); break;
                        case TabVariant: DrawVariants(); break;
                        case TabMenu: DrawMenu(); break;
                        case TabCopy: DrawCopy(); break;
                        default: DrawDuplicate(); break;
                    }
                }
            }
        }

        static readonly Color ProtectOn = new Color(0.30f, 0.75f, 0.45f);
        static readonly Color ProtectOff = new Color(0.95f, 0.45f, 0.30f);
        static readonly Color CopyChip = new Color(0.25f, 0.65f, 0.40f);
        static readonly Color LockChip = new Color(0.80f, 0.30f, 0.30f);

        void DrawProtectBar()
        {
            var r = GUILayoutUtility.GetRect(10, 22, GUILayout.ExpandWidth(true));
            var c = _protect ? ProtectOn : ProtectOff;
            EditorGUI.DrawRect(r, new Color(c.r, c.g, c.b, 0.22f));
            EditorGUI.DrawRect(new Rect(r.x, r.y, 3, r.height), c);
            var tog = new Rect(r.x + 8, r.y + 2, 190, r.height - 4);
            bool np = GUI.Toggle(tog, _protect, _protect ? " 🛡 元のマテリアルを守る：オン" : " 元のマテリアルを守る：オフ", EditorStyles.miniButton);
            if (np != _protect)
            {
                _protect = np;
                EditorPrefs.SetBool(ProtectKey, np);
            }
            var lab = new Rect(tog.xMax + 8, r.y + 3, r.width - tog.width - 20, r.height - 4);
            GUI.Label(lab, _protect
                ? "変えるときは、このアバター用のコピーを作ってから変えます（ショップの元のマテリアルや、ほかのアバターは変わりません）"
                : "元のマテリアルを直接変えます。同じマテリアルを使うほかのアバターや Prefab も変わります",
                EditorStyles.miniLabel);
        }

        void DrawMaterialList()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _filter = GUILayout.TextField(_filter, EditorStyles.toolbarSearchField);
                if (GUILayout.Button("全選択", EditorStyles.toolbarButton, GUILayout.Width(44))) foreach (var m in Filtered()) m.on = true;
                if (GUILayout.Button("解除", EditorStyles.toolbarButton, GUILayout.Width(34))) foreach (var m in _mats) m.on = false;
            }
            // 衣装で絞り込み
            var outfits = _mats.SelectMany(m => m.outfits).Distinct().Where(g => g != null).OrderBy(g => g.transform.GetSiblingIndex()).ToList();
            if (outfits.Count > 1)
            {
                var names = new[] { "すべての衣装・パーツ" }.Concat(outfits.Select(g => g.name.Replace("/", "／"))).ToArray();
                int cur = _outfit != null ? outfits.IndexOf(_outfit) + 1 : 0;
                int ns = EditorGUILayout.Popup(cur, names);
                if (ns != cur)
                {
                    _outfit = ns == 0 ? null : outfits[ns - 1];
                    GUIUtility.ExitGUI(); // the list below changes
                }
            }
            var shown = Filtered().ToList();
            GUILayout.Label("マテリアル " + shown.Count + " 個（選択 " + _mats.Count(m => m.on) + "）　右クリックでメニュー", EditorStyles.miniLabel);
            _scrollL = EditorGUILayout.BeginScrollView(_scrollL);
            int i = 0;
            foreach (var m in shown)
            {
                var r = EditorGUILayout.BeginHorizontal(GUILayout.Height(34));
                bool swapMode = _tab == TabSwap && !_texMatcap;
                bool isSrc = swapMode && _swapSrc != null && m.mat == _swapSrc;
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
                if (Event.current.type == EventType.Repaint)
                {
                    // 右端の札：テクスチャ差し替えの「元」「先」、その左にコピー・ロック中
                    float x = r.xMax - 2;
                    if (swapMode && (isSrc || m.on))
                    {
                        x -= 22;
                        Badge(new Rect(x, r.y + 9, 22, 16), isSrc ? "元" : "先", isSrc ? SrcColor : DstColor);
                        x -= 3;
                    }
                    if (IsLocked(m.mat))
                    {
                        x -= 40;
                        Badge(new Rect(x, r.y + 9, 40, 16), "ロック", LockChip);
                        x -= 3;
                    }
                    if (IsKitCopy(m.mat))
                    {
                        x -= 40;
                        Badge(new Rect(x, r.y + 9, 40, 16), "コピー", CopyChip);
                    }
                }
                var ev = Event.current;
                if (ev.type == EventType.ContextClick && r.Contains(ev.mousePosition))
                {
                    RowMenu(m);
                    ev.Use();
                }
            }
            EditorGUILayout.EndScrollView();
            GUILayout.Label("札：コピー＝このキットで作った改変用コピー　ロック＝Poiyomi のロック中（変えられません）", EditorStyles.wordWrappedMiniLabel);
            if (AssetPreview.IsLoadingAssetPreviews()) Repaint();
        }

        void Add(GenericMenu menu, GUIContent label, bool on, GenericMenu.MenuFunction act)
        {
            menu.AddItem(label, on, () =>
            {
                act();
                Repaint();
            });
        }

        void RowMenu(MatRow m)
        {
            var menu = new GenericMenu();
            Add(menu, new GUIContent("Inspector で開く"), false, () => Selection.activeObject = m.mat);
            Add(menu, new GUIContent("使っているメッシュを選択"), false, () =>
            {
                Selection.objects = m.users.Where(u => u != null).Select(u => (UnityEngine.Object)u.gameObject).ToArray();
                if (m.users.Count > 0) EditorGUIUtility.PingObject(m.users[0].gameObject);
            });
            Add(menu, new GUIContent("Project で場所を表示"), false, () => EditorGUIUtility.PingObject(m.mat));
            menu.AddSeparator("");
            Add(menu, new GUIContent("これだけを選ぶ"), false, () =>
            {
                foreach (var x in _mats) x.on = x == m;
            });
            Add(menu, new GUIContent("テクスチャ差し替えの「元」にする"), false, () =>
            {
                LoadSwapSource(m.mat);
                m.on = false;
                _tab = TabSwap;
                _texMatcap = false;
            });
            Add(menu, new GUIContent("設定コピーの「コピー元」にする"), false, () =>
            {
                _source = m.mat;
                _tab = TabCopy;
            });
            Add(menu, new GUIContent("色違いを探す"), false, () =>
            {
                foreach (var x in _mats) x.on = x == m;
                _tab = TabVariant;
            });
            var src = SourceOf(m.mat);
            menu.AddSeparator("");
            if (src != null)
                Add(menu, new GUIContent("元のマテリアルに戻す（" + src.name.Replace("/", "／") + "）"), false, () =>
                {
                    int n = RevertToSource(new List<MatRow> { m });
                    ShowNotification(new GUIContent(n > 0 ? "元のマテリアルに戻しました" : "戻せませんでした"));
                });
            else
                menu.AddDisabledItem(new GUIContent("元のマテリアルに戻す（改変用コピーではありません）"));
            menu.ShowAsContext();
        }

        /// <summary>Texture tab: move textures from another material, or pick a MatCap (a MatCap is just a texture)</summary>
        void DrawTextureTab()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                bool a = GUILayout.Toggle(!_texMatcap, new GUIContent("① マテリアルから移す", "別のマテリアルに入っているテクスチャを、まとめて移します"), EditorStyles.miniButtonLeft, GUILayout.Height(22));
                bool b = GUILayout.Toggle(_texMatcap, new GUIContent("✨ MatCap を選ぶ", "MatCap の画像をサムネから選んで入れます"), EditorStyles.miniButtonRight, GUILayout.Height(22));
                if (a && _texMatcap) _texMatcap = false;
                else if (b && !_texMatcap) _texMatcap = true;
            }
            GUILayout.Space(2);
            if (_texMatcap) DrawMatcap();
            else DrawTextureSwap();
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
            var sel = Selected();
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
                var cur = sel.Select((m, i) => slots[i].Count > _slot ? m.mat.GetTexture(slots[i][_slot]) : null).FirstOrDefault(t => t != null);
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    var r = GUILayoutUtility.GetRect(40, 40, GUILayout.Width(40), GUILayout.Height(40));
                    EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.25f));
                    if (cur != null) GUI.DrawTexture(r, cur, ScaleMode.ScaleToFit);
                    using (new EditorGUILayout.VerticalScope())
                    {
                        GUILayout.Label("今の MatCap（" + (_slot + 1) + "つ目）: " + (cur != null ? cur.name : "なし"), EditorStyles.boldLabel);
                        GUILayout.Label("選択中 " + sel.Count + " 個 ／ MatCap の差し込み口があるもの " + slots.Count(s => s.Count > _slot), EditorStyles.miniLabel);
                    }
                    if (GUILayout.Button(new GUIContent("MatCap を切る", "選んだマテリアルの、この枠の MatCap を OFF にします"), GUILayout.Width(90), GUILayout.Height(28)))
                        DisableMatcap(sel);
                }
            }

            var list = string.IsNullOrEmpty(_matcapSearch) ? _matcaps : _matcaps.Where(t => KitUtil.Has(t.name, _matcapSearch) || KitUtil.Has(AssetDatabase.GetAssetPath(t), _matcapSearch)).ToList();
            GUILayout.Label("プロジェクト内の MatCap " + list.Count + " 枚（名前かフォルダに matcap を含む画像）　押すと差し替わります", EditorStyles.miniLabel);
            _scrollR = EditorGUILayout.BeginScrollView(_scrollR);
            float w = position.width - Mathf.Max(230, position.width * 0.4f) - 30;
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
            var targets = sel.Where(m => MatcapSlots(m.mat).Count > _slot && !IsLocked(m.mat)).ToList();
            if (targets.Count == 0) { ShowNotification(new GUIContent("選んだマテリアルに、この枠の MatCap がありません")); return; }
            var mats = Editable(targets);
            Undo.RecordObjects(mats.Select(m => (UnityEngine.Object)m).ToArray(), "MatCap 差し替え");
            foreach (var m in mats)
            {
                var slots = MatcapSlots(m);
                m.SetTexture(slots[_slot], tex);
                SetMatcapEnabled(m, slots[_slot], true);
                EditorUtility.SetDirty(m);
            }
            ShowNotification(new GUIContent(mats.Count + " 個のマテリアルに設定しました"));
            GUIUtility.ExitGUI();
        }

        void DisableMatcap(List<MatRow> sel)
        {
            var targets = sel.Where(m => MatcapSlots(m.mat).Count > _slot && !IsLocked(m.mat)).ToList();
            if (targets.Count == 0) return;
            var mats = Editable(targets);
            Undo.RecordObjects(mats.Select(m => (UnityEngine.Object)m).ToArray(), "MatCap を切る");
            foreach (var m in mats)
            {
                SetMatcapEnabled(m, MatcapSlots(m)[_slot], false);
                EditorUtility.SetDirty(m);
            }
            ShowNotification(new GUIContent(mats.Count + " 個の MatCap を切りました"));
            GUIUtility.ExitGUI();
        }

        // ───── 一括コピー ─────

        /// <summary>よく使うセット：名前（完全一致）と、名前の頭（前方一致）。テクスチャは MatCap の画像だけ入れる（マスクは衣装ごとに違うので入れない）</summary>
        static readonly (string label, string tip, string[] exact, string[] prefixes, bool textures)[] CopySets =
        {
            ("明るさ", "ライトの明るさの下限・上限など。衣装ごとに明るさが違うときに",
                new[] { "_LightMinLimit", "_LightMaxLimit", "_BeforeExposureLimit", "_MonochromeLighting", "_AsUnlit", "_VertexLightStrength", "_lilDirectionalLightStrength", "_AlphaBoostFA" },
                new[] { "_Lighting" }, false),
            ("影", "影の色・強さ・境目のぼかしなど", new string[0], new[] { "_UseShadow", "_Shadow" }, false),
            ("輪郭線", "輪郭線の太さ・色", new string[0], new[] { "_Outline", "_LineWidth", "_LineColor" }, false),
            ("リムライト", "ふちの光", new string[0], new[] { "_UseRim", "_Rim" }, false),
            ("MatCap", "MatCap の画像と強さ", new string[0], new[] { "_UseMatCap", "_MatCap", "_Matcap" }, true),
            ("発光", "光る色と強さ（光らせる場所の画像は入れません）", new string[0], new[] { "_UseEmission", "_Emission" }, false),
        };

        static bool InSet((string label, string tip, string[] exact, string[] prefixes, bool textures) set, Shader sh, int i)
        {
            string name = sh.GetPropertyName(i);
            bool hit = set.exact.Contains(name) || set.prefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));
            if (!hit) return false;
            if (sh.GetPropertyType(i) == UnityEngine.Rendering.ShaderPropertyType.Texture)
                return set.textures && !KitUtil.Has(name, "mask");
            return true;
        }

        static bool SameValue(Material a, Material b, string p, UnityEngine.Rendering.ShaderPropertyType type)
        {
            switch (type)
            {
                case UnityEngine.Rendering.ShaderPropertyType.Color: return a.GetColor(p) == b.GetColor(p);
                case UnityEngine.Rendering.ShaderPropertyType.Vector: return a.GetVector(p) == b.GetVector(p);
                case UnityEngine.Rendering.ShaderPropertyType.Float:
                case UnityEngine.Rendering.ShaderPropertyType.Range: return Mathf.Approximately(a.GetFloat(p), b.GetFloat(p));
                case UnityEngine.Rendering.ShaderPropertyType.Texture: return a.GetTexture(p) == b.GetTexture(p);
                case UnityEngine.Rendering.ShaderPropertyType.Int: return a.GetInteger(p) == b.GetInteger(p);
            }
            return true;
        }

        void DrawCopy()
        {
            EditorGUILayout.HelpBox("「コピー元」の設定のうち、チェックした項目だけを、左で選んだマテリアルにコピーします。\n影の色・明るさの下限・輪郭線・リムライトなどを、ショップの違う衣装間でそろえるのに便利です。", MessageType.None);
            using (new EditorGUILayout.HorizontalScope())
            {
                _source = (Material)EditorGUILayout.ObjectField("コピー元", _source, typeof(Material), false);
                if (GUILayout.Button(new GUIContent("選択中", "Project や左の一覧でクリックしたマテリアルをコピー元にします"), GUILayout.Width(52)))
                {
                    if (Selection.activeObject is Material sm) _source = sm;
                    else ShowNotification(new GUIContent("マテリアルを選択してください"));
                }
            }
            if (_source == null || _source.shader == null)
            {
                GUILayout.Label("左の一覧で右クリック →「設定コピーの「コピー元」にする」でも選べます。", EditorStyles.wordWrappedMiniLabel);
                return;
            }

            var sh = _source.shader;
            var targets = _mats.Where(m => m.on && m.mat != _source).ToList();
            int n = sh.GetPropertyCount();

            // よく使うセット
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("よく使うセット", EditorStyles.miniBoldLabel, GUILayout.Width(80));
                foreach (var set in CopySets)
                {
                    var props = Enumerable.Range(0, n)
                        .Where(i => (sh.GetPropertyFlags(i) & UnityEngine.Rendering.ShaderPropertyFlags.HideInInspector) == 0 && InSet(set, sh, i))
                        .Select(i => sh.GetPropertyName(i)).ToList();
                    using (new EditorGUI.DisabledScope(props.Count == 0))
                    {
                        bool all = props.Count > 0 && props.All(_props.Contains);
                        bool nv = GUILayout.Toggle(all, new GUIContent(set.label + (props.Count > 0 ? " " + props.Count : ""), set.tip + (props.Count == 0 ? "（このシェーダーにはありません）" : "")), EditorStyles.miniButton);
                        if (nv != all)
                        {
                            if (nv) foreach (var p in props) _props.Add(p);
                            else foreach (var p in props) _props.Remove(p);
                        }
                    }
                }
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _propFilter = GUILayout.TextField(_propFilter, EditorStyles.toolbarSearchField);
                _diffOnly = GUILayout.Toggle(_diffOnly, new GUIContent("違う所だけ", "左で選んだマテリアルと値が違う項目だけを出します"), EditorStyles.toolbarButton, GUILayout.Width(64));
                if (GUILayout.Button("解除", EditorStyles.toolbarButton, GUILayout.Width(34))) _props.Clear();
            }
            _scrollR = EditorGUILayout.BeginScrollView(_scrollR);
            int shown = 0;
            for (int i = 0; i < n; i++)
            {
                if ((sh.GetPropertyFlags(i) & UnityEngine.Rendering.ShaderPropertyFlags.HideInInspector) != 0) continue;
                string name = sh.GetPropertyName(i);
                string desc = sh.GetPropertyDescription(i);
                if (!string.IsNullOrEmpty(_propFilter) && !KitUtil.Has(name, _propFilter) && !KitUtil.Has(desc, _propFilter)) continue;
                var type = sh.GetPropertyType(i);
                int differ = targets.Count(t => t.mat.HasProperty(name) && !SameValue(t.mat, _source, name, type));
                if (_diffOnly && differ == 0) continue;
                shown++;
                bool on = _props.Contains(name);
                var label = desc + "  (" + name + ")  = " + Describe(_source, sh, i) + (targets.Count > 0 && differ > 0 ? "　　違う: " + differ + " 個" : "");
                bool nv = EditorGUILayout.ToggleLeft(new GUIContent(label), on, differ > 0 ? EditorStyles.boldLabel : EditorStyles.label);
                if (nv && !on) _props.Add(name);
                if (!nv && on) _props.Remove(name);
            }
            if (shown == 0) GUILayout.Label(_diffOnly ? "違う所はありません（左でマテリアルを選んでください）" : "該当する項目がありません", EditorStyles.centeredGreyMiniLabel);
            EditorGUILayout.EndScrollView();

            using (new EditorGUI.DisabledScope(targets.Count == 0 || _props.Count == 0))
            {
                string label = targets.Count == 0 ? "コピー先のマテリアルを、左の一覧でチェックしてください" : "選んだ " + targets.Count + " 個に、" + _props.Count + " 項目をコピー";
                if (GUILayout.Button(label, GUILayout.Height(28)))
                {
                    var mats = Editable(targets.Where(t => !IsLocked(t.mat)).ToList());
                    Undo.RecordObjects(mats.ToArray(), "マテリアル設定コピー");
                    int copied = 0;
                    foreach (var t in mats)
                    {
                        foreach (var p in _props)
                        {
                            if (!t.HasProperty(p)) continue;
                            int idx = sh.FindPropertyIndex(p);
                            if (idx < 0) continue;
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
                    int locked = targets.Count(t => IsLocked(t.mat));
                    ShowNotification(new GUIContent(copied + " 件コピーしました" + (locked > 0 ? "（ロック中の " + locked + " 個は飛ばしました）" : "")));
                    GUIUtility.ExitGUI();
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

        // ───── コピー管理（改変用コピー・元に戻す） ─────
        void DrawDuplicate()
        {
            EditorGUILayout.HelpBox(
                "ショップのマテリアルを直接いじると、同じマテリアルを使う他のアバターや Prefab まで変わってしまいます。\n" +
                "「改変用にコピー」すると、選んだマテリアルを複製して、このアバターだけ差し替えます（Undo 可）。\n" +
                "上の「元のマテリアルを守る」がオンなら、ほかのタブで変えるときにも自動でコピーします。", MessageType.None);
            var sel = Selected();
            string folder = MaterialFolder();
            GUILayout.Label("保存先: " + folder, EditorStyles.miniLabel);
            var copies = sel.Where(m => SourceOf(m.mat) != null).ToList();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(sel.Count == 0))
                    if (GUILayout.Button("選んだ " + sel.Count + " 個を改変用にコピーして差し替え", GUILayout.Height(28))) Duplicate(sel, folder);
                using (new EditorGUI.DisabledScope(copies.Count == 0))
                    if (GUILayout.Button(new GUIContent("元のマテリアルに戻す（" + copies.Count + "）", "改変用コピーをやめて、コピーする前のマテリアルに戻します（コピーのファイルは残ります）"), GUILayout.Height(28)))
                    {
                        int n = RevertToSource(copies);
                        ShowNotification(new GUIContent(n + " 個を元のマテリアルに戻しました"));
                        GUIUtility.ExitGUI();
                    }
            }

            GUILayout.Space(6);
            GUILayout.Label("使っているテクスチャ（選んだマテリアル）", EditorStyles.boldLabel);
            _scrollR = EditorGUILayout.BeginScrollView(_scrollR);
            foreach (var m in sel)
            {
                var src = SourceOf(m.mat);
                GUILayout.Label(m.mat.name + (src != null ? "　（コピー元: " + src.name + "）" : IsKitCopy(m.mat) ? "　（改変用コピー）" : ""), EditorStyles.miniBoldLabel);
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
                            var target = Editable(new List<MatRow> { m })[0];
                            Undo.RecordObject(target, "テクスチャ差し替え");
                            target.SetTexture(p, nt);
                            EditorUtility.SetDirty(target);
                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        int Duplicate(List<MatRow> sel, string folder, bool notify = true)
        {
            int n = 0;
            var result = new List<Material>();
            foreach (var row in sel)
            {
                // Already this avatar's own copy (and no other avatar in the open scenes shares it)
                if (IsOwnCopy(row.mat))
                {
                    result.Add(row.mat);
                    continue;
                }
                result.Add(CopyFor(row, folder));
                n++;
            }
            AssetDatabase.SaveAssets();
            ScanKeeping(result);
            if (notify) ShowNotification(new GUIContent(n + " 個をコピーして差し替えました"));
            return n;
        }
    }
}
#endif
