using System;
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Ctl = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;
#if KAIHEN_MA
using nadena.dev.modular_avatar.core;
#endif

namespace KaihenKit.MenuTools
{
    public class MenuPreviewWindow : EditorWindow
    {
        // ───── データ ─────
        class Node
        {
            public string name, path, param;
            public Texture2D icon;
            public Ctl.ControlType type;
            public float value;
            public bool isRoot;
            public List<Node> kids = new List<Node>();
            public GameObject origin; // 元になった MA Menu Item / Installer
            public GameObject gimmick; // 「ギミックごと外す」の対象
            public bool expanded;
        }

        class Param
        {
            public string name;
            public VRCExpressionParameters.ValueType type;
            public bool saved, synced;
            public float def;
            public int cost;
            public List<string> usedBy = new List<string>();
        }

        GameObject _avatar;
        Node _root;
        List<Param> _params = new List<Param>();
        int _totalCost, _afterRemoveCost = -1;
        string _note = "";
        Node _sel;
        int _tab;
        Vector2 _scroll, _scroll2;
        string _search = "";
        readonly List<string> _warnings = new List<string>();
        readonly List<string> _infos = new List<string>();
        readonly List<(string path, int count)> _dupNames = new List<(string, int)>();

        static GUIContent _eyeOn, _eyeOff;
        static GUIStyle _dim;

        [MenuItem(KitUtil.MenuRoot + "メニュープレビュー", priority = 25)]
        public static void Open()
        {
            var w = GetWindow<MenuPreviewWindow>();
            w.titleContent = new GUIContent("メニュープレビュー");
            w.minSize = new Vector2(420, 360);
        }

        void OnEnable()
        {
            if (_avatar == null) _avatar = KitUtil.GuessAvatar();
        }

        void OnFocus()
        {
            if (_avatar == null) _avatar = KitUtil.GuessAvatar();
        }

        // ───── 設定コンポーネント ─────
        KaihenMenuHider Hider(bool create)
        {
            if (_avatar == null) return null;
            var h = _avatar.GetComponent<KaihenMenuHider>();
            if (h == null && create)
            {
                h = Undo.AddComponent<KaihenMenuHider>(_avatar);
            }
            return h;
        }

        bool IsHiddenSelf(Node n)
        {
            var h = Hider(false);
            return h != null && n != null && !n.isRoot && h.hiddenPaths.Contains(n.path);
        }

        bool IsRemoved(Node n)
        {
            var h = Hider(false);
            return h != null && n?.gimmick != null && h.removedObjects.Contains(n.gimmick);
        }

        void SetHidden(Node n, bool hide)
        {
            var h = Hider(hide);
            if (h == null) return;
            Undo.RecordObject(h, hide ? "メニューから隠す" : "メニューに戻す");
            h.hiddenPaths.RemoveAll(p => p == n.path);
            if (hide) h.hiddenPaths.Add(n.path);
            EditorUtility.SetDirty(h);
        }

        void SetRemoved(Node n, bool remove)
        {
            if (n.gimmick == null) return;
            var h = Hider(remove);
            if (h == null) return;
            Undo.RecordObject(h, remove ? "ギミックを外す" : "ギミックを戻す");
            h.removedObjects.RemoveAll(g => g == null || g == n.gimmick);
            if (remove) h.removedObjects.Add(n.gimmick);
            EditorUtility.SetDirty(h);
            _afterRemoveCost = -1;
        }

        // ───── 読み込み ─────
        void Load()
        {
            _root = null;
            _params.Clear();
            _sel = null;
            _afterRemoveCost = -1;
            if (_avatar == null) return;
            var origins = CollectOrigins();

            GameObject clone = null;
            try
            {
                EditorUtility.DisplayProgressBar("メニュープレビュー", "アップロード時と同じ処理で組み立て中…", 0.3f);
                VRCAvatarDescriptor desc;
#if KAIHEN_NDMF
                clone = MakeClone();
                try
                {
                    MenuHiderPlugin.PreviewMode = true;
                    nadena.dev.ndmf.AvatarProcessor.ProcessAvatar(clone);
                    _note = "MA などの処理をした後の、アップロードされるのと同じメニューです。";
                }
                catch (Exception ex)
                {
                    _note = "処理に失敗したので、合体前のメニューを表示しています: " + ex.Message;
                    DestroyImmediate(clone);
                    clone = null;
                }
                finally
                {
                    MenuHiderPlugin.PreviewMode = false;
                }
                desc = clone != null ? clone.GetComponent<VRCAvatarDescriptor>() : _avatar.GetComponent<VRCAvatarDescriptor>();
#else
                desc = _avatar.GetComponent<VRCAvatarDescriptor>();
                _note = "NDMF が無いので、MA で追加されるメニューは表示できません（アバター本体のメニューのみ）。";
#endif
                if (desc == null)
                {
                    _note = "VRC Avatar Descriptor が見つかりません。";
                    return;
                }
                ReadParams(desc.expressionParameters);
                _root = new Node { name = "メインメニュー", path = "", isRoot = true, expanded = true };
                if (desc.expressionsMenu == null)
                    _note += "\n（メインメニューが空です。MA で追加されるメニューは、処理に成功したときだけ表示されます）";
                ReadMenu(desc.expressionsMenu, _root, "", new HashSet<VRCExpressionsMenu>(), origins);
                Analyze();
            }
            finally
            {
                if (clone != null) DestroyImmediate(clone);
#if KAIHEN_NDMF
                try { nadena.dev.ndmf.AvatarProcessor.CleanTemporaryAssets(); } catch { }
#endif
                EditorUtility.ClearProgressBar();
            }
        }

        GameObject MakeClone()
        {
            var clone = Instantiate(_avatar);
            clone.name = _avatar.name;
            // DontSave を付けると「シーンに属さない物」扱いになり、MA の処理が失敗する（The scene is invalid）
            clone.hideFlags = HideFlags.HideInHierarchy;
            if (_avatar.scene.IsValid() && clone.scene != _avatar.scene)
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(clone, _avatar.scene);
            foreach (var t in clone.GetComponentsInChildren<Transform>(true)
                         .Where(t => t != clone.transform && t.CompareTag("EditorOnly")).ToList())
                if (t != null) DestroyImmediate(t.gameObject);
            return clone;
        }

#if KAIHEN_NDMF
        void CalcAfterRemove()
        {
            GameObject clone = null;
            try
            {
                EditorUtility.DisplayProgressBar("メニュープレビュー", "外した後のパラメータを計算中…", 0.5f);
                clone = MakeClone();
                nadena.dev.ndmf.AvatarProcessor.ProcessAvatar(clone);
                var p = clone.GetComponent<VRCAvatarDescriptor>()?.expressionParameters;
                _afterRemoveCost = p != null ? p.CalcTotalCost() : 0;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[改変キット] 計算に失敗: " + ex.Message);
                _afterRemoveCost = -1;
            }
            finally
            {
                if (clone != null) DestroyImmediate(clone);
                try { nadena.dev.ndmf.AvatarProcessor.CleanTemporaryAssets(); } catch { }
                EditorUtility.ClearProgressBar();
            }
        }
#endif

        /// <summary>メニュー項目の名前 → 元になったオブジェクト（MA Menu Item / Menu Installer）</summary>
        Dictionary<string, List<(string param, GameObject go)>> CollectOrigins()
        {
            var map = new Dictionary<string, List<(string, GameObject)>>();

            void Add(string name, string param, GameObject go)
            {
                if (string.IsNullOrEmpty(name) || go == null) return;
                if (!map.TryGetValue(name, out var l)) map[name] = l = new List<(string, GameObject)>();
                l.Add((param ?? "", go));
            }

            void Walk(VRCExpressionsMenu m, GameObject go, HashSet<VRCExpressionsMenu> seen)
            {
                if (m == null || m.controls == null || !seen.Add(m)) return;
                foreach (var c in m.controls)
                {
                    if (c == null) continue;
                    Add(c.name, c.parameter?.name, go);
                    if (c.type == Ctl.ControlType.SubMenu) Walk(c.subMenu, go, seen);
                }
            }

#if KAIHEN_MA
            foreach (var mi in _avatar.GetComponentsInChildren<ModularAvatarMenuItem>(true))
            {
                var name = string.IsNullOrEmpty(mi.label) ? mi.gameObject.name : mi.label;
                Add(name, mi.Control?.parameter?.name, mi.gameObject);
                if (mi.Control != null && mi.Control.type == Ctl.ControlType.SubMenu && mi.Control.subMenu != null)
                    Walk(mi.Control.subMenu, mi.gameObject, new HashSet<VRCExpressionsMenu>());
            }
            foreach (var ins in _avatar.GetComponentsInChildren<ModularAvatarMenuInstaller>(true))
                Walk(ins.menuToAppend, ins.gameObject, new HashSet<VRCExpressionsMenu>());
#endif
            return map;
        }

        GameObject GimmickRootOf(GameObject go)
        {
            if (go == null || go == _avatar) return null;
#if KAIHEN_MA
            // 一番近い Menu Installer（＝ギミックの Prefab の根元のことが多い）を優先
            for (var t = go.transform; t != null && t != _avatar.transform; t = t.parent)
                if (t.GetComponent<ModularAvatarMenuInstaller>() != null) return t.gameObject;
#endif
            return go;
        }

        void ReadParams(VRCExpressionParameters p)
        {
            _params.Clear();
            _totalCost = 0;
            if (p == null || p.parameters == null) return;
            _totalCost = p.CalcTotalCost();
            var tmp = CreateInstance<VRCExpressionParameters>();
            try
            {
                foreach (var x in p.parameters)
                {
                    if (x == null || string.IsNullOrEmpty(x.name)) continue;
                    int cost = 0;
                    if (x.networkSynced)
                    {
                        tmp.parameters = new[] { x };
                        cost = tmp.CalcTotalCost();
                    }
                    _params.Add(new Param
                    {
                        name = x.name, type = x.valueType, saved = x.saved, synced = x.networkSynced,
                        def = x.defaultValue, cost = cost,
                    });
                }
            }
            finally
            {
                DestroyImmediate(tmp);
            }
        }

        void ReadMenu(VRCExpressionsMenu m, Node parent, string prefix, HashSet<VRCExpressionsMenu> stack,
            Dictionary<string, List<(string param, GameObject go)>> origins)
        {
            if (m == null || !stack.Add(m)) return;
            foreach (var c in MenuLogic.Logical(m, out _))
            {
                var n = new Node
                {
                    name = c.name ?? "", path = prefix + (c.name ?? ""), icon = c.icon, type = c.type,
                    param = c.parameter?.name ?? "", value = c.value,
                };
                if (origins.TryGetValue(n.name, out var cands))
                {
                    var hit = cands.FirstOrDefault(x => x.param == n.param);
                    if (hit.go == null && cands.Count == 1) hit = cands[0];
                    n.origin = hit.go;
                    n.gimmick = GimmickRootOf(hit.go);
                }
                // パペット系は複数のパラメータを使う
                var used = new List<string>();
                if (!string.IsNullOrEmpty(n.param)) used.Add(n.param);
                if (c.subParameters != null) used.AddRange(c.subParameters.Where(s => s != null && !string.IsNullOrEmpty(s.name)).Select(s => s.name));
                foreach (var u in used)
                {
                    var pr = _params.FirstOrDefault(x => x.name == u);
                    if (pr != null) pr.usedBy.Add(n.path);
                }
                parent.kids.Add(n);
                if (c.type == Ctl.ControlType.SubMenu && c.subMenu != null)
                    ReadMenu(c.subMenu, n, n.path + "/", stack, origins);
            }
            stack.Remove(m);
        }

        void Analyze()
        {
            _warnings.Clear();
            _infos.Clear();
            _dupNames.Clear();
            if (_root == null) return;
            var all = Flatten(_root).Where(n => !n.isRoot).ToList();

            if (_totalCost > VRCExpressionParameters.MAX_PARAMETER_COST)
                _warnings.Add($"パラメータが上限を超えています（{_totalCost} / {VRCExpressionParameters.MAX_PARAMETER_COST} bit）。アップロードできません。「ギミックごと外す」で減らせます。");
            else if (_totalCost > VRCExpressionParameters.MAX_PARAMETER_COST - 24)
                _warnings.Add($"パラメータの残りが少ないです（あと {VRCExpressionParameters.MAX_PARAMETER_COST - _totalCost} bit）。");

            var noIcon = all.Count(n => n.icon == null);
            if (noIcon > 0) _infos.Add($"アイコンが無い項目が {noIcon} 個あります（ゲーム内で見分けにくくなります）。");

            foreach (var n in all.Where(n => n.type == Ctl.ControlType.SubMenu && n.kids.Count == 0))
                _warnings.Add($"中身が空のサブメニュー: {n.path}");

            foreach (var n in all.Where(n => !string.IsNullOrEmpty(n.param) && _params.All(p => p.name != n.param)))
                _warnings.Add($"「{n.path}」が使うパラメータ「{n.param}」がありません（押しても何も起きません）。");

            foreach (var g in Flatten(_root))
            {
                var pages = (g.kids.Count - 1) / (MenuLogic.PageMax - 1) + 1;
                if (g.kids.Count > MenuLogic.PageMax)
                    _infos.Add($"「{(g.isRoot ? "メインメニュー" : g.path)}」は {g.kids.Count} 個あるので、ゲーム内では「More」で {pages} ページに分かれます。");
                foreach (var d in g.kids.GroupBy(k => k.name).Where(x => x.Count() > 1))
                    _dupNames.Add(((g.isRoot ? "" : g.path + "/") + d.Key, d.Count()));
            }
            foreach (var d in _dupNames)
                _infos.Add($"同じ名前の項目が {d.count} 個あります: {d.path}（隠すと全部まとめて隠れます）");

            var unsyncedUnused = _params.Where(p => p.synced && p.usedBy.Count == 0 && !p.name.StartsWith("VRC")).ToList();
            if (unsyncedUnused.Count > 0)
                _infos.Add($"メニューから使われていない同期パラメータが {unsyncedUnused.Count} 個あります（ギミック内部で使っている物もあります）。パラメータタブで確認できます。");
        }

        static IEnumerable<Node> Flatten(Node n)
        {
            yield return n;
            foreach (var k in n.kids)
            foreach (var x in Flatten(k))
                yield return x;
        }

        // ───── 画面 ─────
        void OnGUI()
        {
            if (_eyeOn == null)
            {
                _eyeOn = EditorGUIUtility.IconContent("animationvisibilitytoggleon");
                _eyeOff = EditorGUIUtility.IconContent("animationvisibilitytoggleoff");
                _dim = new GUIStyle(EditorStyles.label) { normal = { textColor = new Color(0.5f, 0.5f, 0.5f) } };
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                EditorGUI.BeginChangeCheck();
                _avatar = (GameObject)EditorGUILayout.ObjectField(_avatar, typeof(GameObject), true, GUILayout.MinWidth(160));
                if (EditorGUI.EndChangeCheck())
                {
                    _avatar = KitUtil.FindAvatarRoot(_avatar) ?? _avatar;
                    _root = null;
                }
                if (GUILayout.Button(_root == null ? "読み込む" : "読み直す", EditorStyles.toolbarButton, GUILayout.Width(70))) Load();
            }

            if (_avatar == null)
            {
                EditorGUILayout.HelpBox("アバターを選んでください。", MessageType.Info);
                return;
            }
            if (_root == null)
            {
                EditorGUILayout.HelpBox(
                    "「読み込む」を押すと、ゲームで開いたときのメニューを表示します。\n" +
                    "・目のマークで「メニューから隠す」（アップロード時だけ消えます）\n" +
                    "・「ギミックごと外す」でパラメータも減らせます\n" +
                    "どちらも元のメニューやオブジェクトは書き換えません（いつでも戻せます）。", MessageType.Info);
                return;
            }

            DrawSummary();
            _tab = GUILayout.Toolbar(_tab, new[] { "メニュー", $"パラメータ（{_params.Count}）", $"注意点（{_warnings.Count + _infos.Count}）" });
            switch (_tab)
            {
                case 0: DrawMenuTab(); break;
                case 1: DrawParamTab(); break;
                case 2: DrawNoticeTab(); break;
            }
        }

        void DrawSummary()
        {
            var max = VRCExpressionParameters.MAX_PARAMETER_COST;
            var r = EditorGUILayout.GetControlRect(false, 18);
            var label = $"パラメータ {_totalCost} / {max} bit";
            if (_afterRemoveCost >= 0) label += $"　→ 外した後 {_afterRemoveCost} bit";
            var old = GUI.color;
            if (_totalCost > max) GUI.color = new Color(1f, 0.5f, 0.5f);
            EditorGUI.ProgressBar(r, Mathf.Clamp01(_totalCost / (float)max), label);
            GUI.color = old;

            var h = Hider(false);
            int hidden = h != null ? h.hiddenPaths.Count : 0;
            int removed = h != null ? h.removedObjects.Count(g => g != null) : 0;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"隠す設定 {hidden} 件 / 外すギミック {removed} 件", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
#if KAIHEN_NDMF
                if (removed > 0 && GUILayout.Button("外した後のbitを計算", EditorStyles.miniButton)) CalcAfterRemove();
#endif
                if (h != null && GUILayout.Button("設定を選択", EditorStyles.miniButton)) Selection.activeObject = h;
            }
            if (!string.IsNullOrEmpty(_note)) GUILayout.Label(_note, EditorStyles.wordWrappedMiniLabel);
        }

        void DrawMenuTab()
        {
            _search = EditorGUILayout.TextField("絞り込み", _search);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            DrawNode(_root, 0, false, false);
            EditorGUILayout.EndScrollView();
            DrawDetail();
        }

        bool Matches(Node n)
        {
            if (string.IsNullOrEmpty(_search)) return true;
            return Flatten(n).Any(x => KitUtil.Has(x.name, _search) || KitUtil.Has(x.param, _search));
        }

        void DrawNode(Node n, int depth, bool parentHidden, bool parentRemoved)
        {
            if (!n.isRoot && !Matches(n)) return;
            bool selfHidden = IsHiddenSelf(n);
            bool removed = parentRemoved || IsRemoved(n);
            bool hidden = parentHidden || selfHidden;

            if (!n.isRoot)
            {
                var rect = EditorGUILayout.GetControlRect(false, 22);
                if (_sel == n) EditorGUI.DrawRect(rect, new Color(0.24f, 0.48f, 0.9f, 0.25f));
                rect.xMin += depth * 16;

                // 目のボタン
                var eye = new Rect(rect.x, rect.y + 2, 20, 18);
                if (GUI.Button(eye, selfHidden ? _eyeOff : _eyeOn, GUIStyle.none)) SetHidden(n, !selfHidden);

                // 開閉
                var fold = new Rect(eye.xMax + 2, rect.y + 3, 14, 16);
                if (n.kids.Count > 0)
                {
                    if (string.IsNullOrEmpty(_search)) n.expanded = EditorGUI.Foldout(fold, n.expanded, GUIContent.none);
                    else EditorGUI.Foldout(fold, true, GUIContent.none);
                }

                var iconR = new Rect(fold.xMax + 2, rect.y + 1, 20, 20);
                if (n.icon != null) GUI.DrawTexture(iconR, n.icon, ScaleMode.ScaleToFit);
                else EditorGUI.DrawRect(new Rect(iconR.x + 4, iconR.y + 4, 12, 12), new Color(0.5f, 0.5f, 0.5f, 0.3f));

                var style = hidden || removed ? _dim : EditorStyles.label;
                var text = n.name + (removed ? "　[外す]" : hidden && !selfHidden ? "　(親ごと非表示)" : "");
                var nameR = new Rect(iconR.xMax + 4, rect.y + 2, Mathf.Max(60, rect.width - (iconR.xMax - rect.x) - 170), 18);
                GUI.Label(nameR, text, style);
                var infoR = new Rect(rect.xMax - 166, rect.y + 3, 166, 18);
                GUI.Label(infoR, TypeName(n.type) + ParamMark(n), EditorStyles.miniLabel);

                var ev = Event.current;
                if (ev.type == EventType.MouseDown && rect.Contains(ev.mousePosition) && !eye.Contains(ev.mousePosition) && !fold.Contains(ev.mousePosition))
                {
                    _sel = n;
                    if (ev.button == 1) ContextMenu(n);
                    ev.Use();
                    Repaint();
                }
            }

            if (n.isRoot || n.expanded || !string.IsNullOrEmpty(_search))
                foreach (var k in n.kids)
                    DrawNode(k, n.isRoot ? 0 : depth + 1, hidden, removed);
        }

        string ParamMark(Node n)
        {
            if (string.IsNullOrEmpty(n.param)) return "";
            var p = _params.FirstOrDefault(x => x.name == n.param);
            if (p == null) return "　(パラメータ無し)";
            return "　" + (p.synced ? $"同期{p.cost}bit" : "ローカル") + (p.saved ? "・保存" : "");
        }

        static string TypeName(Ctl.ControlType t)
        {
            switch (t)
            {
                case Ctl.ControlType.Toggle: return "トグル";
                case Ctl.ControlType.Button: return "ボタン";
                case Ctl.ControlType.SubMenu: return "サブメニュー";
                case Ctl.ControlType.RadialPuppet: return "ラジアル";
                case Ctl.ControlType.TwoAxisPuppet: return "2軸";
                case Ctl.ControlType.FourAxisPuppet: return "4軸";
            }
            return t.ToString();
        }

        void ContextMenu(Node n)
        {
            var m = new GenericMenu();
            bool h = IsHiddenSelf(n);
            m.AddItem(new GUIContent(h ? "メニューに戻す" : "メニューから隠す"), false, () => SetHidden(n, !h));
            if (n.gimmick != null)
            {
                bool r = IsRemoved(n);
                m.AddItem(new GUIContent((r ? "ギミックを戻す: " : "ギミックごと外す: ") + n.gimmick.name), false, () => SetRemoved(n, !r));
            }
            else m.AddDisabledItem(new GUIContent("ギミックごと外す（元のオブジェクトが分かりません）"));
            if (n.origin != null) m.AddItem(new GUIContent("Hierarchy で選択"), false, () => { Selection.activeGameObject = n.origin; EditorGUIUtility.PingObject(n.origin); });
            m.ShowAsContext();
        }

        void DrawDetail()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.MinHeight(86)))
            {
                if (_sel == null)
                {
                    GUILayout.Label("項目をクリックすると詳細が出ます。右クリックでメニュー。", EditorStyles.wordWrappedMiniLabel);
                    return;
                }
                var n = _sel;
                GUILayout.Label(n.path, EditorStyles.boldLabel);
                var p = _params.FirstOrDefault(x => x.name == n.param);
                var line = TypeName(n.type);
                if (!string.IsNullOrEmpty(n.param))
                {
                    line += $"　パラメータ: {n.param}";
                    if (n.type == Ctl.ControlType.Toggle || n.type == Ctl.ControlType.Button) line += $"（値 {n.value}）";
                    if (p != null) line += $"　{(p.synced ? "同期" : "ローカル")}・{(p.saved ? "保存する" : "保存しない")}・初期値 {p.def}";
                }
                GUILayout.Label(line, EditorStyles.wordWrappedMiniLabel);
                GUILayout.Label("元: " + (n.origin != null ? KitUtil.RelativePath(n.origin.transform, _avatar.transform) : "アバター本体のメニュー（または不明）"), EditorStyles.wordWrappedMiniLabel);

                using (new EditorGUILayout.HorizontalScope())
                {
                    bool h = IsHiddenSelf(n);
                    if (GUILayout.Button(h ? "メニューに戻す" : "メニューから隠す")) SetHidden(n, !h);
                    using (new EditorGUI.DisabledScope(n.gimmick == null))
                    {
                        bool r = IsRemoved(n);
                        if (GUILayout.Button(r ? "ギミックを戻す" : "ギミックごと外す"))
                        {
                            if (r || EditorUtility.DisplayDialog("ギミックごと外す",
                                    $"「{n.gimmick.name}」をアップロード時に取り除きます。\nメニュー・パラメータ・アニメーションが作られなくなります。\n\nシーン上のオブジェクトは消えません。いつでも戻せます。",
                                    "外す", "やめる"))
                                SetRemoved(n, !r);
                        }
                    }
                    using (new EditorGUI.DisabledScope(n.origin == null))
                        if (GUILayout.Button("Hierarchyで選択"))
                        {
                            Selection.activeGameObject = n.origin;
                            EditorGUIUtility.PingObject(n.origin);
                        }
                }
                if (n.gimmick != null)
                    GUILayout.Label("外す対象: " + KitUtil.RelativePath(n.gimmick.transform, _avatar.transform), EditorStyles.miniLabel);
            }
        }

        void DrawParamTab()
        {
            GUILayout.Label("同期するパラメータの合計が 256 bit までです。「ローカル」は数に入りません。", EditorStyles.wordWrappedMiniLabel);
            _scroll2 = EditorGUILayout.BeginScrollView(_scroll2);
            foreach (var p in _params.OrderByDescending(x => x.cost).ThenBy(x => x.name))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(p.name, GUILayout.MinWidth(120));
                    GUILayout.Label(p.type.ToString(), EditorStyles.miniLabel, GUILayout.Width(44));
                    GUILayout.Label(p.synced ? $"{p.cost} bit" : "ローカル", EditorStyles.miniLabel, GUILayout.Width(54));
                    GUILayout.Label(p.saved ? "保存" : "", EditorStyles.miniLabel, GUILayout.Width(28));
                    GUILayout.Label("初期 " + p.def, EditorStyles.miniLabel, GUILayout.Width(52));
                    GUILayout.Label(p.usedBy.Count > 0 ? string.Join(", ", p.usedBy) : "（メニュー外）", EditorStyles.miniLabel, GUILayout.MinWidth(80));
                }
            }
            EditorGUILayout.EndScrollView();
        }

        void DrawNoticeTab()
        {
            _scroll2 = EditorGUILayout.BeginScrollView(_scroll2);
            if (_warnings.Count == 0 && _infos.Count == 0) EditorGUILayout.HelpBox("気になる点はありません。", MessageType.Info);
            foreach (var w in _warnings) EditorGUILayout.HelpBox(w, MessageType.Warning);
            foreach (var i in _infos) EditorGUILayout.HelpBox(i, MessageType.Info);

            var h = Hider(false);
            if (h != null && _root != null)
            {
                var paths = new HashSet<string>(Flatten(_root).Select(n => n.path));
                var orphan = h.hiddenPaths.Where(p => !paths.Contains(p)).ToList();
                if (orphan.Count > 0)
                {
                    GUILayout.Space(6);
                    GUILayout.Label("見つからない「隠す」設定（名前が変わった・項目が無くなった）", EditorStyles.boldLabel);
                    foreach (var o in orphan)
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Label(o);
                            if (GUILayout.Button("消す", GUILayout.Width(44)))
                            {
                                Undo.RecordObject(h, "隠す設定を消す");
                                h.hiddenPaths.Remove(o);
                                EditorUtility.SetDirty(h);
                            }
                        }
                }
            }
            GUILayout.Space(6);
            EditorGUILayout.HelpBox("「メニューから隠す」はボタンが消えるだけで、パラメータの bit は減りません。bit を減らしたいときは「ギミックごと外す」を使ってください。", MessageType.None);
            EditorGUILayout.EndScrollView();
        }
    }

    [CustomEditor(typeof(KaihenMenuHider))]
    class KaihenMenuHiderEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            EditorGUILayout.HelpBox("アップロード時だけ、ここに書いたメニュー項目を隠し、ギミックを取り除きます。シーンや元のメニューは変更しません。", MessageType.Info);
            if (GUILayout.Button("メニュープレビューを開く")) MenuPreviewWindow.Open();
            DrawDefaultInspector();
        }
    }
}
