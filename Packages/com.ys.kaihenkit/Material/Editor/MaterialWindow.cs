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
        const int TabSwap = 0, TabColor = 1, TabMenu = 2, TabCopy = 3, TabList = 4;
        static readonly GUIContent[] TabNames =
        {
            new GUIContent("🖼 テクスチャ", "テクスチャを別のマテリアルから移す・MatCap をサムネから選ぶ"),
            new GUIContent("🎨 色", "ショップの色違いに着せ替える・色合いや明るさをスライダーで変える"),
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

        // 一括コピー (MaterialCopy.cs)
        Material _source;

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
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaving += OnSceneSaving;
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        /// <summary>Scene previews (menu colors, the old look) are never saved into the scene or taken into Play mode</summary>
        void OnSceneSaving(UnityEngine.SceneManagement.Scene scene, string path) => EndPreviews();

        void OnPlayMode(PlayModeStateChange s)
        {
            if (s == PlayModeStateChange.ExitingEditMode) EndPreviews();
        }

        void EndPreviews()
        {
            EndCompareView();
            EndMenuPreview();
        }

        void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaving -= OnSceneSaving;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            EndMenuPreview();
            ClearCompare();
        }

        void OnLostFocus() => EndCompareView();

        /// <summary>Undo may put the original materials back on the renderers: rescan, keeping the selection (also on the originals)</summary>
        void OnUndoRedo()
        {
            ClearCompare(); // the old look no longer matches what Undo put back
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
                list = list.Where(m => KitUtil.Search(_filter, m.mat.name, m.mat.shader.name, string.Join(" ", m.users.Where(u => u != null).Select(u => u.name).ToArray())));
            return list;
        }

        List<MatRow> Selected() => _mats.Where(m => m.on).ToList();

        static bool IsLocked(Material m) => MatShader.IsLocked(m);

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

        // The MatCap's own on/off only: lilToon _UseMatCap / _UseMatCap2nd, Poiyomi _MatcapEnable / _Matcap2Enable …
        // (not Poiyomi's _MatcapApplyToAlphaEnabled, _Matcap0CircleMaskEnabled, _MatcapHueShiftEnabled …)
        static readonly System.Text.RegularExpressions.Regex MatcapSwitch =
            new System.Text.RegularExpressions.Regex("^_(UseMatCap(2nd|3rd)?|Matcap[0-9]?Enable)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>MatCap を使う設定（_UseMatCap など）を ON / OFF にする</summary>
        static void SetMatcapEnabled(Material m, string texProp, bool on)
        {
            var sh = m.shader;
            int n = sh.GetPropertyCount();
            int index = MatcapIndex(texProp);
            for (int i = 0; i < n; i++)
            {
                var t = sh.GetPropertyType(i);
                if (t != UnityEngine.Rendering.ShaderPropertyType.Float && t != UnityEngine.Rendering.ShaderPropertyType.Range && t != UnityEngine.Rendering.ShaderPropertyType.Int) continue;
                string name = sh.GetPropertyName(i);
                if (!MatcapSwitch.IsMatch(name) || MatcapIndex(name) != index) continue;
                if (t == UnityEngine.Rendering.ShaderPropertyType.Int) m.SetInteger(name, on ? 1 : 0);
                else m.SetFloat(name, on ? 1f : 0f);
            }
            MatShader.SyncKeywords(m); // Poiyomi: POI_MATCAP0 … follow the value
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
            ClearCompare();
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
                if (EditorGUI.EndChangeCheck()) { EndMenuPreview(); ClearCompare(); if (_avatar != null) _avatar = KitUtil.FindAvatarRoot(_avatar); _outfit = null; Scan(); }
                if (GUILayout.Button("選択中", GUILayout.Width(52)) && Selection.activeGameObject != null)
                {
                    EndMenuPreview();
                    ClearCompare();
                    _avatar = KitUtil.FindAvatarRoot(Selection.activeGameObject);
                    _outfit = null;
                    Scan();
                }
                if (GUILayout.Button("再読込", GUILayout.Width(52))) { EndMenuPreview(); Scan(); }
            }
            DrawProtectBar();
            DrawCompareBar();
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
                    if (_tab == TabSwap || _tab == TabColor || _tab == TabCopy) DrawLockBanner(Selected());
                    switch (_tab)
                    {
                        case TabSwap: DrawTextureTab(); break;
                        case TabColor: DrawColorTab(); break;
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
                _filter = KitUtil.SearchBox(_filter);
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
            GUILayout.Label("札：コピー＝このキットで作った改変用コピー　ロック＝Poiyomi のロック中（右クリックで解除できます）", EditorStyles.wordWrappedMiniLabel);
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
                _tab = TabColor;
            });
            var src = SourceOf(m.mat);
            menu.AddSeparator("");
            if (IsLocked(m.mat))
                Add(menu, new GUIContent("Poiyomi のロックを解除する"), false, () => UnlockWithDialog(new List<MatRow> { m }, false));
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
                _matcapSearch = KitUtil.SearchBox(_matcapSearch);
                _slot = GUILayout.Toolbar(_slot, new[] { "1つ目", "2つ目" }, EditorStyles.toolbarButton, GUILayout.Width(100));
                if (GUILayout.Button("再検索", EditorStyles.toolbarButton, GUILayout.Width(44))) ScanMatcaps();
                _thumb = GUILayout.HorizontalSlider(_thumb, 40, 120, GUILayout.Width(50));
            }
            if (sel.Count == 0)
            {
                EditorGUILayout.HelpBox("左でマテリアルを選んでから、MatCap をクリックすると差し替わります（すぐ見た目に反映・Undo 可）。\n" +
                                        "※Poiyomi のロック中のマテリアルは、上の「ロックを解除する」を押してから。", MessageType.Info);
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

            var list = string.IsNullOrEmpty(_matcapSearch) ? _matcaps : _matcaps.Where(t => KitUtil.Search(_matcapSearch, t.name, AssetDatabase.GetAssetPath(t))).ToList();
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
            ShowNotification(new GUIContent(SetMatcap(tex, sel, true)));
            GUIUtility.ExitGUI();
        }

        void DisableMatcap(List<MatRow> sel)
        {
            ShowNotification(new GUIContent(SetMatcap(null, sel, false)));
            GUIUtility.ExitGUI();
        }

        /// <summary>Put a MatCap into the chosen slot and turn it on, or turn that slot off. Returns the message</summary>
        string SetMatcap(Texture2D tex, List<MatRow> sel, bool on)
        {
            int locked = sel.Count(m => IsLocked(m.mat));
            var targets = sel.Where(m => MatcapSlots(m.mat).Count > _slot && !IsLocked(m.mat)).ToList();
            if (targets.Count == 0)
                return locked > 0 ? "ロック中のマテリアルは変えられません（上の「ロックを解除」から）" : "選んだマテリアルに、この枠の MatCap がありません";
            Snapshot(targets, on ? "MatCap 差し替え" : "MatCap を切る");
            var mats = Editable(targets);
            Undo.RecordObjects(mats.Select(m => (UnityEngine.Object)m).ToArray(), on ? "MatCap 差し替え" : "MatCap を切る");
            foreach (var m in mats)
            {
                var slots = MatcapSlots(m);
                if (on) m.SetTexture(slots[_slot], tex);
                SetMatcapEnabled(m, slots[_slot], on);
                EditorUtility.SetDirty(m);
            }
            AssetDatabase.SaveAssets();
            return (on ? mats.Count + " 個のマテリアルに設定しました" : mats.Count + " 個の MatCap を切りました") + (locked > 0 ? "（ロック中の " + locked + " 個は飛ばしました）" : "");
        }

        // ───── Poiyomi のロック ─────

        static readonly Color LockColor = new Color(0.85f, 0.35f, 0.30f);

        /// <summary>Selected materials that are locked: say so, and offer Poiyomi's unlock</summary>
        void DrawLockBanner(List<MatRow> sel)
        {
            var locked = sel.Where(r => IsLocked(r.mat)).ToList();
            if (locked.Count == 0) return;
            var rect = EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 3, rect.height), LockColor);
            GUILayout.Label("🔒 選んだうち " + locked.Count + " 個は Poiyomi のロック中です（" + string.Join("、", locked.Select(r => r.mat.name).Take(3).ToArray()) + (locked.Count > 3 ? " …" : "") + "）。ロック中は変えられません。", EditorStyles.wordWrappedMiniLabel);
            if (MatShader.CanUnlock)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent("ロックを解除する（" + locked.Count + "）", "Poiyomi 本体の機能で解除します。アップロードのときは Poiyomi がまた自動でロックします"), GUILayout.Width(170), GUILayout.Height(22)))
                        UnlockWithDialog(locked, true);
                    GUILayout.Label(_protect ? "🛡 このアバター用のコピーを作ってから解除します" : "⚠ 元のマテリアルを直接解除します", EditorStyles.miniLabel);
                }
            }
            else GUILayout.Label("Poiyomi がプロジェクトに入っていないので、ここでは解除できません。", EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
        }

        void UnlockWithDialog(List<MatRow> rows, bool inGui)
        {
            if (!_protect && !EditorUtility.DisplayDialog("ロックを解除", "「元のマテリアルを守る」がオフなので、元のマテリアルのロックを直接解除します。\n同じマテリアルを使うほかのアバターも解除された状態になります。", "解除する", "やめる"))
                return;
            ShowNotification(new GUIContent(UnlockRows(rows)));
            if (inGui) GUIUtility.ExitGUI(); // the list changed under the GUI being drawn
        }

        /// <summary>Unlock these rows with Poiyomi's own unlock (on this avatar's copies when protected). Returns the message</summary>
        string UnlockRows(List<MatRow> rows)
        {
            var locked = rows.Where(r => IsLocked(r.mat)).ToList();
            if (locked.Count == 0) return "ロック中のマテリアルはありません";
            ClearCompare();
            var mats = Editable(locked);
            Undo.RecordObjects(mats.Select(m => (UnityEngine.Object)m).ToArray(), "ロックを解除");
            var done = MatShader.Unlock(mats, out var error);
            foreach (var m in done) EditorUtility.SetDirty(m);
            AssetDatabase.SaveAssets();
            _diffKey = null;
            _colorKey = null;
            string msg = done.Count > 0 ? done.Count + " 個のロックを解除しました" : "ロックを解除できませんでした";
            if (error != null) msg += "（" + error + "）";
            Debug.Log("[改変キット] " + msg);
            return msg;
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
                            Snapshot(new[] { m }, "テクスチャ差し替え");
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
            ClearCompare();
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
