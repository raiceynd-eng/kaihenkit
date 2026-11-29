// 衣装セットアップの追加タブ：貫通対策・コーデ・メニューアイコン撮影
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;

using KitIcon = KaihenKit.Core.IconCapture;

namespace KaihenKit.Outfit
{
    public partial class OutfitToggleGeneratorWindow
    {
        // ═════════════════════════ タブ4: 貫通対策 ═════════════════════════

        static readonly string[] ShrinkKeys =
            { "shrink", "縮", "hide", "消", "_off", "off_", "cut", "kill", "delete", "del_", "隠", "非表示", "mask", "smaller", "細" };

        static readonly string[][][] PartMap =
        {
            new[]
            {
                new[] { "sock", "stocking", "tights", "knee", "ソックス", "タイツ", "ストッキング", "ニーハイ", "靴下", "legwear", "garter", "ガーター" },
                new[] { "leg", "foot", "thigh", "calf", "knee", "toe", "足", "脚", "もも", "ふくらはぎ", "膝" }
            },
            new[]
            {
                new[] { "shoe", "boot", "sneaker", "heel", "sandal", "loafer", "ブーツ", "靴", "シューズ", "ヒール", "ローファー" },
                new[] { "foot", "toe", "ankle", "足", "つま先", "足首" }
            },
            new[]
            {
                new[] { "top", "shirt", "jacket", "coat", "hoodie", "parka", "sweater", "knit", "blouse", "dress", "onepiece", "outer", "vest", "cardigan", "トップス", "シャツ", "ジャケット", "コート", "パーカー", "ニット", "ブラウス", "ワンピ", "ドレス", "アウター", "ベスト", "カーディガン" },
                new[] { "chest", "breast", "bust", "body", "upper", "waist", "belly", "stomach", "arm", "shoulder", "胸", "腕", "肩", "お腹", "腹", "上半身", "腰" }
            },
            new[]
            {
                new[] { "pants", "skirt", "shorts", "bottom", "trousers", "jeans", "スカート", "パンツ", "ショート", "ズボン", "ボトム" },
                new[] { "hip", "thigh", "butt", "waist", "crotch", "尻", "もも", "腰", "股" }
            },
            new[]
            {
                new[] { "glove", "armcover", "arm_cover", "sleeve", "手袋", "グローブ", "アームカバー", "袖" },
                new[] { "hand", "finger", "wrist", "arm", "手", "指", "手首", "腕" }
            },
            new[]
            {
                new[] { "bra", "underwear", "inner", "bikini", "swim", "下着", "インナー", "ブラ", "水着" },
                new[] { "breast", "chest", "nipple", "胸", "乳" }
            },
        };

        static readonly string[] GuardModeLabels = { "シェイプキーを100にする（Set）", "隠れる部分のメッシュを消す（Delete・軽い）" };

        readonly Dictionary<GameObject, HashSet<string>> guardPicks = new Dictionary<GameObject, HashSet<string>>();
        readonly Dictionary<GameObject, bool> guardOpen = new Dictionary<GameObject, bool>();
        bool guardShowAll;
        int guardMode;
        string guardFilter = "";
        GameObject guardInitFor;

        List<string> BodyShapeNames(bool all)
        {
            var list = new List<string>();
            if (body == null || body.sharedMesh == null) return list;
            var m = body.sharedMesh;
            for (int i = 0; i < m.blendShapeCount; i++)
            {
                string n = m.GetBlendShapeName(i);
                if (n.StartsWith("vrc.")) continue;
                if (all || KitUtil.HasAny(n, ShrinkKeys)) list.Add(n);
            }
            return list;
        }

        HashSet<string> Suggest(GameObject part, List<string> shrinkShapes)
        {
            var result = new HashSet<string>();
            string text = part.name + " " + string.Join(" ", part.GetComponentsInChildren<Renderer>(true).Select(r => r.name).ToArray());
            foreach (var row in PartMap)
            {
                if (!KitUtil.HasAny(text, row[0])) continue;
                foreach (var s in shrinkShapes)
                    if (KitUtil.HasAny(s, row[1])) result.Add(s);
            }
            return result;
        }

        void InitGuardPicks()
        {
            guardPicks.Clear();
            var shrink = BodyShapeNames(false);
            foreach (var p in parts)
            {
                if (p.go == null) continue;
                var existing = ExistingGuard(p.go);
                guardPicks[p.go] = existing.Count > 0 ? existing : Suggest(p.go, shrink);
            }
            guardInitFor = outfitRoot;
        }

        HashSet<string> ExistingGuard(GameObject go)
        {
            var set = new HashSet<string>();
            var sc = go.GetComponent<ModularAvatarShapeChanger>();
            if (sc == null || sc.Shapes == null) return set;
            foreach (var c in sc.Shapes)
            {
                var target = c.Object?.Get(sc);
                if (target == null || body == null || target != body.gameObject) continue;
                set.Add(c.ShapeName);
            }
            return set;
        }

        void DrawShapeGuardTab()
        {
            Section("衣装を着たとき、体の貫通を防ぐ",
                "パーツが表示されているときだけ、体の「縮める・隠す」系のシェイプキーを効かせます（MA Shape Changer）。\n" +
                "パーツ名から候補を自動で選びます（例: ソックス → 脚・足のキー）。トグルでパーツを消すと、体も元に戻ります。");

            if (outfitRoot == null || body == null) { Need("衣装と体メッシュを指定してください。"); return; }
            if (guardInitFor != outfitRoot || guardPicks.Count == 0) InitGuardPicks();

            var shapes = BodyShapeNames(guardShowAll);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                guardMode = EditorGUILayout.Popup("やり方", guardMode, GuardModeLabels);
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool all = EditorGUILayout.ToggleLeft("縮小・非表示系以外のキーも出す", guardShowAll);
                    if (all != guardShowAll) guardShowAll = all;
                    if (GUILayout.Button("おすすめを選び直す", EditorStyles.miniButton, GUILayout.Width(110))) InitGuardPicks();
                }
                guardFilter = EditorGUILayout.TextField("キーを絞り込み", guardFilter);
                if (!guardShowAll && shapes.Count == 0)
                    EditorGUILayout.HelpBox("体に「shrink / 縮 / hide / 消」などを含むシェイプキーが見つかりません。上のチェックで全部のキーから選べます。", MessageType.Info);
            }

            var filtered = string.IsNullOrEmpty(guardFilter) ? shapes : shapes.Where(s => KitUtil.Has(s, guardFilter)).ToList();
            int i = 0;
            foreach (var p in parts)
            {
                if (p.go == null) continue;
                HashSet<string> set;
                if (!guardPicks.TryGetValue(p.go, out set)) guardPicks[p.go] = set = new HashSet<string>();
                bool open;
                guardOpen.TryGetValue(p.go, out open);
                var r = EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                if (i++ % 2 == 0) EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.06f));
                using (new EditorGUILayout.HorizontalScope())
                {
                    guardOpen[p.go] = EditorGUILayout.Foldout(open, p.go.name, true);
                    GUILayout.Label(set.Count == 0 ? "なし" : string.Join(", ", set.Take(3).ToArray()) + (set.Count > 3 ? " …" : ""),
                        EditorStyles.miniLabel, GUILayout.MaxWidth(220));
                    bool has = p.go.GetComponent<ModularAvatarShapeChanger>() != null;
                    if (has) GUILayout.Label("✓設定済", EditorStyles.miniLabel, GUILayout.Width(48));
                    if (GUILayout.Button("選択", EditorStyles.miniButton, GUILayout.Width(36))) EditorGUIUtility.PingObject(p.go);
                }
                if (guardOpen[p.go])
                {
                    foreach (var s in filtered)
                    {
                        bool on = set.Contains(s);
                        bool n = EditorGUILayout.ToggleLeft(s, on);
                        if (n && !on) set.Add(s);
                        if (!n && on) set.Remove(s);
                    }
                    if (filtered.Count == 0) GUILayout.Label("キーがありません", EditorStyles.centeredGreyMiniLabel);
                }
                EditorGUILayout.EndVertical();
            }

            bool exists = outfitRoot.GetComponentsInChildren<ModularAvatarShapeChanger>(true).Length > 0;
            ExistingLine(exists, "貫通対策");
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!guardPicks.Values.Any(v => v.Count > 0)))
                    if (BigButton(exists ? "貫通対策を更新" : "貫通対策を設定")) Run("貫通対策", GenerateGuard);
                using (new EditorGUI.DisabledScope(!exists))
                    if (DeleteButton()) Run("貫通対策削除", DeleteGuard);
            }
        }

        string GenerateGuard()
        {
            var bodyRefObj = body.gameObject;
            int count = 0, shapesTotal = 0;
            foreach (var kv in guardPicks)
            {
                var go = kv.Key;
                if (go == null) continue;
                var sc = go.GetComponent<ModularAvatarShapeChanger>();
                var keep = new List<ChangedShape>();
                if (sc != null && sc.Shapes != null)
                    keep.AddRange(sc.Shapes.Where(c => c.Object?.Get(sc) != bodyRefObj));

                if (kv.Value.Count == 0)
                {
                    if (sc == null) continue;
                    if (keep.Count == 0) { Undo.DestroyObjectImmediate(sc); continue; }
                }
                if (sc == null) sc = Undo.AddComponent<ModularAvatarShapeChanger>(go);
                Undo.RecordObject(sc, "貫通対策");
                foreach (var s in kv.Value.OrderBy(x => x))
                {
                    var r = new AvatarObjectReference();
                    r.Set(bodyRefObj);
                    keep.Add(new ChangedShape
                    {
                        Object = r,
                        ShapeName = s,
                        ChangeType = guardMode == 1 ? ShapeChangeType.Delete : ShapeChangeType.Set,
                        Value = 100f
                    });
                    shapesTotal++;
                }
                sc.Shapes = keep;
                EditorUtility.SetDirty(sc);
                if (kv.Value.Count > 0) count++;
            }
            return $"{count}個のパーツに貫通対策を設定しました（キー {shapesTotal}件）。シーンビューで見た目が変わっていれば成功です";
        }

        string DeleteGuard()
        {
            var list = outfitRoot.GetComponentsInChildren<ModularAvatarShapeChanger>(true);
            if (!EditorUtility.DisplayDialog("貫通対策", $"この衣装の Shape Changer を {list.Length}個 削除しますか？", "削除", "キャンセル")) return null;
            foreach (var sc in list) Undo.DestroyObjectImmediate(sc);
            guardPicks.Clear();
            return $"Shape Changer を {list.Length}個 削除しました";
        }

        // ═════════════════════════ タブ5: コーデ ═════════════════════════

        const string CoordsName = "_Coords";
        const string CoordParam = "Coords/Select";

        class ToggleRow
        {
            public string label;
            public string param;
            public ModularAvatarMenuItem item;
            public bool initial;
        }

        class Coord
        {
            public string name;
            public Dictionary<string, bool> values = new Dictionary<string, bool>();
        }

        List<ToggleRow> coordRows = new List<ToggleRow>();
        List<Coord> coords = new List<Coord>();
        VRCAvatarDescriptor coordLoadedFor;
        Vector2 coordScroll;

        string CoordControllerPath()
        {
            return $"{GeneratedDir}/{SafeFileName(avatar.name)}_Coords.controller";
        }

        void ScanCoordRows()
        {
            coordRows.Clear();
            foreach (var item in avatar.GetComponentsInChildren<ModularAvatarMenuItem>(true))
            {
                if (item.Control == null || item.Control.type != VRCExpressionsMenu.Control.ControlType.Toggle) continue;
                if (item.GetComponent<ModularAvatarObjectToggle>() == null) continue;
                if (item.transform.parent != null && item.transform.parent.name == CoordsName) continue;
                string param = item.Control.parameter?.name;
                if (string.IsNullOrEmpty(param)) continue;
                if (coordRows.Any(r => r.param == param)) continue;
                string parent = item.transform.parent != null ? item.transform.parent.name.Replace(GeneratedName, "") : "";
                coordRows.Add(new ToggleRow { label = parent + " / " + item.name, param = param, item = item, initial = item.isDefault });
            }
        }

        void LoadCoords()
        {
            coords.Clear();
            coordLoadedFor = avatar;
            ScanCoordRows();
            var ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(CoordControllerPath());
            if (ctrl == null || ctrl.layers.Length == 0) return;
            var states = ctrl.layers[0].stateMachine.states
                .Select(s => s.state)
                .Where(s => s.name.StartsWith("C") && s.name.Contains(":"))
                .OrderBy(s => int.TryParse(s.name.Substring(1, s.name.IndexOf(':') - 1), out var n) ? n : 999);
            foreach (var st in states)
            {
                var c = new Coord { name = st.name.Substring(st.name.IndexOf(':') + 1) };
                foreach (var b in st.behaviours.OfType<VRCAvatarParameterDriver>())
                    foreach (var p in b.parameters)
                        c.values[p.name] = p.value > 0.5f;
                coords.Add(c);
            }
        }

        void DrawCoordTab()
        {
            Section("コーデ（まとめて着替えるボタン）",
                "アバターにある衣装トグルを組み合わせて「コーデ」として保存し、メニューのボタン1つで切り替えられるようにします。\n" +
                "複数の衣装をまたいで組み合わせられます。トグルは先に「トグル」タブなどで作っておいてください。");

            if (coordLoadedFor != avatar) LoadCoords();

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("＋ コーデを追加（今の初期状態から）", GUILayout.Height(24)))
                {
                    var c = new Coord { name = "コーデ" + (coords.Count + 1) };
                    foreach (var r in coordRows) c.values[r.param] = r.initial;
                    coords.Add(c);
                }
                if (GUILayout.Button("読み直す", GUILayout.Width(70), GUILayout.Height(24))) LoadCoords();
            }

            if (coordRows.Count == 0)
            {
                Need("このアバターに、パラメータ名の付いた衣装トグルが見つかりません。");
                return;
            }

            coordScroll = EditorGUILayout.BeginScrollView(coordScroll, GUILayout.MinHeight(120));
            const float colW = 74f;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("トグル ＼ コーデ", EditorStyles.miniBoldLabel, GUILayout.Width(200));
                for (int c = 0; c < coords.Count; c++)
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.Width(colW)))
                    {
                        coords[c].name = EditorGUILayout.TextField(coords[c].name, GUILayout.Width(colW));
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            if (GUILayout.Button("全ON", EditorStyles.miniButtonLeft)) foreach (var r in coordRows) coords[c].values[r.param] = true;
                            if (GUILayout.Button("×", EditorStyles.miniButtonRight, GUILayout.Width(20))) { coords.RemoveAt(c); GUIUtility.ExitGUI(); }
                        }
                    }
                }
            }
            int i = 0;
            foreach (var r in coordRows)
            {
                var rect = EditorGUILayout.BeginHorizontal();
                if (i++ % 2 == 0) EditorGUI.DrawRect(rect, new Color(0, 0, 0, 0.06f));
                GUILayout.Label(new GUIContent(r.label, r.param), GUILayout.Width(200));
                foreach (var c in coords)
                {
                    bool v;
                    if (!c.values.TryGetValue(r.param, out v)) v = r.initial;
                    c.values[r.param] = GUILayout.Toggle(v, "", GUILayout.Width(colW));
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();

            bool exists = avatar.transform.Find(CoordsName) != null;
            ExistingLine(exists, "コーデ");
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(coords.Count == 0))
                    if (BigButton(exists ? "コーデを作り直す" : "コーデを作成")) Run("コーデ作成", GenerateCoords);
                using (new EditorGUI.DisabledScope(!exists))
                    if (DeleteButton()) Run("コーデ削除", DeleteCoords);
            }
        }

        string GenerateCoords()
        {
            var old = avatar.transform.Find(CoordsName);
            if (old != null) Undo.DestroyObjectImmediate(old.gameObject);

            EnsureFolder(GeneratedDir);
            string path = CoordControllerPath();
            AssetDatabase.DeleteAsset(path);
            var ctrl = AnimatorController.CreateAnimatorControllerAtPath(path);
            ctrl.AddParameter(CoordParam, AnimatorControllerParameterType.Int);
            foreach (var r in coordRows) ctrl.AddParameter(r.param, AnimatorControllerParameterType.Bool);

            var empty = new AnimationClip { name = "Empty" };
            AssetDatabase.AddObjectToAsset(empty, ctrl);

            var sm = ctrl.layers[0].stateMachine;
            var layers = ctrl.layers;
            layers[0].name = "Coords";
            layers[0].defaultWeight = 1f;
            ctrl.layers = layers;
            sm = ctrl.layers[0].stateMachine;

            var idle = sm.AddState("Idle", new Vector3(260, 0, 0));
            idle.motion = empty;
            idle.writeDefaultValues = false;
            sm.defaultState = idle;

            for (int c = 0; c < coords.Count; c++)
            {
                int value = c + 1;
                var st = sm.AddState($"C{value}:{coords[c].name}", new Vector3(560, 60 * c, 0));
                st.motion = empty;
                st.writeDefaultValues = false;
                var drv = st.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
                drv.localOnly = true;
                foreach (var r in coordRows)
                {
                    bool v;
                    if (!coords[c].values.TryGetValue(r.param, out v)) v = r.initial;
                    drv.parameters.Add(new VRC_AvatarParameterDriver.Parameter
                    {
                        type = VRC_AvatarParameterDriver.ChangeType.Set,
                        name = r.param,
                        value = v ? 1 : 0
                    });
                }
                var to = idle.AddTransition(st);
                to.hasExitTime = false;
                to.duration = 0;
                to.AddCondition(AnimatorConditionMode.Equals, value, CoordParam);
                var back = st.AddTransition(idle);
                back.hasExitTime = false;
                back.duration = 0;
                back.AddCondition(AnimatorConditionMode.NotEqual, value, CoordParam);
            }
            EditorUtility.SetDirty(ctrl);
            AssetDatabase.SaveAssets();

            var root = new GameObject(CoordsName);
            Undo.RegisterCreatedObjectUndo(root, "コーデ作成");
            root.transform.SetParent(avatar.transform, false);
            Undo.AddComponent<ModularAvatarMenuInstaller>(root);
            var sub = Undo.AddComponent<ModularAvatarMenuItem>(root);
            sub.Control = new VRCExpressionsMenu.Control { name = "コーデ", type = VRCExpressionsMenu.Control.ControlType.SubMenu };
            sub.MenuSource = SubmenuSource.Children;

            var merge = Undo.AddComponent<ModularAvatarMergeAnimator>(root);
            merge.animator = ctrl;
            merge.layerType = VRCAvatarDescriptor.AnimLayerType.FX;
            merge.pathMode = MergeAnimatorPathMode.Absolute;
            merge.matchAvatarWriteDefaults = true;

            var prm = Undo.AddComponent<ModularAvatarParameters>(root);
            prm.parameters = new List<ParameterConfig>
            {
                new ParameterConfig { nameOrPrefix = CoordParam, syncType = ParameterSyncType.Int, localOnly = true, saved = false, defaultValue = 0 }
            };

            for (int c = 0; c < coords.Count; c++)
            {
                var go = new GameObject(coords[c].name);
                Undo.RegisterCreatedObjectUndo(go, "コーデ作成");
                go.transform.SetParent(root.transform, false);
                var item = Undo.AddComponent<ModularAvatarMenuItem>(go);
                item.Control = new VRCExpressionsMenu.Control
                {
                    name = coords[c].name,
                    type = VRCExpressionsMenu.Control.ControlType.Button,
                    value = c + 1,
                    parameter = new VRCExpressionsMenu.Control.Parameter { name = CoordParam },
                };
                item.isSynced = false;
                item.isSaved = false;
                EditorUtility.SetDirty(item);
            }
            EditorUtility.SetDirty(sub);
            EditorUtility.SetDirty(merge);
            EditorUtility.SetDirty(prm);
            Selection.activeGameObject = root;
            return $"コーデを {coords.Count}個 作成しました（{CoordsName}）";
        }

        string DeleteCoords()
        {
            var old = avatar.transform.Find(CoordsName);
            if (old != null) Undo.DestroyObjectImmediate(old.gameObject);
            return "コーデを削除しました";
        }

        // ═════════════════════════ メニューアイコン撮影 ═════════════════════════

        static readonly string[] AngleNames = { "自動", "正面", "斜め前", "横", "後ろ" };
        const string IconAngleKey = "KaihenKit.Icon.Angle", IconOutlineKey = "KaihenKit.Icon.Outline";

        static KitIcon.Options IconOptions() => new KitIcon.Options
        {
            angle = (KitIcon.Angle)EditorPrefs.GetInt(IconAngleKey, 0),
            outline = EditorPrefs.GetBool(IconOutlineKey, true),
        };

        /// <summary>撮影の設定（向き・縁取り）</summary>
        void DrawIconOptions()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("向き", GUILayout.Width(30));
                int a = EditorPrefs.GetInt(IconAngleKey, 0);
                int na = GUILayout.Toolbar(a, AngleNames, EditorStyles.miniButton);
                if (na != a) EditorPrefs.SetInt(IconAngleKey, na);
                bool o = EditorPrefs.GetBool(IconOutlineKey, true);
                bool no = GUILayout.Toggle(o, new GUIContent("縁取り", "暗い色の服がメニューの背景に埋もれないよう、白い縁を付けます"), EditorStyles.miniButton, GUILayout.Width(52));
                if (no != o) EditorPrefs.SetBool(IconOutlineKey, no);
            }
        }

        string CaptureIcons()
        {
            var holders = FindToggleHolders();
            if (holders.Count == 0) return "トグルがまだありません";
            string folder = $"{GeneratedDir}/Icons/{SafeFileName(avatar.name)}";
            var opt = IconOptions();
            int n = 0, skipped = 0;
            try
            {
                var all = holders.SelectMany(h => h.GetComponentsInChildren<ModularAvatarObjectToggle>(true).Select(t => (h, t))).ToList();
                for (int i = 0; i < all.Count; i++)
                {
                    var (h, toggle) = all[i];
                    var item = toggle.GetComponent<ModularAvatarMenuItem>();
                    if (item == null || toggle.Objects == null) continue;
                    if (EditorUtility.DisplayCancelableProgressBar("アイコン撮影", item.name, i / (float)all.Count)) break;
                    var targets = toggle.Objects.Select(o => o.Object?.Get(toggle)).Where(g => g != null).ToList();
                    if (targets.Count == 0) { skipped++; continue; }
                    var tex = CaptureObjects(targets, opt);
                    if (tex == null) { skipped++; continue; }
                    string p = KitIcon.SaveOverwrite(tex, folder, h.name + "_" + item.name);
                    DestroyImmediate(tex);
                    Undo.RecordObject(item, "アイコン撮影");
                    item.Control.icon = AssetDatabase.LoadAssetAtPath<Texture2D>(p);
                    EditorUtility.SetDirty(item);
                    n++;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            return $"アイコンを {n}個 撮影して設定しました（{folder}）" + (skipped > 0 ? $"　写す物が無いトグル {skipped}個は飛ばしました" : "");
        }

        Texture2D CaptureObjects(List<GameObject> targets, KitIcon.Options opt)
        {
            // 非表示のパーツも写るよう、一時的に表示する（ON にしたときの見た目で撮る）
            var changed = new List<GameObject>();
            try
            {
                foreach (var t in targets)
                    for (var tr = t.transform; tr != null; tr = tr.parent)
                        if (!tr.gameObject.activeSelf)
                        {
                            tr.gameObject.SetActive(true);
                            changed.Add(tr.gameObject);
                        }
                var renderers = targets.SelectMany(t => t.GetComponentsInChildren<Renderer>(false))
                    .Where(r => r is SkinnedMeshRenderer || r is MeshRenderer).Distinct().ToList();
                return KitIcon.Capture(renderers, avatar.transform, opt);
            }
            finally
            {
                foreach (var g in changed) g.SetActive(false);
            }
        }
    }
}
#endif
