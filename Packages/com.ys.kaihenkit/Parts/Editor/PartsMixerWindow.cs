// パーツ組み合わせ：衣装ごとに使うパーツだけを残して、いくつかの衣装を組み合わせる
// 使わないパーツ・使わない骨・揺れもの（PhysBone）は EditorOnly にするだけなので、いつでも元に戻せる（非破壊）。
// 骨（Armature）は残したパーツが使う分だけ残すので、MA の Merge Armature でそのまま体に追従する。
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;
using Object = UnityEngine.Object;

namespace KaihenKit.Parts
{
    public class PartsMixerWindow : EditorWindow
    {
        const string EditorOnlyTag = "EditorOnly";

        class Part
        {
            public Renderer r;
            public bool on;
            public int verts;
        }

        class Source
        {
            public GameObject root;
            public Transform armature;      // Merge Armature が付いている骨の親
            public bool setUp;              // MA の Setup Outfit 済みか
            public List<Part> parts = new List<Part>();
            public bool fold = true;
            public KaihenPartsMix mix => root != null ? root.GetComponent<KaihenPartsMix>() : null;
        }

        GameObject _avatar;
        List<Source> _sources = new List<Source>();
        Vector2 _scroll;
        bool _stripBones = true;
        GameObject _addPrefab;
        readonly Dictionary<int, Texture2D> _thumbs = new Dictionary<int, Texture2D>();
        readonly Queue<Renderer> _thumbQueue = new Queue<Renderer>();
        bool _showThumbs = true;

        [MenuItem(KitUtil.MenuRoot + "パーツ組み合わせ", priority = 22)]
        public static void Open()
        {
            var w = GetWindow<PartsMixerWindow>();
            w.titleContent = new GUIContent("パーツ組み合わせ");
            w.minSize = new Vector2(380, 360);
            if (w._avatar == null) w._avatar = KitUtil.GuessAvatar();
            w.Scan();
        }

        void OnEnable()
        {
            Undo.undoRedoPerformed += OnUndo;
        }

        void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndo;
            foreach (var t in _thumbs.Values)
                if (t != null) DestroyImmediate(t);
            _thumbs.Clear();
        }

        void OnUndo()
        {
            Scan();
            Repaint();
        }

        void OnFocus()
        {
            if (_avatar == null) _avatar = KitUtil.GuessAvatar();
        }

        // ───── 衣装を探す ─────
        void Scan()
        {
            var prevOn = new Dictionary<Renderer, bool>();
            foreach (var s in _sources)
                foreach (var p in s.parts)
                    if (p.r != null) prevOn[p.r] = p.on;
            _sources.Clear();
            if (_avatar == null) return;

            var bodyRenderers = new HashSet<Renderer>();
            foreach (Transform child in _avatar.transform)
            {
                // アバター本体の物（Body・Armature 直下など）は除く：Merge Armature も Prefab の骨も無い子
                var merge = child.GetComponentsInChildren<ModularAvatarMergeArmature>(true);
                var src = new Source { root = child.gameObject };
                if (merge.Length > 0)
                {
                    src.setUp = true;
                    src.armature = merge[0].transform;
                }
                else
                {
                    // まだセットアップしていない衣装：子に Armature らしき骨がある
                    var arm = child.GetComponentsInChildren<Transform>(true)
                        .FirstOrDefault(t => t.parent == child && (KitUtil.Has(t.name, "armature") || t.Find("Hips") != null));
                    if (arm == null) continue;
                    src.armature = arm;
                }
                foreach (var r in child.GetComponentsInChildren<Renderer>(true))
                {
                    if (!(r is SkinnedMeshRenderer) && !(r is MeshRenderer)) continue;
                    var mix = src.root.GetComponent<KaihenPartsMix>();
                    bool on;
                    if (prevOn.TryGetValue(r, out var was)) on = was;
                    else if (mix != null) on = mix.kept.Contains(r);
                    else on = r.gameObject.activeInHierarchy && !r.CompareTag(EditorOnlyTag);
                    src.parts.Add(new Part { r = r, on = on, verts = MeshOf(r)?.vertexCount ?? 0 });
                }
                if (src.parts.Count == 0) continue;
                src.parts = src.parts.OrderBy(p => p.r is MeshRenderer).ThenBy(p => p.r.name).ToList();
                _sources.Add(src);
            }
        }

        static Mesh MeshOf(Renderer r)
        {
            if (r is SkinnedMeshRenderer s) return s.sharedMesh;
            var mf = r.GetComponent<MeshFilter>();
            return mf != null ? mf.sharedMesh : null;
        }

        // ───── 画面 ─────
        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                _avatar = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
                if (EditorGUI.EndChangeCheck())
                {
                    if (_avatar != null) _avatar = KitUtil.FindAvatarRoot(_avatar) ?? _avatar;
                    Scan();
                }
                if (GUILayout.Button("再読込", GUILayout.Width(52))) Scan();
            }
            if (_avatar == null)
            {
                EditorGUILayout.HelpBox("アバターを選んでください。", MessageType.Info);
                return;
            }

            EditorGUILayout.HelpBox(
                "いくつかの衣装から使うパーツだけを選んで組み合わせます（例: A の上着 ＋ B のスカート）。\n" +
                "チェックを外したパーツと、そのパーツだけが使う骨・揺れものは EditorOnly になり、アップロードされません。\n" +
                "消すわけではないので、「元に戻す」でいつでも戻せます。骨は残したパーツが使う分だけ残すので、体にちゃんと追従します。",
                MessageType.None);

            // 衣装を追加
            using (new EditorGUILayout.HorizontalScope())
            {
                _addPrefab = (GameObject)EditorGUILayout.ObjectField("衣装を追加", _addPrefab, typeof(GameObject), false);
                using (new EditorGUI.DisabledScope(_addPrefab == null))
                    if (GUILayout.Button("着せる", GUILayout.Width(52))) AddOutfit(_addPrefab);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _stripBones = GUILayout.Toggle(_stripBones, new GUIContent("使わない骨・揺れものも外す", "外したパーツだけが使っていた骨と PhysBone も EditorOnly にします（負荷が下がります）"), EditorStyles.miniButton);
                _showThumbs = GUILayout.Toggle(_showThumbs, "サムネ", EditorStyles.miniButton, GUILayout.Width(48));
            }

            if (_sources.Count == 0)
            {
                EditorGUILayout.HelpBox("アバターの中に衣装が見つかりません。上の「衣装を追加」から Prefab を入れてください。", MessageType.Info);
                return;
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (var s in _sources.ToList()) DrawSource(s);
            EditorGUILayout.EndScrollView();

            int dirty = _sources.Count(IsDirty);
            using (new EditorGUI.DisabledScope(dirty == 0))
            {
                if (GUILayout.Button(dirty == 0 ? "（変更はありません）" : $"選んだパーツだけ残す（{dirty} 着分を反映）", GUILayout.Height(30)))
                {
                    foreach (var s in _sources.Where(IsDirty).ToList()) Apply(s);
                    Scan();
                }
            }

            PumpThumbs();
        }

        bool IsDirty(Source s)
        {
            var mix = s.mix;
            var keep = new HashSet<Renderer>(s.parts.Where(p => p.on).Select(p => p.r));
            if (mix == null) return s.parts.Any(p => !p.on);
            return !keep.SetEquals(mix.kept.Where(r => r != null));
        }

        void DrawSource(Source s)
        {
            if (s.root == null) return;
            var mix = s.mix;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    s.fold = EditorGUILayout.Foldout(s.fold, s.root.name + "　" + s.parts.Count(p => p.on) + " / " + s.parts.Count, true);
                    GUILayout.FlexibleSpace();
                    if (!s.setUp)
                    {
                        if (GUILayout.Button(new GUIContent("Setup Outfit", "MA で体に追従するようにセットアップします"), EditorStyles.miniButton))
                        {
                            nadena.dev.modular_avatar.core.editor.SetupOutfit.SetupOutfitUI(s.root);
                            Scan();
                            GUIUtility.ExitGUI();
                        }
                    }
                    if (mix != null) GUILayout.Label("組み合わせ中", EditorStyles.miniBoldLabel);
                    if (GUILayout.Button("全部", EditorStyles.miniButtonLeft, GUILayout.Width(36))) s.parts.ForEach(p => p.on = true);
                    if (GUILayout.Button("なし", EditorStyles.miniButtonMid, GUILayout.Width(36))) s.parts.ForEach(p => p.on = false);
                    using (new EditorGUI.DisabledScope(mix == null))
                        if (GUILayout.Button("元に戻す", EditorStyles.miniButtonRight, GUILayout.Width(56)))
                        {
                            Restore(s, true);
                            Scan();
                            GUIUtility.ExitGUI();
                        }
                }
                if (!s.fold) return;
                if (!s.setUp) EditorGUILayout.HelpBox("まだ体に追従するようにセットアップされていません。「Setup Outfit」を押してください。", MessageType.Warning);

                foreach (var p in s.parts)
                {
                    if (p.r == null) continue;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        p.on = EditorGUILayout.Toggle(p.on, GUILayout.Width(16));
                        if (_showThumbs)
                        {
                            var rect = GUILayoutUtility.GetRect(40, 40, GUILayout.Width(40), GUILayout.Height(40));
                            EditorGUI.DrawRect(rect, new Color(0, 0, 0, 0.15f));
                            if (_thumbs.TryGetValue(p.r.GetInstanceID(), out var tex) && tex != null) GUI.DrawTexture(rect, tex, ScaleMode.ScaleToFit);
                            else if (!_thumbQueue.Contains(p.r)) _thumbQueue.Enqueue(p.r);
                        }
                        using (new EditorGUILayout.VerticalScope())
                        {
                            if (GUILayout.Button(p.r.name, p.on ? EditorStyles.label : new GUIStyle(EditorStyles.label) { normal = { textColor = Color.gray } }))
                            {
                                Selection.activeObject = p.r.gameObject;
                                EditorGUIUtility.PingObject(p.r.gameObject);
                            }
                            GUILayout.Label((p.r is SkinnedMeshRenderer ? "服" : "小物（骨に付いている）") + "　頂点 " + p.verts.ToString("N0") +
                                            "　マテリアル " + p.r.sharedMaterials.Length, EditorStyles.miniLabel);
                        }
                    }
                }
            }
        }

        // ───── サムネ（1フレームに1枚ずつ撮る） ─────
        void PumpThumbs()
        {
            if (!_showThumbs || _thumbQueue.Count == 0 || Event.current.type != EventType.Repaint) return;
            var r = _thumbQueue.Dequeue();
            if (r == null) return;
            var changed = new List<GameObject>();
            bool wasEnabled = r.enabled;
            try
            {
                for (var t = r.transform; t != null; t = t.parent)
                    if (!t.gameObject.activeSelf)
                    {
                        t.gameObject.SetActive(true);
                        changed.Add(t.gameObject);
                    }
                r.enabled = true;
                var tex = IconCapture.Capture(new[] { r }, _avatar.transform, new IconCapture.Options { size = 64, outline = false, angle = IconCapture.Angle.Front, margin = 0.04f });
                _thumbs[r.GetInstanceID()] = tex;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[改変キット] サムネ撮影に失敗: " + ex.Message);
                _thumbs[r.GetInstanceID()] = null;
            }
            finally
            {
                r.enabled = wasEnabled;
                foreach (var g in changed) g.SetActive(false);
            }
            if (_thumbQueue.Count > 0) Repaint();
        }

        // ───── 衣装の追加 ─────
        void AddOutfit(GameObject prefab)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, _avatar.transform);
            if (go == null) return;
            Undo.RegisterCreatedObjectUndo(go, "衣装を追加");
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            try
            {
                nadena.dev.modular_avatar.core.editor.SetupOutfit.SetupOutfitUI(go);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[改変キット] Setup Outfit に失敗: " + ex.Message);
            }
            _addPrefab = null;
            Scan();
            var src = _sources.FirstOrDefault(s => s.root == go);
            if (src != null)
            {
                // 新しく入れた衣装は、最初は全部オフ（使うパーツだけチェックしてもらう）
                src.parts.ForEach(p => p.on = false);
                src.fold = true;
            }
        }

        // ───── 反映 ─────
        void Apply(Source s)
        {
            Undo.SetCurrentGroupName("パーツ組み合わせ");
            int group = Undo.GetCurrentGroup();

            Restore(s, false); // 前の状態に戻してから付け直す
            var keep = s.parts.Where(p => p.on && p.r != null).Select(p => p.r).ToList();
            var drop = s.parts.Where(p => !p.on && p.r != null).Select(p => p.r).ToList();
            if (drop.Count == 0)
            {
                Undo.CollapseUndoOperations(group);
                return;
            }

            var mix = Undo.AddComponent<KaihenPartsMix>(s.root);
            mix.kept = keep;

            // 残すパーツが使う Transform（骨・親）
            var used = new HashSet<Transform>();
            void UseUp(Transform t)
            {
                for (; t != null && t != s.root.transform.parent; t = t.parent)
                    if (!used.Add(t)) break;
            }
            foreach (var r in keep)
            {
                UseUp(r.transform);
                if (r is SkinnedMeshRenderer smr)
                {
                    if (smr.rootBone != null) UseUp(smr.rootBone);
                    foreach (var b in smr.bones)
                        if (b != null) UseUp(b);
                }
            }
            // 残すパーツの揺れもの・コライダーが使う骨も残す
            foreach (var pb in s.root.GetComponentsInChildren<VRCPhysBoneBase>(true))
            {
                var root = pb.GetRootTransform();
                if (root == null || !used.Contains(root)) continue;
                UseUp(pb.transform);
                foreach (var c in pb.colliders)
                    if (c != null) UseUp(c.transform);
            }

            // 外すパーツ：GameObject ごと EditorOnly。子に使う物があるときはレンダラーだけ止める
            foreach (var r in drop)
            {
                bool hasUsedChild = r.GetComponentsInChildren<Transform>(true).Any(t => t != r.transform && used.Contains(t));
                if (!hasUsedChild && !used.Contains(r.transform))
                    HideObject(mix, r.gameObject);
                else
                {
                    mix.renderers.Add(new KaihenPartsMix.ChangedRenderer { target = r, enabled = r.enabled });
                    Undo.RecordObject(r, "パーツ組み合わせ");
                    r.enabled = false;
                }
            }

            if (_stripBones && s.armature != null)
            {
                // 使わない揺れもの：付いている物ごと外せればそうする。外せなければ止める
                foreach (var pb in s.root.GetComponentsInChildren<VRCPhysBoneBase>(true))
                {
                    var root = pb.GetRootTransform();
                    if (root != null && used.Contains(root)) continue;
                    if (IsHidden(pb.transform)) continue;
                    if (!used.Contains(pb.transform) && !pb.GetComponentsInChildren<Transform>(true).Any(used.Contains))
                        HideObject(mix, pb.gameObject);
                    else if (pb.enabled)
                    {
                        mix.components.Add(new KaihenPartsMix.ChangedComponent { target = pb, enabled = pb.enabled });
                        Undo.RecordObject(pb, "パーツ組み合わせ");
                        pb.enabled = false;
                    }
                }
                // 使わない骨：使う物の無い枝を、いちばん上でまとめて外す
                foreach (var t in s.armature.GetComponentsInChildren<Transform>(true))
                {
                    if (t == s.armature || used.Contains(t)) continue;
                    if (t.parent != null && !used.Contains(t.parent)) continue; // 上の枝で外れる
                    if (IsHidden(t)) continue;
                    if (t.GetComponentsInChildren<Transform>(true).Any(used.Contains)) continue;
                    HideObject(mix, t.gameObject);
                }
            }

            EditorUtility.SetDirty(mix);
            Undo.CollapseUndoOperations(group);
            Debug.Log($"[改変キット] {s.root.name}: パーツ {keep.Count} 個を残し、{drop.Count} 個を外しました（EditorOnly）");
        }

        static bool IsHidden(Transform t)
        {
            for (; t != null; t = t.parent)
                if (t.CompareTag(EditorOnlyTag)) return true;
            return false;
        }

        static void HideObject(KaihenPartsMix mix, GameObject go)
        {
            if (mix.objects.Any(o => o.target == go)) return;
            mix.objects.Add(new KaihenPartsMix.ChangedObject { target = go, tag = go.tag, active = go.activeSelf });
            Undo.RecordObject(go, "パーツ組み合わせ");
            go.tag = EditorOnlyTag;
            go.SetActive(false);
            EditorUtility.SetDirty(go);
        }

        static void Restore(Source s, bool collapse)
        {
            var mix = s.mix;
            if (mix == null) return;
            int group = Undo.GetCurrentGroup();
            if (collapse) Undo.SetCurrentGroupName("パーツ組み合わせを元に戻す");
            foreach (var o in mix.objects)
            {
                if (o.target == null) continue;
                Undo.RecordObject(o.target, "元に戻す");
                o.target.tag = string.IsNullOrEmpty(o.tag) ? "Untagged" : o.tag;
                o.target.SetActive(o.active);
                EditorUtility.SetDirty(o.target);
            }
            foreach (var c in mix.components)
            {
                if (c.target == null) continue;
                Undo.RecordObject(c.target, "元に戻す");
                c.target.enabled = c.enabled;
            }
            foreach (var r in mix.renderers)
            {
                if (r.target == null) continue;
                Undo.RecordObject(r.target, "元に戻す");
                r.target.enabled = r.enabled;
            }
            Undo.DestroyObjectImmediate(mix);
            if (collapse) Undo.CollapseUndoOperations(group);
        }
    }

    [CustomEditor(typeof(KaihenPartsMix))]
    class KaihenPartsMixEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            var mix = (KaihenPartsMix)target;
            EditorGUILayout.HelpBox($"パーツ組み合わせで、パーツ {mix.kept.Count} 個を残しています。外した物は EditorOnly になっていて、アップロードされません。\n元に戻すときは「パーツ組み合わせ」画面の「元に戻す」を使ってください。", MessageType.Info);
            if (GUILayout.Button("パーツ組み合わせを開く")) PartsMixerWindow.Open();
        }
    }
}
#endif
