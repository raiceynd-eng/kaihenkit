// マテリアル：ゲーム内で切り替え
// 選んだマテリアルを、ゲームの中で Expression メニューから切り替えられるようにする（例：服を「いつもの／白／黒」で切り替え）。
// 選択肢は、色違いのマテリアル・色を変えたコピー（白・黒・モノクロ・好きな色）・手で入れたマテリアルから作る。
// メニューは Modular Avatar の Menu Item と Material Setter で作る（アバター本体の FX などは変えない）。
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.MaterialTool
{
    /// <summary>One material slot to set: renderer + material index</summary>
    public class MatMenuSet
    {
        public Renderer renderer;
        public int index;
        public Material material;
    }

    public class MatMenuOption
    {
        public string name;
        public bool isDefault;
        public List<MatMenuSet> sets = new List<MatMenuSet>();
    }

    public class MatMenuSpec
    {
        public GameObject avatar;
        public Transform parent;     // where the menu object goes
        public string name;          // menu name (also the object name)
        public string param;         // shared parameter name
        public bool saved;
        public List<MatMenuOption> options = new List<MatMenuOption>();
    }

    /// <summary>Filled in by the Modular Avatar part of the kit (needs MA and the avatars SDK)</summary>
    public static class MaterialMenuBridge
    {
        public static Func<MatMenuSpec, GameObject> Build;
    }

    public partial class MaterialWindow
    {
        const string MenuHolderName = "KaihenKit_MaterialMenus";

        class MenuChoice
        {
            public string name;
            public bool color;                 // true = color-adjusted copies of the current materials
            public float h, s = 100f, v = 100f;
            public Dictionary<Material, Material> mats = new Dictionary<Material, Material>(); // current → material for this choice (missing = keep)
        }

        readonly List<MenuChoice> _menuChoices = new List<MenuChoice>();
        string _menuName = "";
        bool _menuSaved = true;
        Vector2 _menuScroll;
        // Scene preview: the renderers' materials before the preview
        Dictionary<Renderer, Material[]> _menuBackup;
        MenuChoice _menuPreviewing;

        void DrawMenu()
        {
            EditorGUILayout.HelpBox(
                "ゲームの中で、Expression メニューからマテリアルを切り替えられるようにします（例：服を「いつもの／白／黒」で切り替え）。\n" +
                "アバターの下に Modular Avatar のメニューを足すだけで、アバター本体や FX は変えません。", MessageType.None);
            if (MaterialMenuBridge.Build == null)
            {
                EditorGUILayout.HelpBox("この機能には Modular Avatar と、アバター用の VRChat SDK が必要です。", MessageType.Warning);
                return;
            }

            _menuScroll = EditorGUILayout.BeginScrollView(_menuScroll);
            var sel = Selected();
            if (sel.Count == 0)
            {
                EditorGUILayout.HelpBox("左の一覧で、切り替えたいマテリアルにチェックを入れてください（いくつでも。衣装で絞り込んで「全選択」が便利です）。", MessageType.Info);
                DrawMadeMenus();
                EditorGUILayout.EndScrollView();
                return;
            }

            // ① 切り替える場所
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                PanelHeader("① 切り替える場所", "左の一覧でチェックしたマテリアル", DstColor);
                GUILayout.Label(sel.Count + " 個：" + string.Join("、", sel.Select(r => r.mat.name).Take(5).ToArray()) + (sel.Count > 5 ? " …" : ""), EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("メニューの名前", GUILayout.Width(90));
                    if (string.IsNullOrEmpty(_menuName)) _menuName = DefaultMenuName(sel);
                    _menuName = EditorGUILayout.TextField(_menuName);
                }
                _menuSaved = EditorGUILayout.ToggleLeft(new GUIContent("選んだ色を覚えておく", "ワールドを移動したり、入り直したりしても、選んだ色のままにします"), _menuSaved);
            }

            // ② 選択肢
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                PanelHeader("② 選択肢", "メニューに並ぶ色。👁 でシーンで確認できます", SrcColor);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("0", EditorStyles.centeredGreyMiniLabel, GUILayout.Width(14));
                    GUILayout.Label("いつもの（今の見た目）", EditorStyles.boldLabel, GUILayout.Width(150));
                    foreach (var r in sel.Take(6)) MatThumb(r.mat, 28);
                    GUILayout.FlexibleSpace();
                }
                MenuChoice remove = null;
                for (int i = 0; i < _menuChoices.Count; i++)
                {
                    var c = _menuChoices[i];
                    bool previewing = _menuPreviewing == c;
                    var rr = EditorGUILayout.BeginVertical();
                    if (previewing) EditorGUI.DrawRect(rr, new Color(SrcColor.r, SrcColor.g, SrcColor.b, 0.18f));
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label((i + 1).ToString(), EditorStyles.centeredGreyMiniLabel, GUILayout.Width(14));
                        c.name = EditorGUILayout.TextField(c.name, GUILayout.Width(150));
                        if (c.color)
                        {
                            GUILayout.Label("色を変えたコピー", EditorStyles.miniLabel);
                        }
                        else
                        {
                            foreach (var r in sel.Take(6))
                            {
                                c.mats.TryGetValue(r.mat, out var m);
                                var nm = (Material)EditorGUILayout.ObjectField(m, typeof(Material), false, GUILayout.Width(40), GUILayout.Height(28));
                                if (nm != m)
                                {
                                    if (nm == null) c.mats.Remove(r.mat);
                                    else c.mats[r.mat] = nm;
                                }
                            }
                            if (sel.Count > 6) GUILayout.Label("+" + (sel.Count - 6), EditorStyles.miniLabel);
                        }
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button(new GUIContent(previewing ? "👁 戻す" : "👁", previewing ? "シーンの見た目を元に戻します" : "この色をシーンで確認します（メニューを作るときに元に戻ります）"), GUILayout.Width(previewing ? 56 : 30)))
                        {
                            if (previewing) EndMenuPreview();
                            else PreviewChoice(c, sel);
                            GUIUtility.ExitGUI();
                        }
                        if (GUILayout.Button(new GUIContent("✕", "この選択肢を消す"), GUILayout.Width(24))) remove = c;
                    }
                    if (c.color)
                    {
                        EditorGUI.BeginChangeCheck();
                        c.h = SliderRow("色合い", "色相をずらします", c.h, -180f, 180f, "°");
                        c.s = SliderRow("鮮やかさ", "0% で白黒", c.s, 0f, 200f, "%");
                        c.v = SliderRow("明るさ", "100% で元のまま", c.v, 0f, 200f, "%");
                        if (EditorGUI.EndChangeCheck() && previewing) PreviewChoice(c, sel);
                    }
                    else if (!sel.Any(r => c.mats.ContainsKey(r.mat)))
                    {
                        GUILayout.Label("　マテリアルが入っていません（上の欄に Project からドラッグ）", EditorStyles.miniLabel);
                    }
                    else
                    {
                        int keep = sel.Count(r => !c.mats.ContainsKey(r.mat));
                        if (keep > 0) GUILayout.Label("　空の欄（" + keep + " 個）は、いつものまま", EditorStyles.miniLabel);
                    }
                    EditorGUILayout.EndVertical();
                    GUILayout.Space(2);
                }
                if (remove != null)
                {
                    if (_menuPreviewing == remove) EndMenuPreview();
                    _menuChoices.Remove(remove);
                }

                // 選択肢を足す
                GUILayout.Space(4);
                GUILayout.Label("選択肢を足す", EditorStyles.boldLabel);
                var colorable = sel.Count(r => ColorKindOf(r.mat) != ColorKind.None);
                using (new EditorGUI.DisabledScope(colorable == 0))
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent("⚪ 白", "白黒にして明るくしたコピー（元が濃い色だと白くなりきりません。ショップの色違いがあればそちらがきれいです）"), GUILayout.Height(24))) AddColorChoice("白", 0f, 0f, 170f);
                    if (GUILayout.Button(new GUIContent("⚫ 黒", "白黒にして暗くしたコピー"), GUILayout.Height(24))) AddColorChoice("黒", 0f, 0f, 30f);
                    if (GUILayout.Button(new GUIContent("モノクロ", "白黒にしたコピー"), GUILayout.Height(24))) AddColorChoice("モノクロ", 0f, 0f, 100f);
                    if (GUILayout.Button(new GUIContent("🌈 色を作る", "スライダーで好きな色にしたコピー"), GUILayout.Height(24))) AddColorChoice("カラー" + (_menuChoices.Count + 1), 120f, 100f, 100f);
                }
                if (colorable < sel.Count)
                    GUILayout.Label(colorable == 0 ? "色を変えたコピーは lilToon・Poiyomi（ロックなし）だけです" : "色を変えたコピーは、lilToon・Poiyomi（ロックなし）の " + colorable + " 個だけ変わります", EditorStyles.wordWrappedMiniLabel);

                // 色違いのマテリアルから（「🎨 色」タブの着せ替えと同じ探し方）
                DrawMenuVariants(sel);
                if (GUILayout.Button(new GUIContent("+ 空の選択肢（マテリアルを手で入れる）", "Project からマテリアルをドラッグして入れます"), GUILayout.Height(20)))
                    _menuChoices.Add(new MenuChoice { name = "選択肢" + (_menuChoices.Count + 1) });
            }

            // ③ 作る
            GUILayout.Space(4);
            bool ready = _menuChoices.Count > 0 && !string.IsNullOrEmpty(_menuName.Trim());
            using (new EditorGUI.DisabledScope(!ready))
            {
                string label = _menuChoices.Count == 0 ? "選択肢を 1 つ以上足してください"
                    : "🎮 メニュー「" + _menuName.Trim() + "」を作る（いつもの + " + _menuChoices.Count + " 色）";
                if (GUILayout.Button(label, GUILayout.Height(32))) BuildMenu(sel);
            }
            GUILayout.Label(_menuChoices.Count + 1 <= 2 ? "同期パラメーター：1 bit" : "同期パラメーター：8 bit（3 択以上）", EditorStyles.miniLabel);
            DrawMadeMenus();
            EditorGUILayout.EndScrollView();
            if (AssetPreview.IsLoadingAssetPreviews()) Repaint();
        }

        string DefaultMenuName(List<MatRow> sel)
        {
            var tops = sel.SelectMany(r => r.outfits).Where(g => g != null).Distinct().ToList();
            return tops.Count == 1 ? tops[0].name + " の色" : "マテリアルの色";
        }

        void AddColorChoice(string name, float h, float s, float v)
        {
            string n = name;
            for (int i = 2; _menuChoices.Any(c => c.name == n); i++) n = name + i;
            _menuChoices.Add(new MenuChoice { name = n, color = true, h = h, s = s, v = v });
        }

        /// <summary>Color variants of the first selected material, as thumbnails (same search as the variants tab). Click = add a choice</summary>
        void DrawMenuVariants(List<MatRow> sel)
        {
            var cur = sel[0];
            if (_varFor != cur.mat)
            {
                _alignPlan.Clear();
                FindVariants(cur.mat);
            }
            GUILayout.Space(2);
            GUILayout.Label("衣装の色違いから（「" + cur.mat.name + "」の近くを探します。押すと選択肢に足します）", EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _varSearch = KitUtil.SearchBox(_varSearch);
                bool w = GUILayout.Toggle(_varWide, new GUIContent("広く探す", "1 つ上のフォルダまで広げて探します（見つからないとき用）"), EditorStyles.toolbarButton, GUILayout.Width(60));
                if (w != _varWide)
                {
                    _varWide = w;
                    FindVariants(cur.mat);
                    GUIUtility.ExitGUI();
                }
                _varThumb = GUILayout.HorizontalSlider(_varThumb, 48, 128, GUILayout.Width(50));
            }
            var list = string.IsNullOrEmpty(_varSearch) ? _varList : _varList.Where(m => KitUtil.Search(_varSearch, m.name)).ToList();
            GUILayout.Label("探した場所: " + (_varFolder ?? "（不明）") + "　見つかった " + list.Count + " 個　似ている順", EditorStyles.wordWrappedMiniLabel);
            if (list.Count == 0)
            {
                GUILayout.Label("色違いが見つかりませんでした。「広く探す」を押すか、「+ 空の選択肢」で Project から入れてください。", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            float width = position.width - Mathf.Max(230, position.width * 0.4f) - 40;
            int cols = Mathf.Max(1, Mathf.FloorToInt(width / (_varThumb + 6)));
            var shown = list.Take(VariantMax).ToList();
            for (int i = 0; i < shown.Count; i += cols)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int j = i; j < Mathf.Min(shown.Count, i + cols); j++)
                    {
                        var m = shown[j];
                        bool used = _menuChoices.Any(c => !c.color && c.mats.TryGetValue(cur.mat, out var x) && x == m);
                        using (new EditorGUILayout.VerticalScope(GUILayout.Width(_varThumb)))
                        {
                            var tex = AssetPreview.GetAssetPreview(m) ?? AssetPreview.GetMiniThumbnail(m);
                            var r = GUILayoutUtility.GetRect(_varThumb, _varThumb, GUILayout.Width(_varThumb), GUILayout.Height(_varThumb));
                            if (GUI.Button(r, new GUIContent(tex, m.name + "\n" + AssetDatabase.GetAssetPath(m) + (used ? "\nもう選択肢に入っています" : "\n押すと選択肢に足します"))))
                                AddVariantChoice(sel, m);
                            if (used && Event.current.type == EventType.Repaint) Badge(new Rect(r.xMax - 24, r.y + 2, 22, 16), "済", CopyChip);
                            GUILayout.Label(m.name, EditorStyles.miniLabel, GUILayout.Width(_varThumb));
                        }
                    }
                    GUILayout.FlexibleSpace();
                }
            }
        }

        /// <summary>
        /// Add a choice that puts this variant on the first selected material. The other selected materials get
        /// the same color when one is found next to them (e.g. Top_Black → Top_White, so Skirt_Black → Skirt_White).
        /// </summary>
        void AddVariantChoice(List<MatRow> sel, Material to)
        {
            var cur = sel[0];
            var origin = OriginOf(cur.mat);
            DiffWords(origin.name, to.name, out var wa, out var wb);
            string name = string.IsNullOrEmpty(wb) || wb.Length > 20 ? to.name : wb;
            var mats = new Dictionary<Material, Material> { [cur.mat] = to };
            if (!string.IsNullOrEmpty(wa) && !string.IsNullOrEmpty(wb))
            {
                var byFolder = new Dictionary<string, List<Material>>();
                foreach (var row in sel.Skip(1))
                {
                    var o = OriginOf(row.mat);
                    int idx = o.name.IndexOf(wa, StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) continue;
                    string want = o.name.Substring(0, idx) + wb + o.name.Substring(idx + wa.Length);
                    string folder = VariantFolder(o, _varWide);
                    if (folder == null) continue;
                    if (!byFolder.TryGetValue(folder, out var list)) byFolder[folder] = list = MaterialsIn(folder);
                    var hit = list.FirstOrDefault(m => string.Equals(m.name, want, StringComparison.OrdinalIgnoreCase));
                    if (hit != null) mats[row.mat] = hit;
                }
            }
            // Same name already there: fill that choice instead of adding a second one
            var same = _menuChoices.FirstOrDefault(c => !c.color && c.name == name);
            if (same != null) foreach (var kv in mats) same.mats[kv.Key] = kv.Value;
            else _menuChoices.Add(new MenuChoice { name = name, mats = mats });
            ShowNotification(new GUIContent("「" + name + "」を足しました（" + mats.Count + " / " + sel.Count + " 個に色違いあり）"));
            GUIUtility.ExitGUI();
        }

        string MenuMaterialFolder(string menuName) => MaterialFolder() + "/Menu/" + KitUtil.SafeFileName(menuName);

        /// <summary>A color-adjusted copy of src for this choice. Reuses the same file (and GUID) when made again</summary>
        Material ColorCopy(Material src, MenuChoice c, string folder)
        {
            KitUtil.EnsureFolder(folder);
            string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(src));
            string path = folder + "/" + KitUtil.SafeFileName(OriginOf(src).name + "_" + c.name) + "_" + (guid.Length >= 4 ? guid.Substring(0, 4) : "x") + ".mat";
            var made = new Material(src);
            WriteColor(made, c.h, c.s, c.v);
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null)
            {
                existing.shader = made.shader;
                existing.CopyPropertiesFromMaterial(made);
                existing.shaderKeywords = made.shaderKeywords;
                existing.renderQueue = made.renderQueue;
                EditorUtility.SetDirty(existing);
                UnityEngine.Object.DestroyImmediate(made);
                return existing;
            }
            AssetDatabase.CreateAsset(made, path);
            var imp = AssetImporter.GetAtPath(path);
            if (imp != null && !string.IsNullOrEmpty(guid))
            {
                imp.userData = SourceTag + guid;
                EditorUtility.SetDirty(imp);
                AssetDatabase.WriteImportSettingsIfDirty(path);
            }
            return made;
        }

        /// <summary>current material → material for this choice (only the ones that change)</summary>
        Dictionary<Material, Material> ResolveChoice(MenuChoice c, List<MatRow> sel, string folder)
        {
            var map = new Dictionary<Material, Material>();
            foreach (var r in sel)
            {
                if (c.color)
                {
                    if (ColorKindOf(r.mat) != ColorKind.None) map[r.mat] = ColorCopy(r.mat, c, folder);
                }
                else if (c.mats.TryGetValue(r.mat, out var m) && m != null && m != r.mat) map[r.mat] = m;
            }
            return map;
        }

        void PreviewChoice(MenuChoice c, List<MatRow> sel)
        {
            EndCompareView();
            if (_menuBackup == null) _menuBackup = new Dictionary<Renderer, Material[]>();
            foreach (var r in sel.SelectMany(x => x.users).Distinct())
                if (r != null && !_menuBackup.ContainsKey(r)) _menuBackup[r] = r.sharedMaterials;
            var map = ResolveChoice(c, sel, MenuMaterialFolder(_menuName));
            foreach (var kv in _menuBackup)
            {
                if (kv.Key == null) continue;
                var arr = (Material[])kv.Value.Clone();
                for (int i = 0; i < arr.Length; i++)
                    if (arr[i] != null && map.TryGetValue(arr[i], out var to)) arr[i] = to;
                kv.Key.sharedMaterials = arr;
            }
            _menuPreviewing = c;
            SceneView.RepaintAll();
        }

        /// <summary>Put the scene back as it was before the preview</summary>
        void EndMenuPreview(bool repaint = true)
        {
            if (_menuBackup == null) return;
            foreach (var kv in _menuBackup)
                if (kv.Key != null) kv.Key.sharedMaterials = kv.Value;
            _menuBackup = null;
            _menuPreviewing = null;
            if (repaint) SceneView.RepaintAll();
        }

        static string MenuParam(string menuName)
        {
            // Stable, ASCII-only name from the menu name
            uint h = 2166136261;
            foreach (char ch in menuName) { h ^= ch; h *= 16777619; }
            return "KaihenKit/MatMenu/" + h.ToString("x8");
        }

        Transform MenuHolder(bool create)
        {
            var t = _avatar.transform.Find(MenuHolderName);
            if (t != null || !create) return t;
            var go = new GameObject(MenuHolderName);
            Undo.RegisterCreatedObjectUndo(go, "ゲーム内で切替");
            go.transform.SetParent(_avatar.transform, false);
            return go.transform;
        }

        void BuildMenu(List<MatRow> sel)
        {
            EndMenuPreview();
            string name = _menuName.Trim();
            var holder = MenuHolder(false);
            var old = holder != null ? holder.Find(name) : null;
            if (old != null && !EditorUtility.DisplayDialog("ゲーム内で切替", "「" + name + "」のメニューはもうあります。作り直しますか？", "作り直す", "キャンセル"))
                GUIUtility.ExitGUI();

            string folder = MenuMaterialFolder(name);
            var spec = new MatMenuSpec { avatar = _avatar, name = name, param = MenuParam(name), saved = _menuSaved };
            spec.options.Add(new MatMenuOption { name = "いつもの", isDefault = true });
            int empty = 0;
            foreach (var c in _menuChoices)
            {
                var map = ResolveChoice(c, sel, folder);
                var opt = new MatMenuOption { name = string.IsNullOrEmpty(c.name) ? "選択肢" + spec.options.Count : c.name };
                foreach (var r in sel)
                {
                    if (!map.TryGetValue(r.mat, out var to)) continue;
                    foreach (var rend in r.users)
                    {
                        if (rend == null) continue;
                        var arr = rend.sharedMaterials;
                        for (int i = 0; i < arr.Length; i++)
                            if (arr[i] == r.mat) opt.sets.Add(new MatMenuSet { renderer = rend, index = i, material = to });
                    }
                }
                if (opt.sets.Count == 0) empty++;
                spec.options.Add(opt);
            }
            AssetDatabase.SaveAssets();

            Undo.SetCurrentGroupName("ゲーム内で切替");
            int group = Undo.GetCurrentGroup();
            if (old != null) Undo.DestroyObjectImmediate(old.gameObject);
            spec.parent = MenuHolder(true);
            var made = MaterialMenuBridge.Build(spec);
            Undo.CollapseUndoOperations(group);
            if (made != null)
            {
                Selection.activeGameObject = made;
                EditorGUIUtility.PingObject(made);
            }
            string msg = "メニュー「" + name + "」を作りました（" + spec.options.Count + " 択）";
            if (empty > 0) msg += "　変わらない選択肢が " + empty + " 個あります";
            ShowNotification(new GUIContent(msg));
            Debug.Log("[改変キット] " + msg);
            GUIUtility.ExitGUI();
        }

        void DrawMadeMenus()
        {
            var holder = _avatar != null ? MenuHolder(false) : null;
            if (holder == null || holder.childCount == 0) return;
            GUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("作ったメニュー（Expression メニューに出ます）", EditorStyles.boldLabel);
                GameObject del = null;
                foreach (Transform t in holder)
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label("🎮 " + t.name + "（" + t.childCount + " 択）");
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button("選択", GUILayout.Width(44))) { Selection.activeGameObject = t.gameObject; EditorGUIUtility.PingObject(t.gameObject); }
                        if (GUILayout.Button("名前を使う", GUILayout.Width(70))) _menuName = t.name;
                        if (GUILayout.Button("削除", GUILayout.Width(44))) del = t.gameObject;
                    }
                if (del != null)
                {
                    Undo.DestroyObjectImmediate(del);
                    if (holder != null && holder.childCount == 0) Undo.DestroyObjectImmediate(holder.gameObject);
                    GUIUtility.ExitGUI();
                }
                GUILayout.Label("同じ名前で作ると、作り直しになります。色のコピーは " + MaterialFolder() + "/Menu に入ります", EditorStyles.wordWrappedMiniLabel);
            }
        }
    }
}
#endif
