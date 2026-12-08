// 衣装メニュー作成の追加タブ：貫通対策・コーデ・メニューアイコン撮影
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

        readonly Dictionary<GameObject, bool> guardOpen = new Dictionary<GameObject, bool>();
        bool guardShowAll;
        int guardMode;
        string guardFilter = "";

        /// <summary>Separator names such as "====== BODY SHRINK ======" (not real keys)</summary>
        static bool IsSeparator(string n)
        {
            if (string.IsNullOrEmpty(n)) return true;
            foreach (var seq in new[] { "===", "---", "***", "###", "~~~", "___" })
                if (n.Contains(seq)) return true;
            return n.Trim().Trim('=', '-', '*', '#', '~', '_', ' ').Length == 0;
        }

        static List<string> ShapeNames(SkinnedMeshRenderer smr, bool all)
        {
            var list = new List<string>();
            if (smr == null || smr.sharedMesh == null) return list;
            var m = smr.sharedMesh;
            for (int i = 0; i < m.blendShapeCount; i++)
            {
                string n = m.GetBlendShapeName(i);
                if (n.StartsWith("vrc.") || IsSeparator(n)) continue;
                if (all || KitUtil.HasAny(n, ShrinkKeys)) list.Add(n);
            }
            return list;
        }

        /// <summary>
        /// The avatar's own meshes that can hide or shrink under clothes: the body mesh, the face mesh, and meshes
        /// placed right under the avatar (outfits are folders with an armature, so they are not picked up)
        /// </summary>
        List<SkinnedMeshRenderer> GuardMeshes()
        {
            var list = new List<SkinnedMeshRenderer>();
            void Add(SkinnedMeshRenderer m)
            {
                if (m == null || m.sharedMesh == null || list.Contains(m)) return;
                if (outfitRoot != null && m.transform.IsChildOf(outfitRoot.transform) && outfitRoot.GetComponent<VRCAvatarDescriptor>() == null) return;
                list.Add(m);
            }
            Add(body);
            if (avatar != null)
            {
                Add(KitUtil.FindFaceMesh(avatar.gameObject));
                foreach (Transform t in avatar.transform)
                {
                    var m = t.GetComponent<SkinnedMeshRenderer>();
                    if (m != null && m.sharedMesh != null && ShapeNames(m, false).Count > 0) Add(m);
                }
            }
            return list;
        }

        /// <summary>Keys this part already sets on this mesh</summary>
        static HashSet<string> GuardKeys(GameObject part, GameObject mesh)
        {
            var set = new HashSet<string>();
            var sc = part.GetComponent<ModularAvatarShapeChanger>();
            if (sc == null || sc.Shapes == null) return set;
            foreach (var c in sc.Shapes)
                if (c != null && c.Object?.Get(sc) == mesh) set.Add(c.ShapeName);
            return set;
        }

        /// <summary>Turn one key on or off for this part right away (Undo)</summary>
        void SetGuard(GameObject part, GameObject mesh, string key, bool on)
        {
            var sc = part.GetComponent<ModularAvatarShapeChanger>();
            if (sc == null)
            {
                if (!on) return;
                sc = Undo.AddComponent<ModularAvatarShapeChanger>(part);
            }
            Undo.RecordObject(sc, "貫通対策");
            var list = sc.Shapes != null ? sc.Shapes.ToList() : new List<ChangedShape>();
            list.RemoveAll(c => c == null || (c.Object?.Get(sc) == mesh && c.ShapeName == key));
            if (on)
            {
                var r = new AvatarObjectReference();
                r.Set(mesh);
                list.Add(new ChangedShape { Object = r, ShapeName = key, ChangeType = guardMode == 1 ? ShapeChangeType.Delete : ShapeChangeType.Set, Value = 100f });
            }
            sc.Shapes = list;
            EditorUtility.SetDirty(sc);
            if (list.Count == 0) Undo.DestroyObjectImmediate(sc);
        }

        /// <summary>Recommended keys for a part, from its name (e.g. socks → leg and foot keys)</summary>
        List<(GameObject mesh, string key)> Suggest(GameObject part, List<SkinnedMeshRenderer> meshes)
        {
            var result = new List<(GameObject, string)>();
            string text = part.name + " " + string.Join(" ", part.GetComponentsInChildren<Renderer>(true).Select(r => r.name).ToArray());
            foreach (var m in meshes)
            {
                var keys = ShapeNames(m, false);
                foreach (var row in PartMap)
                {
                    if (!KitUtil.HasAny(text, row[0])) continue;
                    foreach (var k in keys)
                        if (KitUtil.HasAny(k, row[1]) && !result.Contains((m.gameObject, k))) result.Add((m.gameObject, k));
                }
            }
            return result;
        }

        void DrawShapeGuardTab()
        {
            Section("衣装を着たとき、体の貫通を防ぐ",
                "パーツを開いて、そのパーツを着たときに効かせる体のシェイプキーにチェックを入れます。チェックしたらすぐ反映されます（Undo 可）。\n" +
                "パーツが表示されているあいだだけ効きます（MA Shape Changer）。トグルでパーツを消すと、体も元に戻ります。");

            if (outfitRoot == null || body == null) { Need("衣装と体メッシュを指定してください。"); return; }
            var meshes = GuardMeshes();

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUI.BeginChangeCheck();
                guardMode = EditorGUILayout.Popup("やり方", guardMode, GuardModeLabels);
                if (EditorGUI.EndChangeCheck()) ApplyGuardMode(meshes);
                using (new EditorGUILayout.HorizontalScope())
                {
                    guardShowAll = EditorGUILayout.ToggleLeft("縮小・非表示系以外のキーも出す", guardShowAll);
                    if (GUILayout.Button(new GUIContent("全部におすすめを入れる", "パーツの名前から選んだおすすめのキーを、全部のパーツに入れます（今入っている物はそのまま）"), EditorStyles.miniButton, GUILayout.Width(130)))
                    {
                        Undo.SetCurrentGroupName("貫通対策");
                        int n = 0;
                        foreach (var p in parts.Where(p => p.go != null))
                            foreach (var (m, k) in Suggest(p.go, meshes))
                                if (!GuardKeys(p.go, m).Contains(k)) { SetGuard(p.go, m, k, true); n++; }
                        status = n > 0 ? $"おすすめのキーを {n} 件入れました" : "入れるおすすめはありませんでした";
                        statusType = MessageType.Info;
                    }
                }
                guardFilter = KitUtil.SearchBox(guardFilter);
                GUILayout.Label("見ているメッシュ：" + string.Join("、", meshes.Select(m => m.name).ToArray()), EditorStyles.wordWrappedMiniLabel);
            }

            int i = 0;
            foreach (var p in parts)
            {
                if (p.go == null) continue;
                guardOpen.TryGetValue(p.go, out bool open);
                var sc = p.go.GetComponent<ModularAvatarShapeChanger>();
                var current = sc != null && sc.Shapes != null ? sc.Shapes.Where(c => c != null).ToList() : new List<ChangedShape>();
                var r = EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                if (i++ % 2 == 0) EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.06f));
                using (new EditorGUILayout.HorizontalScope())
                {
                    guardOpen[p.go] = EditorGUILayout.Foldout(open, p.go.name, true);
                    GUILayout.Label(current.Count == 0 ? "なし" : string.Join(", ", current.Select(c => c.ShapeName).Take(3).ToArray()) + (current.Count > 3 ? " …" : ""),
                        EditorStyles.miniLabel, GUILayout.MaxWidth(260));
                    if (GUILayout.Button("選択", EditorStyles.miniButton, GUILayout.Width(36))) EditorGUIUtility.PingObject(p.go);
                }
                if (guardOpen[p.go]) DrawGuardKeys(p.go, sc, meshes);
                EditorGUILayout.EndVertical();
            }

            bool exists = outfitRoot.GetComponentsInChildren<ModularAvatarShapeChanger>(true).Length > 0;
            ExistingLine(exists, "貫通対策");
            using (new EditorGUI.DisabledScope(!exists))
                if (DeleteButton()) Run("貫通対策削除", DeleteGuard);
        }

        void DrawGuardKeys(GameObject part, ModularAvatarShapeChanger sc, List<SkinnedMeshRenderer> meshes)
        {
            var suggest = Suggest(part, meshes);
            if (suggest.Any(x => !GuardKeys(part, x.mesh).Contains(x.key)))
                if (GUILayout.Button("おすすめを入れる（" + string.Join(", ", suggest.Select(x => x.key).Take(3).ToArray()) + (suggest.Count > 3 ? " …" : "") + "）", EditorStyles.miniButton))
                {
                    foreach (var (m, k) in suggest) if (!GuardKeys(part, m).Contains(k)) SetGuard(part, m, k, true);
                    GUIUtility.ExitGUI();
                }
            foreach (var m in meshes)
            {
                var set = GuardKeys(part, m.gameObject);
                var keys = ShapeNames(m, guardShowAll);
                // Keys already set always show (also ones this mesh doesn't have), so they can be turned off
                var missing = set.Where(k => m.sharedMesh.GetBlendShapeIndex(k) < 0).ToList();
                var shown = keys.Concat(set.Where(k => !keys.Contains(k))).Where(k => set.Contains(k) || KitUtil.Search(guardFilter, k)).ToList();
                if (shown.Count == 0) continue;
                string role = m == body ? "（体）" : avatar != null && m == KitUtil.FindFaceMesh(avatar.gameObject) ? "（顔）" : "";
                GUILayout.Label("■ " + m.name + role, EditorStyles.miniBoldLabel);
                foreach (var k in shown)
                {
                    bool on = set.Contains(k);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(12);
                        bool n = EditorGUILayout.ToggleLeft(k, on);
                        if (n != on) { SetGuard(part, m.gameObject, k, n); GUIUtility.ExitGUI(); }
                        if (missing.Contains(k)) GUILayout.Label("このメッシュに無いキー（効きません）", EditorStyles.miniLabel);
                        else if (suggest.Contains((m.gameObject, k))) GUILayout.Label("おすすめ", EditorStyles.miniLabel, GUILayout.Width(50));
                    }
                }
            }
            // Settings for other objects (made by hand or by the shop): show so it is clear they exist
            if (sc != null && sc.Shapes != null)
            {
                var others = sc.Shapes.Where(c => c != null && !meshes.Any(m => c.Object?.Get(sc) == m.gameObject)).ToList();
                if (others.Count > 0)
                    GUILayout.Label("ほかのメッシュへの設定（Inspector で変更）： " + string.Join(", ", others.Select(c => (c.Object?.Get(sc) != null ? c.Object.Get(sc).name : "?") + "/" + c.ShapeName).Take(4).ToArray()), EditorStyles.wordWrappedMiniLabel);
            }
        }

        /// <summary>Changing Set / Delete updates every key this outfit sets on the avatar's meshes</summary>
        void ApplyGuardMode(List<SkinnedMeshRenderer> meshes)
        {
            var type = guardMode == 1 ? ShapeChangeType.Delete : ShapeChangeType.Set;
            foreach (var sc in outfitRoot.GetComponentsInChildren<ModularAvatarShapeChanger>(true))
            {
                if (sc.Shapes == null) continue;
                Undo.RecordObject(sc, "貫通対策");
                foreach (var c in sc.Shapes)
                    if (c != null && meshes.Any(m => c.Object?.Get(sc) == m.gameObject)) c.ChangeType = type;
                EditorUtility.SetDirty(sc);
            }
        }

        string DeleteGuard()
        {
            var list = outfitRoot.GetComponentsInChildren<ModularAvatarShapeChanger>(true);
            if (!EditorUtility.DisplayDialog("貫通対策", $"この衣装の Shape Changer を {list.Length}個 削除しますか？", "削除", "キャンセル")) return null;
            foreach (var sc in list) Undo.DestroyObjectImmediate(sc);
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
            public GameObject outfit;          // どの衣装のトグルか（アバター直下の子）
            public string part;                // パーツ名（表示用）
            public bool master;                // 「全部」トグル
            public List<GameObject> targets = new List<GameObject>();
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
            return KaihenKit.Core.KitUtil.AvatarAssetPath(avatar.gameObject, n => $"{GeneratedDir}/{n}_Coords.controller");
        }

        void ScanCoordRows()
        {
            coordRows.Clear();
            foreach (var item in avatar.GetComponentsInChildren<ModularAvatarMenuItem>(true))
            {
                if (item.Control == null || item.Control.type != VRCExpressionsMenu.Control.ControlType.Toggle) continue;
                var tog = item.GetComponent<ModularAvatarObjectToggle>();
                if (tog == null) continue;
                if (item.transform.parent != null && item.transform.parent.name == CoordsName) continue;
                string param = item.Control.parameter?.name;
                if (string.IsNullOrEmpty(param)) continue;
                if (coordRows.Any(r => r.param == param)) continue;
                var row = new ToggleRow { param = param, item = item, initial = item.isDefault };
                row.targets = (tog.Objects ?? new List<ToggledObject>()).Select(o => o.Object?.Get(tog)).Where(g => g != null).ToList();
                // 衣装 = トグルで切り替える物の、アバター直下の親
                var t0 = row.targets.FirstOrDefault();
                if (t0 != null)
                {
                    var t = t0.transform;
                    while (t.parent != null && t.parent != avatar.transform) t = t.parent;
                    row.outfit = t.parent == avatar.transform ? t.gameObject : null;
                }
                string holder = item.transform.parent != null ? item.transform.parent.name.Replace(GeneratedName, "") : "";
                row.master = row.outfit != null && row.targets.Contains(row.outfit);
                row.part = row.master ? "全部（衣装ごと）" : (string.IsNullOrEmpty(item.Control.name) ? item.name : item.Control.name);
                row.label = (row.outfit != null ? row.outfit.name : holder) + " / " + row.part;
                coordRows.Add(row);
            }
            // 衣装ごと → 「全部」 → パーツ名の順に並べる
            coordRows = coordRows.OrderBy(r => r.outfit != null ? r.outfit.transform.GetSiblingIndex() : 9999)
                .ThenByDescending(r => r.master).ThenBy(r => r.part).ToList();
        }

        /// <summary>衣装の中で、トグルがまだ無いパーツ（表示物のある直下の子）</summary>
        List<GameObject> PartsWithoutToggle(GameObject outfit)
        {
            var toggled = new HashSet<GameObject>(coordRows.Where(r => r.outfit == outfit).SelectMany(r => r.targets));
            if (toggled.Contains(outfit)) toggled.Remove(outfit);
            var result = new List<GameObject>();
            foreach (Transform c in outfit.transform)
            {
                if (c.CompareTag("EditorOnly")) continue;
                if (c.GetComponentsInChildren<Renderer>(true).Length == 0) continue;
                if (c.GetComponent<ModularAvatarMergeArmature>() != null) continue; // 骨
                // そのパーツ自身か、その中の物にトグルがあれば OK
                if (toggled.Any(g => g == c.gameObject || g.transform.IsChildOf(c) || c.IsChildOf(g.transform))) continue;
                result.Add(c.gameObject);
            }
            return result;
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

        int coordSel;
        Dictionary<GameObject, bool> coordPreview; // シーンで見る：元の表示状態

        void DrawCoordTab()
        {
            Section("コーデ（まとめて着替えるボタン）",
                "衣装のパーツを組み合わせて「コーデ」として保存し、メニューのボタン1つで着替えられるようにします。\n" +
                "いくつもの衣装をまたいで組み合わせられます。パーツのトグルは先に「トグル」タブで作っておいてください。");

            if (coordLoadedFor != avatar) LoadCoords();
            if (coordRows.Count == 0)
            {
                Need("このアバターに、衣装のトグルが見つかりません。先に「トグル」タブで作ってください。");
                return;
            }

            // ── コーデの選択（タブ） ──
            using (new EditorGUILayout.HorizontalScope())
            {
                if (coords.Count > 0)
                {
                    coordSel = Mathf.Clamp(coordSel, 0, coords.Count - 1);
                    int ns = GUILayout.Toolbar(coordSel, coords.Select((c, i) => (i + 1) + ". " + c.name).ToArray(), GUILayout.Height(22));
                    if (ns != coordSel)
                    {
                        coordSel = ns;
                        if (coordPreview != null) ApplyCoordPreview();
                    }
                }
                else GUILayout.Label("まだコーデがありません", EditorStyles.centeredGreyMiniLabel, GUILayout.Height(22));
                if (GUILayout.Button(new GUIContent("＋", "新しいコーデ（今の初期状態から）"), GUILayout.Width(26), GUILayout.Height(22)))
                {
                    var c = new Coord { name = "コーデ" + (coords.Count + 1) };
                    foreach (var r in coordRows) c.values[r.param] = r.initial;
                    coords.Add(c);
                    coordSel = coords.Count - 1;
                }
                if (GUILayout.Button(new GUIContent("読み直す", "保存してあるコーデを読み直します（保存していない変更は消えます）"), GUILayout.Width(64), GUILayout.Height(22)))
                {
                    EndCoordPreview();
                    LoadCoords();
                }
            }
            if (coords.Count == 0)
            {
                EditorGUILayout.HelpBox("「＋」でコーデを追加してください。", MessageType.Info);
                return;
            }
            var cur = coords[coordSel];
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("名前", GUILayout.Width(30));
                cur.name = EditorGUILayout.TextField(cur.name);
                if (GUILayout.Button(new GUIContent("複製", "このコーデをコピーして新しいコーデを作ります"), EditorStyles.miniButtonLeft, GUILayout.Width(40)))
                {
                    coords.Add(new Coord { name = cur.name + " コピー", values = new Dictionary<string, bool>(cur.values) });
                    coordSel = coords.Count - 1;
                    GUIUtility.ExitGUI();
                }
                if (GUILayout.Button(new GUIContent("消す", "このコーデを消します"), EditorStyles.miniButtonRight, GUILayout.Width(40)))
                {
                    coords.RemoveAt(coordSel);
                    coordSel = Mathf.Max(0, coordSel - 1);
                    GUIUtility.ExitGUI();
                }
            }

            // ── 衣装ごとにパーツを並べる ──
            coordScroll = EditorGUILayout.BeginScrollView(coordScroll, GUILayout.MinHeight(160));
            bool changed = false;
            foreach (var group in coordRows.GroupBy(r => r.outfit))
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    var rows = group.ToList();
                    var master = rows.FirstOrDefault(r => r.master);
                    int on = rows.Count(r => !r.master && Get(cur, r));
                    int total = rows.Count(r => !r.master);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        string title = group.Key != null ? group.Key.name : "（衣装が分からないトグル）";
                        GUILayout.Label(new GUIContent(title, title), EditorStyles.boldLabel, GUILayout.MinWidth(60));
                        GUILayout.FlexibleSpace();
                        if (total > 0) GUILayout.Label($"{on} / {total} パーツ", EditorStyles.miniLabel);
                        if (GUILayout.Button("全部着る", EditorStyles.miniButtonLeft, GUILayout.Width(56)))
                        {
                            rows.ForEach(r => cur.values[r.param] = true);
                            changed = true;
                        }
                        if (GUILayout.Button("脱ぐ", EditorStyles.miniButtonRight, GUILayout.Width(40)))
                        {
                            rows.ForEach(r => cur.values[r.param] = false);
                            changed = true;
                        }
                    }
                    if (master != null && !Get(cur, master))
                        GUILayout.Label("「全部（衣装ごと）」が OFF なので、この衣装は表示されません。", EditorStyles.wordWrappedMiniLabel);

                    // パーツのボタン（ON は色付き）。幅に合わせて折り返す
                    float maxW = position.width - 50f, x = 0f;
                    EditorGUILayout.BeginHorizontal();
                    foreach (var r in rows)
                    {
                        bool v = Get(cur, r);
                        var content = new GUIContent((v ? "✔ " : "　 ") + r.part, r.item.Control?.icon, r.param);
                        var style = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, imagePosition = ImagePosition.ImageLeft, fixedHeight = 28 };
                        style.normal.textColor = v ? Color.white : new Color(0.65f, 0.65f, 0.65f);
                        float w = Mathf.Min(maxW, style.CalcSize(new GUIContent(content.text)).x + (content.image != null ? 28f : 0f) + 8f);
                        if (x > 0 && x + w > maxW)
                        {
                            EditorGUILayout.EndHorizontal();
                            EditorGUILayout.BeginHorizontal();
                            x = 0f;
                        }
                        x += w + 4f;
                        var bg = GUI.backgroundColor;
                        if (v) GUI.backgroundColor = r.master ? new Color(0.45f, 0.65f, 1f) : new Color(0.4f, 0.85f, 0.5f);
                        if (GUILayout.Button(content, style, GUILayout.Width(w), GUILayout.Height(28)))
                        {
                            cur.values[r.param] = !v;
                            changed = true;
                        }
                        GUI.backgroundColor = bg;
                    }
                    EditorGUILayout.EndHorizontal();

                    // トグルが無いパーツの案内
                    if (group.Key != null)
                    {
                        var missing = PartsWithoutToggle(group.Key);
                        if (missing.Count > 0)
                            EditorGUILayout.HelpBox("トグルが無いパーツ: " + string.Join("、", missing.Select(m => m.name)) +
                                                    "\nコーデで切り替えたいときは、「トグル」タブで作り直してください。", MessageType.None);
                    }
                }
            }
            EditorGUILayout.EndScrollView();
            if (changed && coordPreview != null) ApplyCoordPreview();

            // ── シーンで見る ──
            using (new EditorGUILayout.HorizontalScope())
            {
                bool pv = coordPreview != null;
                bool npv = GUILayout.Toggle(pv, new GUIContent(pv ? "👀 シーンで見ています（押すと元に戻す）" : "👀 シーンで見る", "選んでいるコーデの着こなしを、シーンのアバターで確認します。元の表示状態には戻せます"), GUI.skin.button, GUILayout.Height(24));
                if (npv != pv)
                {
                    if (npv) ApplyCoordPreview();
                    else EndCoordPreview();
                }
            }

            bool exists = avatar.transform.Find(CoordsName) != null;
            ExistingLine(exists, "コーデ");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (BigButton(exists ? "コーデを作り直す" : "コーデを作成"))
                {
                    EndCoordPreview();
                    Run("コーデ作成", GenerateCoords);
                }
                using (new EditorGUI.DisabledScope(!exists))
                    if (DeleteButton())
                    {
                        EndCoordPreview();
                        Run("コーデ削除", DeleteCoords);
                    }
            }
        }

        void OnDisable() => EndCoordPreview();

        static bool Get(Coord c, ToggleRow r) => c.values.TryGetValue(r.param, out var v) ? v : r.initial;

        /// <summary>選んでいるコーデのとおりに、シーンのパーツを表示・非表示にする（元の状態は覚えておく）</summary>
        void ApplyCoordPreview()
        {
            if (coords.Count == 0) return;
            var cur = coords[Mathf.Clamp(coordSel, 0, coords.Count - 1)];
            if (coordPreview == null) coordPreview = new Dictionary<GameObject, bool>();
            // パーツ → 衣装ごと（「全部」）の順に当てる
            foreach (var r in coordRows.OrderBy(r => r.master))
            {
                var tog = r.item.GetComponent<ModularAvatarObjectToggle>();
                bool on = Get(cur, r);
                foreach (var o in tog.Objects)
                {
                    var g = o.Object?.Get(tog);
                    if (g == null) continue;
                    if (!coordPreview.ContainsKey(g)) coordPreview[g] = g.activeSelf;
                    // メニュー ON のときの状態：Inverted でなければ o.Active、Inverted なら元の状態
                    bool active = tog.Inverted ? (on ? coordPreview[g] : o.Active) : (on ? o.Active : coordPreview[g]);
                    if (r.master && !on) active = false;
                    g.SetActive(active);
                }
            }
            SceneView.RepaintAll();
        }

        void EndCoordPreview()
        {
            if (coordPreview == null) return;
            foreach (var kv in coordPreview)
                if (kv.Key != null) kv.Key.SetActive(kv.Value);
            coordPreview = null;
            SceneView.RepaintAll();
        }

        string GenerateCoords()
        {
            // Decide the path while the old object still references it (so this avatar keeps its own file)
            string path = CoordControllerPath();
            var old = avatar.transform.Find(CoordsName);
            if (old != null) Undo.DestroyObjectImmediate(old.gameObject);

            EnsureFolder(GeneratedDir);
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
            string folder = KaihenKit.Core.KitUtil.AvatarAssetPath(avatar.gameObject, n => $"{GeneratedDir}/Icons/{n}");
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
            int trashed = KitIcon.TrashUnusedNumberedCopies(folder);
            return $"アイコンを {n}個 撮影して設定しました（{folder}）" + (skipped > 0 ? $"　写す物が無いトグル {skipped}個は飛ばしました" : "")
                + (trashed > 0 ? $"　古い版で増えた使われていないアイコン {trashed}個をゴミ箱へ移しました" : "");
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
