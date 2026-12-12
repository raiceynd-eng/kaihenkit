// MMD 対応：MMD ワールドで表情が動かない原因を調べて、アップロード時に直す
// 設定はアバターの中の「MMD 対応」に保存する（シーンのアバターや元のファイルは変えない）
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.FaceAnim
{
    public class MmdWindow : EditorWindow
    {
        const string RootName = "MMD 対応";

        GameObject _avatar;
        KaihenMmdSetup _setup;
        SkinnedMeshRenderer _face;
        string[] _keys = new string[0];

        // preview: one avatar key shown on the scene face, put back when stopped
        string _previewMmd;
        int _previewIdx = -1;
        float _previewOld;

        [MenuItem(KitUtil.MenuRoot + "表情改変/MMD 対応", priority = 34)]
        public static void Open()
        {
            var w = GetWindow<MmdWindow>();
            w.titleContent = new GUIContent("MMD 対応");
            w.minSize = new Vector2(420, 420);
            if (w._avatar == null) w.SetAvatar(KitUtil.GuessAvatar());
        }

        // a shape key shown here is set on the face directly: put it back before a save, Play or upload
        void OnEnable() => KitPreview.EndAll += StopPreview;

        void OnDisable()
        {
            KitPreview.EndAll -= StopPreview;
            StopPreview();
        }
        void OnHierarchyChange() { if (_avatar != null) Refresh(); _report = null; Repaint(); }

        void SetAvatar(GameObject a)
        {
            StopPreview();
            _avatar = a != null ? KitUtil.FindAvatarRoot(a) ?? a : null;
            Refresh();
        }

        void Refresh()
        {
            _setup = null;
            _face = null;
            _keys = new string[0];
            if (_avatar == null) return;
            _setup = _avatar.GetComponentInChildren<KaihenMmdSetup>(true);
            _face = KitUtil.FindFaceMesh(_avatar);
            if (_face != null && _face.sharedMesh != null)
            {
                var m = _face.sharedMesh;
                _keys = Enumerable.Range(0, m.blendShapeCount).Select(m.GetBlendShapeName).ToArray();
            }
        }

        KaihenMmdSetup EnsureSetup()
        {
            if (_setup != null) return _setup;
            var go = new GameObject(RootName);
            Undo.RegisterCreatedObjectUndo(go, "MMD 対応");
            go.transform.SetParent(_avatar.transform, false);
            _setup = Undo.AddComponent<KaihenMmdSetup>(go);
            _setup.morphs = MmdMorphs.AutoRows(_face, _avatar);
            _report = null;
            EditorUtility.SetDirty(_setup);
            return _setup;
        }

        void StartPreview(KaihenMmdSetup.Morph m)
        {
            StopPreview();
            if (_face == null || _face.sharedMesh == null) return;
            // a key the mesh already has is shown as it is; otherwise the chosen avatar key at its strength
            string key = _face.sharedMesh.GetBlendShapeIndex(m.mmd) >= 0 ? m.mmd : m.source;
            int i = string.IsNullOrEmpty(key) ? -1 : _face.sharedMesh.GetBlendShapeIndex(key);
            if (i < 0) return;
            _previewMmd = m.mmd;
            _previewIdx = i;
            _previewOld = _face.GetBlendShapeWeight(i);
            _face.SetBlendShapeWeight(i, key == m.mmd ? 100f : 100f * m.weight);
            SceneView.RepaintAll();
        }

        void StopPreview()
        {
            if (_previewIdx >= 0 && _face != null) _face.SetBlendShapeWeight(_previewIdx, _previewOld);
            _previewIdx = -1;
            _previewMmd = null;
            SceneView.RepaintAll();
        }

        static GUIStyle _chip;
        static void Chip(string text, Color c, string tip)
        {
            if (_chip == null) _chip = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            var r = GUILayoutUtility.GetRect(new GUIContent(text), _chip, GUILayout.Width(58), GUILayout.Height(18));
            EditorGUI.DrawRect(r, c);
            GUI.Label(r, new GUIContent(text, tip), _chip);
        }

        MmdCheck.Report _report;
        bool _showKeys;
        Vector2 _outer;

        void OnFocus() => _report = null;

        void OnGUI()
        {
            EditorGUI.BeginChangeCheck();
            var a = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck()) { SetAvatar(a); _report = null; }
            if (_avatar == null)
            {
                EditorGUILayout.HelpBox("アバターを選んでください。", MessageType.Info);
                return;
            }
            if (_face == null)
            {
                EditorGUILayout.HelpBox("顔のメッシュが見つかりません。アバターの Descriptor の「Lip Sync」に顔のメッシュを入れてください。", MessageType.Warning);
                return;
            }
            if (_report == null) _report = MmdCheck.Run(_avatar);

            _outer = EditorGUILayout.BeginScrollView(_outer);
            EditorGUILayout.HelpBox("MMD ワールドで表情が動かない原因を調べて、アップロードするときに直します（シーンのアバターや元のファイルは変えません）。", MessageType.None);
            DrawCheck();
            EditorGUILayout.Space(6);
            if (_setup == null)
            {
                if (GUILayout.Button("MMD で表情が動くように直す（アップロード時）", GUILayout.Height(30))) EnsureSetup();
            }
            else
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("✔ 直す設定が入っています（アバターの中の「" + RootName + "」）", EditorStyles.boldLabel);
                    if (GUILayout.Button(new GUIContent("やめる", "アバターの中の「" + RootName + "」を消します（元に戻せます）"), GUILayout.Width(60)))
                    {
                        StopPreview();
                        Undo.DestroyObjectImmediate(_setup.gameObject);
                        _setup = null;
                        GUIUtility.ExitGUI();
                    }
                }
                EditorGUILayout.Space(4);
                _showKeys = EditorGUILayout.Foldout(_showKeys, "足りない MMD のキーを作る（キーが無いアバター用・ふだんは不要）", true);
                if (_showKeys)
                {
                    EditorGUI.BeginChangeCheck();
                    bool add = EditorGUILayout.ToggleLeft("無いキーを、似たキーから作る", _setup.addMissing);
                    if (EditorGUI.EndChangeCheck()) Set(() => _setup.addMissing = add);
                    if (_setup.addMissing)
                    {
                        if (GUILayout.Button(new GUIContent("自動で当てはめ直す", "今の設定を捨てて、アバターのキーから選び直します")))
                        {
                            StopPreview();
                            Set(() => _setup.morphs = MmdMorphs.AutoRows(_face, _avatar));
                        }
                        DrawRows();
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        void Set(System.Action change)
        {
            Undo.RecordObject(_setup, "MMD 対応");
            change();
            EditorUtility.SetDirty(_setup);
        }

        static GUIStyle _mark;
        /// <summary>One check: a mark, what was found, and what is done about it</summary>
        bool Item(bool ok, string title, string detail, string toggleLabel = null, bool toggle = false, System.Action<bool> setToggle = null)
        {
            if (_mark == null) _mark = new GUIStyle(EditorStyles.boldLabel) { fontSize = 14, alignment = TextAnchor.UpperCenter };
            bool fixedBySetup = !ok && toggleLabel != null && _setup != null && toggle;
            var col = ok ? new Color(0.3f, 0.7f, 0.35f) : fixedBySetup ? new Color(0.3f, 0.55f, 0.95f) : new Color(0.9f, 0.45f, 0.2f);
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                var old = GUI.contentColor;
                GUI.contentColor = col;
                GUILayout.Label(ok ? "✔" : fixedBySetup ? "➜" : "✖", _mark, GUILayout.Width(20));
                GUI.contentColor = old;
                using (new EditorGUILayout.VerticalScope())
                {
                    GUILayout.Label(title, EditorStyles.boldLabel);
                    if (!string.IsNullOrEmpty(detail)) GUILayout.Label(detail, EditorStyles.wordWrappedMiniLabel);
                    if (!ok && toggleLabel != null && _setup != null)
                    {
                        EditorGUI.BeginChangeCheck();
                        bool v = EditorGUILayout.ToggleLeft(toggleLabel, toggle);
                        if (EditorGUI.EndChangeCheck()) Set(() => setToggle(v));
                    }
                }
            }
            return ok;
        }

        void DrawCheck()
        {
            var r = _report;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("動かない原因のチェック", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("もう一度調べる", EditorStyles.miniButton, GUILayout.Width(90))) { Refresh(); _report = null; GUIUtility.ExitGUI(); }
            }

            int bodies = _avatar.transform.Cast<Transform>().Count(t => t.name == "Body" && !KitUtil.IsEditorOnly(t));
            bool atBody = r.facePath == "Body" && bodies == 1;
            Item(atBody, atBody ? "顔のメッシュはアバター直下の「Body」"
                    : r.facePath == "Body" ? "アバター直下に「Body」が " + bodies + " 個ある" : "顔のメッシュが「Body」ではない（" + r.facePath + "）",
                atBody ? null : "MMD ワールドは、アバター直下の「Body」という名前のメッシュの表情を動かします。顔が別の所にあったり、同じ名前が他にもあると動かないことがあります。",
                "アップロード時に、顔だけを「Body」にする（ほかの Body は名前を変える）", _setup != null && _setup.faceAsBody, v => _setup.faceAsBody = v);

            Item(r.mmdKeys > 0, r.mmdKeys > 0 ? "MMD のキー " + r.mmdKeys + " 個（あ・まばたき など）" : "顔に MMD のキーが無い",
                r.mmdKeys > 0 ? null : "下の「足りない MMD のキーを作る」で、似たキーから作れます。");

            string layers = r.faceLayers.Count == 0 ? null : string.Join("\n", r.faceLayers.Take(8).Select(x => "・" + x)) + (r.faceLayers.Count > 8 ? "\n…ほか " + (r.faceLayers.Count - 8) + " 個" : "");
            Item(r.faceLayers.Count == 0, r.faceLayers.Count == 0 ? "顔を動かす FX は無い" : "顔を動かす FX が " + r.faceLayers.Count + " 個（表情・まばたき など）",
                r.faceLayers.Count == 0 ? null : "これが動いていると、ワールドの表情を上書きして止めてしまいます（いちばん多い原因）。\n" + layers,
                "MMD ワールドの中だけ止める（ほかのワールドではいつも通り）", _setup != null && _setup.stopFaceLayers, v => _setup.stopFaceLayers = v);

            Item(r.tracking.Count == 0, r.tracking.Count == 0 ? "口パク・まばたきは MMD のキーとぶつからない" : "口パク・まばたきが MMD のキーを使っている",
                r.tracking.Count == 0 ? null : string.Join("、", r.tracking) + "\n口パクやまばたきが同じキーを動かすと、ワールドの口や目が上書きされます。",
                "口パク・まばたき用にキーのコピーを作って分ける", _setup != null && _setup.splitTracking, v => _setup.splitTracking = v);

            if (r.maOff != null)
            {
                Item(false, "Modular Avatar の「MMD ワールド対応」が OFF", "OFF だと、表情を MMD ワールドの中だけ止めることができません。");
                if (GUILayout.Button("ON にする（" + r.maOff.name + "）"))
                {
                    Undo.RecordObject(r.maOff, "MMD 対応");
                    r.maOff.MMDWorldSupport = true;
                    EditorUtility.SetDirty(r.maOff);
                    _report = null;
                }
            }
            if (r.aaoOff != null)
            {
                Item(false, "Avatar Optimizer の「MMD ワールドとの互換性」が OFF", "OFF だと、使っていないように見える MMD のキーが最適化で消えることがあります。");
                if (GUILayout.Button("ON にする（" + r.aaoOff.name + "）"))
                {
                    var so = new SerializedObject(r.aaoOff);
                    so.FindProperty("mmdWorldCompatibility").boolValue = true;
                    so.ApplyModifiedProperties();
                    _report = null;
                }
            }
        }

        void DrawRows()
        {
            var mesh = _face.sharedMesh;
            var options = new List<string> { "（作らない）" };
            options.AddRange(_keys);
            var popup = options.Select(o => o.Replace("/", "／")).ToArray();

            GUILayout.Label("MMD のキー → 元にするアバターのキー", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("「▶」でシーンの顔に出して確かめられます。強さは、動きが大きすぎるときに下げます。", EditorStyles.wordWrappedMiniLabel);
            string group = null;
            foreach (var m in _setup.morphs)
            {
                var def = MmdMorphs.Find(m.mmd);
                string g = def != null ? def.group : "その他";
                if (g != group)
                {
                    group = g;
                    EditorGUILayout.Space(2);
                    GUILayout.Label(g, EditorStyles.miniBoldLabel);
                }
                bool exists = mesh.GetBlendShapeIndex(m.mmd) >= 0;
                bool make = !exists && !string.IsNullOrEmpty(m.source) && mesh.GetBlendShapeIndex(m.source) >= 0 && m.weight > 0f;
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(new GUIContent(m.mmd, def?.tip), GUILayout.Width(70));
                    if (exists) Chip("元からある", new Color(0.3f, 0.65f, 0.35f, 0.55f), "顔のメッシュにこの名前のキーがあるので、そのまま使います");
                    else if (make) Chip("作る", new Color(0.3f, 0.5f, 0.9f, 0.55f), "右のキーからアップロード時に作ります");
                    else Chip("無し", new Color(0.5f, 0.5f, 0.5f, 0.35f), "このキーは作りません（MMD でこの表情は動きません）");

                    using (new EditorGUI.DisabledScope(exists))
                    {
                        int cur = string.IsNullOrEmpty(m.source) ? 0 : System.Array.IndexOf(_keys, m.source) + 1;
                        if (cur < 0) cur = 0;
                        EditorGUI.BeginChangeCheck();
                        int sel = EditorGUILayout.Popup(cur, popup, GUILayout.MinWidth(120));
                        float w = EditorGUILayout.Slider(m.weight, 0f, 1f, GUILayout.Width(130));
                        if (EditorGUI.EndChangeCheck())
                        {
                            Undo.RecordObject(_setup, "MMD 対応");
                            m.source = sel <= 0 ? "" : _keys[sel - 1];
                            m.weight = w;
                            EditorUtility.SetDirty(_setup);
                            if (_previewMmd == m.mmd) StartPreview(m);
                        }
                    }
                    using (new EditorGUI.DisabledScope(!exists && !make))
                    {
                        bool on = _previewMmd == m.mmd;
                        if (GUILayout.Button(new GUIContent(on ? "■" : "▶", on ? "見るのをやめる" : "シーンの顔で見てみる"), EditorStyles.miniButton, GUILayout.Width(22)))
                        {
                            if (on) StopPreview();
                            else StartPreview(m);
                        }
                    }
                }
            }
        }

    }
}
#endif
