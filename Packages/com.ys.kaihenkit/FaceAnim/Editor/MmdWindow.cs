// MMD 対応：MMD ワールドで、ワールドのダンスに合わせて表情（あ・まばたき など）が動くようにする
// 設定はアバターの中の「MMD 対応」に保存して、アップロード時に顔メッシュのコピーへキーを足す（元のメッシュは変えない）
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
        Vector2 _scroll;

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

        void OnDisable() => StopPreview();
        void OnHierarchyChange() { if (_avatar != null) Refresh(); Repaint(); }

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

        void OnGUI()
        {
            EditorGUI.BeginChangeCheck();
            var a = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck()) SetAvatar(a);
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

            if (_setup == null)
            {
                EditorGUILayout.HelpBox(
                    "MMD ワールドで踊るとき、ワールドのダンスに合わせて表情（口の「あ」・まばたき・笑い など）が動くようにします。\n\n" +
                    "・MMD 用のキーが無いアバターでも、似たキー（口の形・目閉じ など）から自動で作ります\n" +
                    "・アップロードするときにだけ、顔メッシュのコピーへ足します（元のメッシュは変えません）\n" +
                    "・顔のメッシュがアバター直下の「Body」でなくても（キメラなど）、アップロード時に合わせます\n" +
                    "・表情メニューなど、顔を動かす FX は MMD ワールドの中だけ止めて、ワールドの表情を優先します", MessageType.Info);
                if (GUILayout.Button("MMD 対応にする（自動で当てはめ）", GUILayout.Height(30))) EnsureSetup();
                return;
            }

            DrawStatus();
            EditorGUILayout.Space(4);
            DrawRows();
            EditorGUILayout.Space(4);
            DrawOptions();
        }

        void DrawStatus()
        {
            var mesh = _face.sharedMesh;
            int have = 0, make = 0, none = 0;
            foreach (var m in _setup.morphs)
            {
                if (mesh.GetBlendShapeIndex(m.mmd) >= 0) have++;
                else if (!string.IsNullOrEmpty(m.source) && mesh.GetBlendShapeIndex(m.source) >= 0 && m.weight > 0f) make++;
                else none++;
            }
            string path = AnimationUtility.CalculateTransformPath(_face.transform, _avatar.transform);
            bool atBody = path == "Body";
            EditorGUILayout.HelpBox(
                "顔メッシュ：" + path + (atBody ? "" : "（アップロード時に「Body」にします）") + "\n" +
                "MMD のキー " + _setup.morphs.Count + " 個のうち　元からある " + have + "　／　作る " + make + "　／　無し " + none,
                none > _setup.morphs.Count / 2 ? MessageType.Warning : MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("自動で当てはめ直す", "今の設定を捨てて、アバターのキーから選び直します")))
                {
                    StopPreview();
                    Undo.RecordObject(_setup, "MMD 対応");
                    _setup.morphs = MmdMorphs.AutoRows(_face, _avatar);
                    EditorUtility.SetDirty(_setup);
                }
                if (GUILayout.Button(new GUIContent("MMD 対応をやめる", "アバターの中の「MMD 対応」を消します（元に戻せます）")))
                {
                    StopPreview();
                    Undo.DestroyObjectImmediate(_setup.gameObject);
                    _setup = null;
                    GUIUtility.ExitGUI();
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
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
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
            EditorGUILayout.EndScrollView();
        }

        void DrawOptions()
        {
            EditorGUI.BeginChangeCheck();
            bool body = EditorGUILayout.ToggleLeft(new GUIContent("顔メッシュをアバター直下の「Body」にする（アップロード時だけ）",
                "MMD ワールドは「Body」という名前のメッシュの表情を動かします。キメラなどで顔が別の名前のときに必要です"), _setup.faceAsBody);
            bool stop = EditorGUILayout.ToggleLeft(new GUIContent("MMD ワールドでは、顔を動かす FX（表情メニューなど）を止める",
                "止めないと、ジェスチャーの表情とワールドの表情がぶつかります"), _setup.stopFaceLayers);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_setup, "MMD 対応");
                _setup.faceAsBody = body;
                _setup.stopFaceLayers = stop;
                EditorUtility.SetDirty(_setup);
            }
            EditorGUILayout.HelpBox("ここでの設定はアップロード（と Play）のときにだけ反映されます。シーンのアバターや元のメッシュは変わりません。", MessageType.None);
        }
    }
}
#endif
