// 衣装セットアップツール（改変キット版 / Modular Avatar 1.18.7 で確認）
//  タブ1: 衣装パーツのON/OFFトグル
//  タブ2: 体のシェイプキーをラジアル(クルクル)で変えるメニュー
//  タブ3: 服に体と同名のシェイプキーを同期 (MA Blendshape Sync)
//  タブ4: 貫通対策（衣装ONのとき体のシェイプキーを効かせる / MA Shape Changer）
//  タブ5: コーデ（複数の衣装トグルをまとめて切り替えるボタン）
// メニュー: Tools > 改変キット > 衣装セットアップ
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using nadena.dev.modular_avatar.core;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace KaihenKit.Outfit
{
    public partial class OutfitToggleGeneratorWindow : EditorWindow
    {
        const string GeneratedName = "_Toggles";
        const string BodyShapesName = "_BodyShapes";
        const string GeneratedDir = KaihenKit.Core.KitUtil.GeneratedDir;

        class Part { public GameObject go; public bool enabled = true; public string label; }
        class Shape { public string name; public bool radial; }

        static readonly string[] TabLabels = { "👕 トグル", "🌀 体型ラジアル", "🔗 シェイプ同期", "🛡 貫通対策", "👔 コーデ" };
        static readonly string[] ModeLabels = { "直下の子オブジェクト単位", "Renderer単位（アクセ1個ずつ）" };

        // 共通
        VRCAvatarDescriptor avatar;
        GameObject outfitRoot;
        SkinnedMeshRenderer body;
        int tab;
        Vector2 scroll;
        string status = "";
        MessageType statusType = MessageType.Info;

        // トグル
        int mode;
        bool addMaster = true, saved = true, synced = true;
        string menuName = "", paramPrefix = "";
        readonly List<Part> parts = new List<Part>();

        // ラジアル
        string radialMenuName = "体型", shapeFilter = "";
        bool radialSaved = true, radialSynced = true;
        readonly List<Shape> shapes = new List<Shape>();

        // スタイル
        GUIStyle titleStyle, sectionStyle;

        [MenuItem(KaihenKit.Core.KitUtil.MenuRoot + "衣装セットアップ", priority = 30)]
        static void Open()
        {
            var w = GetWindow<OutfitToggleGeneratorWindow>("衣装セットアップ");
            w.minSize = new Vector2(420, 500);
        }

        void InitStyles()
        {
            if (titleStyle != null) return;
            titleStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 14 };
            sectionStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 12 };
        }

        // ═════════════════════════ GUI ═════════════════════════

        void OnFocus()
        {
            // 何も指定していなければ、選択中の衣装（またはアバター）を入れる
            if (outfitRoot != null || avatar != null || Selection.activeGameObject == null) return;
            var go = Selection.activeGameObject;
            if (go.GetComponent<VRCAvatarDescriptor>() != null)
            {
                SetAvatar(go.GetComponent<VRCAvatarDescriptor>());
                return;
            }
            var a = go.GetComponentInParent<VRCAvatarDescriptor>(true);
            if (a == null) return;
            outfitRoot = go;
            menuName = paramPrefix = go.name;
            SetAvatar(a);
            RefreshParts();
        }

        void OnGUI()
        {
            InitStyles();
            DrawCommonHeader();

            EditorGUILayout.Space(4);
            tab = GUILayout.Toolbar(tab, TabLabels, GUILayout.Height(28));
            EditorGUILayout.Space(4);

            scroll = EditorGUILayout.BeginScrollView(scroll);
            if (avatar == null)
            {
                EditorGUILayout.HelpBox("まず上で「衣装」か「アバター」を指定してください。", MessageType.Info);
            }
            else
            {
                if (tab != 4 && coordPreview != null) EndCoordPreview(); // コーデ以外のタブでは元の表示に戻す
                switch (tab)
                {
                    case 0: DrawToggleTab(); break;
                    case 1: DrawRadialTab(); break;
                    case 2: DrawSyncTab(); break;
                    case 3: DrawShapeGuardTab(); break;
                    case 4: DrawCoordTab(); break;
                }
            }
            EditorGUILayout.EndScrollView();

            if (!string.IsNullOrEmpty(status))
                EditorGUILayout.HelpBox(status, statusType);
        }

        void DrawCommonHeader()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("衣装セットアップ", titleStyle);

                EditorGUI.BeginChangeCheck();
                outfitRoot = (GameObject)EditorGUILayout.ObjectField("衣装", outfitRoot, typeof(GameObject), true);
                if (EditorGUI.EndChangeCheck())
                {
                    if (outfitRoot != null)
                    {
                        menuName = paramPrefix = outfitRoot.name;
                        var a = outfitRoot.GetComponentInParent<VRCAvatarDescriptor>(true);
                        if (a != null && a != avatar) SetAvatar(a);
                    }
                    RefreshParts();
                    status = "";
                }

                EditorGUI.BeginChangeCheck();
                var na = (VRCAvatarDescriptor)EditorGUILayout.ObjectField("アバター", avatar, typeof(VRCAvatarDescriptor), true);
                if (EditorGUI.EndChangeCheck()) SetAvatar(na);

                EditorGUI.BeginChangeCheck();
                body = (SkinnedMeshRenderer)EditorGUILayout.ObjectField("体メッシュ", body, typeof(SkinnedMeshRenderer), true);
                if (EditorGUI.EndChangeCheck()) RefreshShapes();
            }
        }

        // ───── タブ1: 衣装トグル ─────
        void DrawToggleTab()
        {
            Section("衣装パーツのON/OFFトグル",
                "衣装の各パーツにON/OFFメニューを作ります。シーン上の表示状態は変えません。\n今表示しているパーツは「最初ON」、非表示のパーツは「最初OFF」になります。");

            if (outfitRoot == null) { Need("衣装を指定してください。"); return; }
            bool rootIsAvatar = outfitRoot.GetComponent<VRCAvatarDescriptor>() != null;

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUI.BeginChangeCheck();
                mode = EditorGUILayout.Popup("パーツの分け方", mode, ModeLabels);
                if (EditorGUI.EndChangeCheck()) RefreshParts();
                menuName = EditorGUILayout.TextField("メニュー名", menuName);
                paramPrefix = EditorGUILayout.TextField("パラメータ接頭辞", paramPrefix);
                using (new EditorGUI.DisabledScope(rootIsAvatar))
                    addMaster = EditorGUILayout.Toggle("「全部」トグルも作る", addMaster && !rootIsAvatar);
                using (new EditorGUILayout.HorizontalScope())
                {
                    saved = EditorGUILayout.ToggleLeft("状態を保存 (Saved)", saved);
                    synced = EditorGUILayout.ToggleLeft("同期 (Synced)", synced);
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"パーツ  {parts.Count(p => p.enabled)} / {parts.Count}", EditorStyles.boldLabel);
                if (GUILayout.Button("全選択", EditorStyles.miniButtonLeft, GUILayout.Width(55))) parts.ForEach(p => p.enabled = true);
                if (GUILayout.Button("全解除", EditorStyles.miniButtonMid, GUILayout.Width(55))) parts.ForEach(p => p.enabled = false);
                if (GUILayout.Button("再スキャン", EditorStyles.miniButtonRight, GUILayout.Width(70))) RefreshParts();
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (parts.Count == 0) EditorGUILayout.LabelField("パーツが見つかりません", EditorStyles.centeredGreyMiniLabel);
                for (int i = 0; i < parts.Count; i++)
                {
                    var p = parts[i];
                    if (p.go == null) continue;
                    var r = EditorGUILayout.BeginHorizontal();
                    if (i % 2 == 0) EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.06f));
                    p.enabled = EditorGUILayout.Toggle(p.enabled, GUILayout.Width(18));
                    using (new EditorGUI.DisabledScope(!p.enabled))
                    {
                        p.label = EditorGUILayout.TextField(p.label);
                        var c = GUI.contentColor;
                        GUI.contentColor = p.go.activeSelf ? new Color(0.4f, 0.85f, 0.4f) : Color.gray;
                        GUILayout.Label(p.go.activeSelf ? "最初ON" : "最初OFF", GUILayout.Width(52));
                        GUI.contentColor = c;
                    }
                    if (GUILayout.Button("選択", EditorStyles.miniButton, GUILayout.Width(36))) EditorGUIUtility.PingObject(p.go);
                    EditorGUILayout.EndHorizontal();
                }
            }

            DrawLinked();

            var existing = FindToggleHolders();
            ExistingLine(existing.Count > 0, "トグル");

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!parts.Any(p => p.enabled)))
                    if (BigButton(existing.Count > 0 ? "トグルを作り直す" : "トグルを作成")) Run("衣装トグル作成", GenerateToggles);
                using (new EditorGUI.DisabledScope(existing.Count == 0))
                    if (DeleteButton()) Run("衣装トグル削除", DeleteToggles);
            }
            using (new EditorGUI.DisabledScope(existing.Count == 0))
            {
                DrawIconOptions();
                if (GUILayout.Button(new GUIContent("📷 メニューアイコンを撮影して設定", "各トグルのパーツを撮影して、メニューのアイコンにします"), GUILayout.Height(24)))
                    Run("アイコン撮影", CaptureIcons);
            }
        }

        // ───── タブ2: 体型ラジアル ─────
        void DrawRadialTab()
        {
            Section("体のシェイプキーをラジアルで変える",
                "選んだシェイプキーを、メニューでクルクル回して0〜100に変えられるようにします。\n今シーンで設定している値が初期値になります。服を一緒に動かすには「シェイプキー同期」も使ってください。");

            if (body == null) { Need("体メッシュを指定してください。"); return; }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                radialMenuName = EditorGUILayout.TextField("メニュー名", radialMenuName);
                using (new EditorGUILayout.HorizontalScope())
                {
                    radialSaved = EditorGUILayout.ToggleLeft("状態を保存 (Saved)", radialSaved);
                    radialSynced = EditorGUILayout.ToggleLeft("同期 (Synced)", radialSynced);
                }
            }

            int count = shapes.Count(s => s.radial);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"選択中 {count}個" + (radialSynced ? $"  （同期 {count * 8} / 256 bit）" : ""), EditorStyles.boldLabel);
            }
            if (radialSynced && count * 8 > 128)
                EditorGUILayout.HelpBox("同期パラメータが多めです。他のギミックと合わせて256bitを超えないよう注意してください。", MessageType.Warning);

            using (new EditorGUILayout.HorizontalScope())
            {
                shapeFilter = EditorGUILayout.TextField(shapeFilter, EditorStyles.toolbarSearchField);
                if (GUILayout.Button("表示中を全選択", EditorStyles.miniButtonLeft, GUILayout.Width(95)))
                    FilteredShapes().ToList().ForEach(s => s.radial = true);
                if (GUILayout.Button("全解除", EditorStyles.miniButtonRight, GUILayout.Width(55)))
                    shapes.ForEach(s => s.radial = false);
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                var mesh = body.sharedMesh;
                int i = 0;
                foreach (var s in FilteredShapes())
                {
                    var r = EditorGUILayout.BeginHorizontal();
                    if (i++ % 2 == 0) EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.06f));
                    s.radial = EditorGUILayout.ToggleLeft(s.name, s.radial);
                    int idx = mesh.GetBlendShapeIndex(s.name);
                    float w = idx >= 0 ? body.GetBlendShapeWeight(idx) : 0;
                    GUILayout.Label($"{w:0}", EditorStyles.miniLabel, GUILayout.Width(30));
                    EditorGUILayout.EndHorizontal();
                }
                if (i == 0) EditorGUILayout.LabelField("該当なし", EditorStyles.centeredGreyMiniLabel);
            }

            bool exists = avatar.transform.Find(BodyShapesName) != null;
            ExistingLine(exists, "体型ラジアル");

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(count == 0))
                    if (BigButton(exists ? "ラジアルを作り直す" : "ラジアルを作成")) Run("体型ラジアル作成", GenerateRadial);
                using (new EditorGUI.DisabledScope(!exists))
                    if (DeleteButton()) Run("体型ラジアル削除", DeleteRadial);
            }
        }

        // ───── タブ3: シェイプキー同期 ─────
        void DrawSyncTab()
        {
            Section("服に体と同じシェイプキーを同期",
                "体と同じ名前のシェイプキーを持つ服メッシュに MA Blendshape Sync を付けます。\n体型ラジアルで体を動かすと服も一緒に動きます。今の体の値も服にコピーします。");

            if (outfitRoot == null || body == null) { Need("衣装と体メッシュを指定してください。"); return; }

            var targets = SyncTargets().ToList();
            EditorGUILayout.LabelField($"同期できる服メッシュ  {targets.Count}個", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (targets.Count == 0) EditorGUILayout.LabelField("体と同じ名前のシェイプキーを持つ服がありません", EditorStyles.centeredGreyMiniLabel);
                int i = 0;
                foreach (var (smr, names) in targets)
                {
                    var r = EditorGUILayout.BeginHorizontal();
                    if (i++ % 2 == 0) EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.06f));
                    GUILayout.Label(smr.name);
                    bool has = smr.GetComponent<ModularAvatarBlendshapeSync>() != null;
                    GUILayout.Label($"{names.Count}個" + (has ? "  ✓設定済" : ""), EditorStyles.miniLabel, GUILayout.Width(90));
                    if (GUILayout.Button("選択", EditorStyles.miniButton, GUILayout.Width(36))) EditorGUIUtility.PingObject(smr);
                    EditorGUILayout.EndHorizontal();
                }
            }

            bool exists = outfitRoot.GetComponentsInChildren<ModularAvatarBlendshapeSync>(true).Length > 0;
            ExistingLine(exists, "同期");

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(targets.Count == 0))
                    if (BigButton(exists ? "同期を更新" : "同期を設定")) Run("シェイプキー同期", GenerateSync);
                using (new EditorGUI.DisabledScope(!exists))
                    if (DeleteButton()) Run("シェイプキー同期削除", DeleteSync);
            }
        }

        // ───── GUI部品 ─────
        void Section(string title, string desc)
        {
            EditorGUILayout.LabelField(title, sectionStyle);
            EditorGUILayout.LabelField(desc, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(4);
        }

        static void Need(string msg) => EditorGUILayout.HelpBox(msg, MessageType.Warning);

        static void ExistingLine(bool exists, string what)
        {
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField(exists ? $"● {what}は作成済みです" : $"○ {what}はまだありません", EditorStyles.miniLabel);
        }

        static bool BigButton(string label)
        {
            var bg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.55f, 0.85f, 1f);
            bool r = GUILayout.Button(label, GUILayout.Height(34));
            GUI.backgroundColor = bg;
            return r;
        }

        static bool DeleteButton()
        {
            var bg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(1f, 0.6f, 0.6f);
            bool r = GUILayout.Button("削除", GUILayout.Height(34), GUILayout.Width(70));
            GUI.backgroundColor = bg;
            return r;
        }

        void Run(string undoName, System.Func<string> action)
        {
            Undo.SetCurrentGroupName(undoName);
            int group = Undo.GetCurrentGroup();
            try
            {
                var msg = action();
                if (msg == null) return; // キャンセル
                status = msg;
                statusType = MessageType.Info;
                Debug.Log("[OutfitToggleGenerator] " + msg);
            }
            catch (System.Exception e)
            {
                status = "エラー: " + e.Message;
                statusType = MessageType.Error;
                Debug.LogException(e);
            }
            Undo.CollapseUndoOperations(group);
        }

        IEnumerable<Shape> FilteredShapes() =>
            string.IsNullOrEmpty(shapeFilter)
                ? shapes
                : shapes.Where(s => s.name.IndexOf(shapeFilter, System.StringComparison.OrdinalIgnoreCase) >= 0);

        // ═════════════════════════ スキャン ═════════════════════════

        void SetAvatar(VRCAvatarDescriptor a)
        {
            avatar = a;
            body = null;
            if (avatar != null)
            {
                if (avatar.VisemeSkinnedMesh != null) body = avatar.VisemeSkinnedMesh;
                if (body == null)
                {
                    var t = avatar.transform.Find("Body");
                    if (t != null) body = t.GetComponent<SkinnedMeshRenderer>();
                }
            }
            RefreshShapes();
        }

        void RefreshParts()
        {
            parts.Clear();
            if (outfitRoot == null) return;
            bool rootIsAvatar = outfitRoot.GetComponent<VRCAvatarDescriptor>() != null;

            IEnumerable<GameObject> candidates = mode == 0
                ? outfitRoot.transform.Cast<Transform>()
                    .Select(t => t.gameObject)
                    .Where(g => !IsGenerated(g.transform))
                    .Where(g => g.name.IndexOf("armature", System.StringComparison.OrdinalIgnoreCase) < 0)
                    .Where(g => g.GetComponentsInChildren<Renderer>(true).Length > 0)
                : outfitRoot.GetComponentsInChildren<Renderer>(true)
                    .Select(r => r.gameObject)
                    .Where(g => !IsUnderGenerated(g.transform))
                    .Distinct();

            foreach (var g in candidates)
            {
                if (rootIsAvatar && body != null && g == body.gameObject) continue;
                // パーツ組み合わせなどで EditorOnly にした物（アップロードされない物）は出さない
                bool eo = false;
                for (var t = g.transform; t != null && !eo; t = t.parent) eo = t.CompareTag("EditorOnly");
                if (eo) continue;
                parts.Add(new Part { go = g, label = g.name });
            }
            RefreshLinked();
        }

        static bool IsGenerated(Transform t) => t.name.EndsWith(GeneratedName) || t.name == BodyShapesName;

        bool IsUnderGenerated(Transform t)
        {
            for (; t != null && t != outfitRoot.transform; t = t.parent)
                if (IsGenerated(t)) return true;
            return false;
        }

        void RefreshShapes()
        {
            var prev = new HashSet<string>(shapes.Where(s => s.radial).Select(s => s.name));
            shapes.Clear();
            if (body == null || body.sharedMesh == null) return;
            var mesh = body.sharedMesh;
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string n = mesh.GetBlendShapeName(i);
                if (n.StartsWith("vrc.")) continue; // 口パク・まばたき用は除外
                shapes.Add(new Shape { name = n, radial = prev.Contains(n) });
            }
        }

        IEnumerable<(SkinnedMeshRenderer smr, List<string> names)> SyncTargets()
        {
            if (outfitRoot == null || body == null || body.sharedMesh == null) yield break;
            var bodyMesh = body.sharedMesh;
            var bodyNames = new HashSet<string>(Enumerable.Range(0, bodyMesh.blendShapeCount).Select(bodyMesh.GetBlendShapeName));

            foreach (var smr in outfitRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == body || smr.sharedMesh == null) continue;
                var m = smr.sharedMesh;
                var names = Enumerable.Range(0, m.blendShapeCount)
                    .Select(m.GetBlendShapeName)
                    .Where(bodyNames.Contains)
                    .Where(n => !n.StartsWith("vrc."))
                    .ToList();
                if (names.Count > 0) yield return (smr, names);
            }
        }

        // ═════════════════════════ 衣装トグル ═════════════════════════

        (Transform holder, string name) ToggleHolderInfo()
        {
            bool rootIsAvatar = outfitRoot.GetComponent<VRCAvatarDescriptor>() != null;
            // トグル置き場は衣装の「外」(兄弟)に作る。「全部」OFFでメニューごと消えないように。
            Transform holder = rootIsAvatar || outfitRoot.transform.parent == null ? outfitRoot.transform : outfitRoot.transform.parent;
            string name = rootIsAvatar ? GeneratedName : outfitRoot.name + GeneratedName;
            return (holder, name);
        }

        List<GameObject> FindToggleHolders()
        {
            var list = new List<GameObject>();
            if (outfitRoot == null) return list;
            var (holder, name) = ToggleHolderInfo();
            var a = holder.Find(name);
            if (a != null) list.Add(a.gameObject);
            var legacy = outfitRoot.transform.Find(GeneratedName); // 初期バージョンで作ったもの
            if (legacy != null && !list.Contains(legacy.gameObject)) list.Add(legacy.gameObject);
            return list;
        }

        string GenerateToggles()
        {
            bool rootIsAvatar = outfitRoot.GetComponent<VRCAvatarDescriptor>() != null;
            var olds = FindToggleHolders();
            if (olds.Count > 0)
            {
                if (!EditorUtility.DisplayDialog("衣装トグル", "作成済みのトグルを削除して作り直しますか？", "作り直す", "キャンセル"))
                    return null;
                RemoveToggleHolders(olds);
            }

            var (holder, holderName) = ToggleHolderInfo();
            var root = new GameObject(holderName);
            Undo.RegisterCreatedObjectUndo(root, "衣装トグル作成");
            root.transform.SetParent(holder, false);

            Undo.AddComponent<ModularAvatarMenuInstaller>(root);
            var sub = Undo.AddComponent<ModularAvatarMenuItem>(root);
            sub.Control = new VRCExpressionsMenu.Control
            {
                name = string.IsNullOrEmpty(menuName) ? outfitRoot.name : menuName,
                type = VRCExpressionsMenu.Control.ControlType.SubMenu,
            };
            sub.MenuSource = SubmenuSource.Children;
            EditorUtility.SetDirty(sub);

            var used = new HashSet<string>();
            int n = 0;
            if (addMaster && !rootIsAvatar) { CreateToggle(root.transform, "全部", outfitRoot, used); n++; }
            foreach (var p in parts.Where(p => p.enabled && p.go != null))
            {
                var extras = LinkedFor(p);
                CreateToggle(root.transform, p.label, p.go, used, extras);
                n++;
            }

            Selection.activeGameObject = root;
            return $"衣装トグルを {n}個 作成しました（{holderName}）";
        }

        void CreateToggle(Transform parent, string label, GameObject target, HashSet<string> used, List<GameObject> extras = null)
        {
            var go = new GameObject(label);
            Undo.RegisterCreatedObjectUndo(go, "衣装トグル作成");
            go.transform.SetParent(parent, false);

            bool visible = target.activeSelf;

            var item = Undo.AddComponent<ModularAvatarMenuItem>(go);
            item.Control = new VRCExpressionsMenu.Control
            {
                name = label,
                type = VRCExpressionsMenu.Control.ControlType.Toggle,
                value = 1,
                parameter = new VRCExpressionsMenu.Control.Parameter { name = UniqueParam(label, used) },
            };
            item.isSynced = synced;
            item.isSaved = saved;
            item.isDefault = visible;

            // Object Toggle は「条件が成立していない時 = シーン上の元の状態」。
            // シーンの状態は変えずに、
            //  表示中のパーツ → 「メニューOFFの時に非表示」 (Inverse Condition + Active=false)
            //  非表示のパーツ → 「メニューONの時に表示」     (通常 + Active=true)
            var reference = new AvatarObjectReference();
            reference.Set(target);
            var toggle = Undo.AddComponent<ModularAvatarObjectToggle>(go);
            toggle.Objects = new List<ToggledObject> { new ToggledObject { Object = reference, Active = !visible } };
            // 連動させる MA の部品（Mesh Cutter など）も、パーツと一緒に ON/OFF する
            if (extras != null)
                foreach (var e in extras.Where(e => e != null && e != target))
                {
                    if (e.activeSelf != visible)
                    {
                        // シーン上の状態をパーツに合わせる（パーツが非表示なのにカットだけ効いている、を防ぐ）
                        Undo.RecordObject(e, "衣装トグル作成");
                        e.SetActive(visible);
                    }
                    var er = new AvatarObjectReference();
                    er.Set(e);
                    toggle.Objects.Add(new ToggledObject { Object = er, Active = !visible });
                }
            toggle.Inverted = visible;

            EditorUtility.SetDirty(item);
            EditorUtility.SetDirty(toggle);
        }

        string DeleteToggles()
        {
            var olds = FindToggleHolders();
            RemoveToggleHolders(olds);
            return "衣装トグルを削除しました";
        }

        static void RemoveToggleHolders(List<GameObject> holders)
        {
            foreach (var h in holders)
            {
                RestoreLegacyState(h);
                Undo.DestroyObjectImmediate(h);
            }
        }

        // 旧バージョンは衣装を非表示にしていたので、表示に戻す
        static void RestoreLegacyState(GameObject generatedRoot)
        {
            foreach (var toggle in generatedRoot.GetComponentsInChildren<ModularAvatarObjectToggle>(true))
            {
                if (toggle.Inverted) continue;
                var item = toggle.GetComponent<ModularAvatarMenuItem>();
                if (item == null || !item.isDefault || toggle.Objects == null) continue;
                foreach (var entry in toggle.Objects)
                {
                    if (!entry.Active) continue;
                    var target = entry.Object?.Get(toggle);
                    if (target == null || target.activeSelf) continue;
                    Undo.RecordObject(target, "衣装トグル");
                    target.SetActive(true);
                }
            }
        }

        string UniqueParam(string label, HashSet<string> used)
        {
            string prefix = string.IsNullOrEmpty(paramPrefix) ? outfitRoot.name : paramPrefix;
            string baseName = $"{prefix}/{label}";
            string name = baseName;
            for (int i = 2; used.Contains(name); i++) name = $"{baseName}_{i}";
            used.Add(name);
            return name;
        }

        // ═════════════════════════ 体型ラジアル ═════════════════════════

        string GenerateRadial()
        {
            var selected = shapes.Where(s => s.radial).ToList();
            var mesh = body.sharedMesh;

            var old = avatar.transform.Find(BodyShapesName);
            if (old != null && !EditorUtility.DisplayDialog("体型ラジアル", "作成済みのラジアルを削除して作り直しますか？", "作り直す", "キャンセル"))
                return null;
            // Decide the path while the old object still references it (so this avatar keeps its own file)
            string path = KaihenKit.Core.KitUtil.AvatarAssetPath(avatar.gameObject, n => $"{GeneratedDir}/{n}_BodyShapes.controller");
            if (old != null) Undo.DestroyObjectImmediate(old.gameObject);

            // アニメーター（シェイプキー1個につき1レイヤー、Motion Timeで0〜100）
            EnsureFolder(GeneratedDir);
            AssetDatabase.DeleteAsset(path);
            var ctrl = AnimatorController.CreateAnimatorControllerAtPath(path);
            string bodyPath = AnimationUtility.CalculateTransformPath(body.transform, avatar.transform);

            foreach (var s in selected)
            {
                string param = "Shape/" + s.name;
                ctrl.AddParameter(param, AnimatorControllerParameterType.Float);

                var clip = new AnimationClip { name = s.name };
                AnimationUtility.SetEditorCurve(clip,
                    EditorCurveBinding.FloatCurve(bodyPath, typeof(SkinnedMeshRenderer), "blendShape." + s.name),
                    AnimationCurve.Linear(0, 0, 1, 100));
                AssetDatabase.AddObjectToAsset(clip, ctrl);

                var sm = new AnimatorStateMachine { name = s.name, hideFlags = HideFlags.HideInHierarchy };
                AssetDatabase.AddObjectToAsset(sm, ctrl);
                var st = sm.AddState(s.name);
                st.motion = clip;
                st.timeParameterActive = true;
                st.timeParameter = param;
                st.writeDefaultValues = false;

                ctrl.AddLayer(new AnimatorControllerLayer { name = "Shape " + s.name, stateMachine = sm, defaultWeight = 1f });
            }
            ctrl.RemoveLayer(0); // 空のBase Layerを削除
            EditorUtility.SetDirty(ctrl);
            AssetDatabase.SaveAssets();

            var root = new GameObject(BodyShapesName);
            Undo.RegisterCreatedObjectUndo(root, "体型ラジアル作成");
            root.transform.SetParent(avatar.transform, false);

            Undo.AddComponent<ModularAvatarMenuInstaller>(root);
            var sub = Undo.AddComponent<ModularAvatarMenuItem>(root);
            sub.Control = new VRCExpressionsMenu.Control
            {
                name = string.IsNullOrEmpty(radialMenuName) ? "体型" : radialMenuName,
                type = VRCExpressionsMenu.Control.ControlType.SubMenu,
            };
            sub.MenuSource = SubmenuSource.Children;

            var merge = Undo.AddComponent<ModularAvatarMergeAnimator>(root);
            merge.animator = ctrl;
            merge.layerType = VRCAvatarDescriptor.AnimLayerType.FX;
            merge.pathMode = MergeAnimatorPathMode.Absolute;
            merge.matchAvatarWriteDefaults = true;

            var prm = Undo.AddComponent<ModularAvatarParameters>(root);
            prm.parameters = new List<ParameterConfig>();

            foreach (var s in selected)
            {
                string param = "Shape/" + s.name;
                int idx = mesh.GetBlendShapeIndex(s.name);
                float def = idx >= 0 ? Mathf.Clamp01(body.GetBlendShapeWeight(idx) / 100f) : 0f;

                prm.parameters.Add(new ParameterConfig
                {
                    nameOrPrefix = param,
                    syncType = ParameterSyncType.Float,
                    defaultValue = def,
                    saved = radialSaved,
                    localOnly = !radialSynced,
                    hasExplicitDefaultValue = true,
                });

                var go = new GameObject(s.name);
                Undo.RegisterCreatedObjectUndo(go, "体型ラジアル作成");
                go.transform.SetParent(root.transform, false);
                var item = Undo.AddComponent<ModularAvatarMenuItem>(go);
                item.Control = new VRCExpressionsMenu.Control
                {
                    name = s.name,
                    type = VRCExpressionsMenu.Control.ControlType.RadialPuppet,
                    parameter = new VRCExpressionsMenu.Control.Parameter { name = "" },
                    subParameters = new[] { new VRCExpressionsMenu.Control.Parameter { name = param } },
                };
                EditorUtility.SetDirty(item);
            }

            EditorUtility.SetDirty(sub);
            EditorUtility.SetDirty(merge);
            EditorUtility.SetDirty(prm);
            Selection.activeGameObject = root;
            return $"体型ラジアルを {selected.Count}個 作成しました（{BodyShapesName}）";
        }

        string DeleteRadial()
        {
            var old = avatar.transform.Find(BodyShapesName);
            if (old != null) Undo.DestroyObjectImmediate(old.gameObject);
            return "体型ラジアルを削除しました";
        }

        // ═════════════════════════ シェイプキー同期 ═════════════════════════

        string GenerateSync()
        {
            int meshCount = 0, added = 0;
            var bodyMesh = body.sharedMesh;

            foreach (var (smr, names) in SyncTargets().ToList())
            {
                var sync = smr.GetComponent<ModularAvatarBlendshapeSync>();
                if (sync == null) sync = Undo.AddComponent<ModularAvatarBlendshapeSync>(smr.gameObject);
                Undo.RecordObject(sync, "シェイプキー同期");
                if (sync.Bindings == null) sync.Bindings = new List<BlendshapeBinding>();

                var existing = new HashSet<string>(sync.Bindings.Select(b =>
                    string.IsNullOrEmpty(b.LocalBlendshape) ? b.Blendshape : b.LocalBlendshape));

                Undo.RecordObject(smr, "シェイプキー同期");
                foreach (var n in names)
                {
                    if (!existing.Contains(n))
                    {
                        var r = new AvatarObjectReference();
                        r.Set(body.gameObject);
                        sync.Bindings.Add(new BlendshapeBinding { ReferenceMesh = r, Blendshape = n, LocalBlendshape = n });
                        added++;
                    }
                    int bi = bodyMesh.GetBlendShapeIndex(n);
                    int li = smr.sharedMesh.GetBlendShapeIndex(n);
                    if (bi >= 0 && li >= 0) smr.SetBlendShapeWeight(li, body.GetBlendShapeWeight(bi));
                }
                EditorUtility.SetDirty(sync);
                EditorUtility.SetDirty(smr);
                meshCount++;
            }
            return $"服メッシュ {meshCount}個 に同期を設定しました（追加 {added}件）";
        }

        string DeleteSync()
        {
            if (!EditorUtility.DisplayDialog("シェイプキー同期", "この衣装の Blendshape Sync をすべて削除しますか？", "削除", "キャンセル"))
                return null;
            var syncs = outfitRoot.GetComponentsInChildren<ModularAvatarBlendshapeSync>(true);
            foreach (var s in syncs) Undo.DestroyObjectImmediate(s);
            return $"Blendshape Sync を {syncs.Length}個 削除しました";
        }

        // ═════════════════════════ util ═════════════════════════

        static void EnsureFolder(string path)
        {
            var segs = path.Split('/');
            string cur = segs[0];
            for (int i = 1; i < segs.Length; i++)
            {
                string next = cur + "/" + segs[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(cur, segs[i]);
                cur = next;
            }
        }

        static string SafeFileName(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }
    }
}
