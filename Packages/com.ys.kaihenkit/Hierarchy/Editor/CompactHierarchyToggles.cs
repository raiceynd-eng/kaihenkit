// Compact Hierarchy Toggles
// Hierarchy右端に小さな「EO（EditorOnly切替）」と「表示ON/OFF」を出します。
//  ・EditorOnly の行は左端に赤いライン＋うっすら色（名前やPrefabの青文字はそのまま見える）
//  ・EditorOnly の子（ビルドで一緒に消える）は細い薄いラインで表示
//  ・複数選択中にどれかを押すと、選択中すべてにまとめて適用
//  ・Undo / Prefab編集モード対応
// 置き場所: Assets/任意/Editor/CompactHierarchyToggles.cs
//  ・◆ = MA のメニュー（Object Toggle）で切り替わるオブジェクト。クリックで操作元のメニュー項目へ
// オン/オフ: Tools > 改変キット > Hierarchy
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.Hierarchy
{
    [InitializeOnLoad]
    public static class CompactHierarchyToggles
    {
        const string PrefKey = "CompactHierarchyToggles.Enabled";
        const string MenuPath = "Tools/改変キット/Hierarchy/EO・表示ボタン";
        const string BadgeMenuPath = "Tools/改変キット/Hierarchy/メニューで切り替わる物に印";
        const string BadgeKey = "CompactHierarchyToggles.Badges";
        const string EditorOnlyTag = "EditorOnly";
        const string MarginKey = "KaihenKit.Hierarchy.RightMargin";
        const string FaceEmoKey = "KaihenKit.Hierarchy.AvoidFaceEmo";
        const string MarginMenu = "Tools/改変キット/Hierarchy/右端を空ける/";
        const string FaceEmoMenu = "Tools/改変キット/Hierarchy/FaceEmo のアイコンを避ける";
        const float FaceEmoWidth = 20f;

        static readonly Color EoColor = new Color(0.95f, 0.35f, 0.35f);
        static readonly Color EoTint = new Color(0.95f, 0.35f, 0.35f, 0.12f);
        static readonly Color EoChildColor = new Color(0.95f, 0.35f, 0.35f, 0.35f);

        static bool enabled;
        static bool badges;
        static int rightMargin;
        static bool avoidFaceEmo;
        static bool? faceEmoInstalled;
        static GUIStyle eoOnStyle, eoOffStyle;

        static CompactHierarchyToggles()
        {
            enabled = EditorPrefs.GetBool(PrefKey, true);
            badges = EditorPrefs.GetBool(BadgeKey, true);
            rightMargin = EditorPrefs.GetInt(MarginKey, 0);
            avoidFaceEmo = EditorPrefs.GetBool(FaceEmoKey, true);
            EditorApplication.hierarchyWindowItemOnGUI += OnItemGUI;
            EditorApplication.hierarchyChanged += () => toggleMap = null;
            Undo.undoRedoPerformed += () => toggleMap = null;
        }

        [MenuItem(MenuPath, priority = 1000)]
        static void ToggleEnabled()
        {
            enabled = !enabled;
            EditorPrefs.SetBool(PrefKey, enabled);
            EditorApplication.RepaintHierarchyWindow();
        }

        [MenuItem(MenuPath, true)]
        static bool ToggleEnabledValidate()
        {
            Menu.SetChecked(MenuPath, enabled);
            return true;
        }

        [MenuItem(BadgeMenuPath, priority = 1001)]
        static void ToggleBadges()
        {
            badges = !badges;
            EditorPrefs.SetBool(BadgeKey, badges);
            EditorApplication.RepaintHierarchyWindow();
        }

        [MenuItem(BadgeMenuPath, true)]
        static bool ToggleBadgesValidate()
        {
            Menu.SetChecked(BadgeMenuPath, badges);
            return true;
        }

        // ───── 右端の余白（他のツールのアイコンと重ならないように） ─────
        static void SetMargin(int px)
        {
            rightMargin = px;
            EditorPrefs.SetInt(MarginKey, px);
            EditorApplication.RepaintHierarchyWindow();
        }

        [MenuItem(MarginMenu + "なし", priority = 1010)] static void M0() => SetMargin(0);
        [MenuItem(MarginMenu + "なし", true)] static bool M0v() { Menu.SetChecked(MarginMenu + "なし", rightMargin == 0); return true; }
        [MenuItem(MarginMenu + "少し（16px）", priority = 1011)] static void M16() => SetMargin(16);
        [MenuItem(MarginMenu + "少し（16px）", true)] static bool M16v() { Menu.SetChecked(MarginMenu + "少し（16px）", rightMargin == 16); return true; }
        [MenuItem(MarginMenu + "アイコン1個分（20px）", priority = 1012)] static void M20() => SetMargin(20);
        [MenuItem(MarginMenu + "アイコン1個分（20px）", true)] static bool M20v() { Menu.SetChecked(MarginMenu + "アイコン1個分（20px）", rightMargin == 20); return true; }
        [MenuItem(MarginMenu + "アイコン2個分（40px）", priority = 1013)] static void M40() => SetMargin(40);
        [MenuItem(MarginMenu + "アイコン2個分（40px）", true)] static bool M40v() { Menu.SetChecked(MarginMenu + "アイコン2個分（40px）", rightMargin == 40); return true; }

        [MenuItem(FaceEmoMenu, priority = 1020)]
        static void ToggleFaceEmo()
        {
            avoidFaceEmo = !avoidFaceEmo;
            EditorPrefs.SetBool(FaceEmoKey, avoidFaceEmo);
            EditorApplication.RepaintHierarchyWindow();
        }

        [MenuItem(FaceEmoMenu, true)]
        static bool ToggleFaceEmoValidate()
        {
            Menu.SetChecked(FaceEmoMenu, avoidFaceEmo);
            return true;
        }

        static bool FaceEmoInstalled
        {
            get
            {
                if (faceEmoInstalled == null)
                    faceEmoInstalled = System.AppDomain.CurrentDomain.GetAssemblies()
                        .Any(a => a.GetName().Name.StartsWith("jp.suzuryg.face-emo", System.StringComparison.OrdinalIgnoreCase));
                return faceEmoInstalled.Value;
            }
        }

        /// <summary>この行の右端に空けておく幅。FaceEmo はアバター（Descriptor 付き）の行の右端にアイコンを出す</summary>
        static float MarginFor(GameObject go)
        {
            float m = rightMargin;
            if (avoidFaceEmo && FaceEmoInstalled && go.GetComponent<VRC.SDKBase.VRC_AvatarDescriptor>() != null)
                m += FaceEmoWidth;
            return m;
        }

        // ───── メニューで切り替わるオブジェクト（MA Object Toggle / Shape Changer）の逆引き ─────
        struct Controller
        {
            public GameObject menuItem;
            public string label;
        }

        static Dictionary<int, List<Controller>> toggleMap;
        static GUIStyle badgeStyle;

        static void BuildToggleMap()
        {
            toggleMap = new Dictionary<int, List<Controller>>();
#if KAIHEN_MA
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (!sc.isLoaded) continue;
                foreach (var root in sc.GetRootGameObjects())
                {
                    foreach (var t in root.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarObjectToggle>(true))
                    {
                        if (t.Objects == null) continue;
                        string label = MenuLabel(t.gameObject);
                        foreach (var o in t.Objects)
                        {
                            GameObject target = null;
                            try { target = o.Object?.Get(t); } catch { }
                            if (target == null) continue;
                            Add(target, t.gameObject, label + (t.Inverted ? "（OFFで隠れる）" : ""));
                        }
                    }
                }
            }
#endif
        }

        static void Add(GameObject target, GameObject menuItem, string label)
        {
            List<Controller> list;
            if (!toggleMap.TryGetValue(target.GetInstanceID(), out list))
                toggleMap[target.GetInstanceID()] = list = new List<Controller>();
            list.Add(new Controller { menuItem = menuItem, label = label });
        }

        static string MenuLabel(GameObject go)
        {
            var names = new List<string>();
            for (var t = go.transform; t != null && names.Count < 3; t = t.parent)
            {
                if (t.GetComponent("VRCAvatarDescriptor") != null) break;
                names.Insert(0, t.name);
            }
            return string.Join(" / ", names);
        }

        static void InitStyles()
        {
            if (eoOnStyle != null) return;
            eoOffStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                fontSize = 8,
                alignment = TextAnchor.MiddleCenter,
                padding = new RectOffset(0, 0, 0, 0),
                normal = { textColor = new Color(0.6f, 0.6f, 0.6f, 0.45f) },
            };
            eoOffStyle.hover.textColor = new Color(1f, 1f, 1f, 0.9f);

            eoOnStyle = new GUIStyle(eoOffStyle) { fontStyle = FontStyle.Bold };
            eoOnStyle.normal.textColor = Color.white;
            eoOnStyle.hover.textColor = Color.white;
        }

        static void OnItemGUI(int instanceID, Rect row)
        {
            if (!enabled) return;
            var go = EditorUtility.InstanceIDToObject(instanceID) as GameObject;
            if (go == null) return;
            InitStyles();

            // 右端を空ける分だけ、ボタン類を左に寄せる（背景の塗りは元の行幅のまま）
            var full = new Rect(32, row.y, row.xMax - 32, row.height); // 行全体
            float margin = MarginFor(go);
            if (margin > 0) row = new Rect(row.x, row.y, Mathf.Max(0, row.width - margin), row.height);

            bool isEo = go.CompareTag(EditorOnlyTag);
            bool parentEo = !isEo && HasEditorOnlyParent(go.transform);

            // ── 背景：名前は描き直さず、ラインと薄い色だけ ──
            if (isEo)
            {
                EditorGUI.DrawRect(full, EoTint);
                EditorGUI.DrawRect(new Rect(row.x - 3, row.y + 1, 2, row.height - 2), EoColor);
            }
            else if (parentEo)
            {
                EditorGUI.DrawRect(new Rect(row.x - 3, row.y + 3, 1, row.height - 6), EoChildColor);
            }

            // ── メニューで切り替わる物の印（クリックで操作元のメニュー項目を選択） ──
            if (badges)
            {
                if (toggleMap == null) BuildToggleMap();
                List<Controller> ctl;
                if (toggleMap.TryGetValue(go.GetInstanceID(), out ctl) && ctl.Count > 0)
                {
                    if (badgeStyle == null)
                    {
                        badgeStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, fontSize = 9, padding = new RectOffset(0, 0, 0, 0) };
                        badgeStyle.normal.textColor = new Color(0.45f, 0.85f, 1f);
                    }
                    var badgeRect = new Rect(row.xMax - 46, row.y, 12, row.height);
                    string tip = "メニューで切り替わります:\n" + string.Join("\n", ctl.Select(c => c.label).ToArray()) + "\n（クリックでメニュー項目を選択）";
                    if (GUI.Button(badgeRect, new GUIContent("◆", tip), badgeStyle))
                    {
                        var targets = ctl.Select(c => c.menuItem).Where(g => g != null).ToArray();
                        Selection.objects = targets;
                        if (targets.Length > 0) EditorGUIUtility.PingObject(targets[0]);
                    }
                }
            }

            // ── 右端ボタン（合計 34px） ──
            var toggleRect = new Rect(row.xMax - 16, row.y, 16, row.height);
            var eoRect = new Rect(row.xMax - 34, row.y + 2, 17, row.height - 4);

            // EO バッジ
            if (isEo)
            {
                EditorGUI.DrawRect(eoRect, EoColor);
            }
            if (GUI.Button(eoRect, new GUIContent("EO", isEo ? "EditorOnly を解除" : "EditorOnly にする"), isEo ? eoOnStyle : eoOffStyle))
            {
                string newTag = isEo ? "Untagged" : EditorOnlyTag;
                Apply(go, "タグ変更", g => g.tag = newTag);
            }

            // 表示 ON/OFF
            bool newActive = GUI.Toggle(toggleRect, go.activeSelf, new GUIContent("", go.activeSelf ? "非表示にする" : "表示する"));
            if (newActive != go.activeSelf)
                Apply(go, "表示切替", g => g.SetActive(newActive));
        }

        static bool HasEditorOnlyParent(Transform t)
        {
            for (var p = t.parent; p != null; p = p.parent)
                if (p.CompareTag(EditorOnlyTag)) return true;
            return false;
        }

        // 押したオブジェクトが選択中なら、選択中すべてに適用
        static void Apply(GameObject clicked, string undoName, System.Action<GameObject> action)
        {
            var targets = Selection.gameObjects.Contains(clicked)
                ? Selection.gameObjects
                : new[] { clicked };

            Undo.RecordObjects(targets, undoName);
            foreach (var g in targets)
            {
                action(g);
                EditorUtility.SetDirty(g);
                if (PrefabUtility.IsPartOfPrefabInstance(g))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(g);
            }
            EditorApplication.RepaintHierarchyWindow();
        }
    }
}
