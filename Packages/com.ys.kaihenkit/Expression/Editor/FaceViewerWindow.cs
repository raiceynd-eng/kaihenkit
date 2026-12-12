// フェイスビューアー：たくさんある表情アニメーションを、アバターの顔のサムネで一覧する
// クリックでシーンの顔に当てて確認、ドラッグで表情メニュー作成などの欄へ入れられる。
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace KaihenKit.Expression
{
    public class FaceViewerWindow : EditorWindow
    {
        static readonly string[] SourceNames = { "フォルダ", "選択中", "アバターの FX" };

        GameObject _avatar;
        int _source;
        DefaultAsset _folder;
        List<AnimationClip> _clips = new List<AnimationClip>();
        readonly Dictionary<AnimationClip, Texture2D> _thumbs = new Dictionary<AnimationClip, Texture2D>();
        readonly Queue<AnimationClip> _queue = new Queue<AnimationClip>();
        string _search = "";
        bool _faceOnly = true;
        float _size = 110f;
        float _zoom = 1f;
        bool _wholeHead;
        int _bg;
        static readonly Color[] Bgs = { new Color(0.16f, 0.16f, 0.19f, 1f), new Color(0.55f, 0.55f, 0.58f, 1f), new Color(0.95f, 0.95f, 0.95f, 1f) };
        Vector2 _scroll, _detailScroll;
        AnimationClip _sel, _previewing;
        string _facePath;

        [MenuItem(KitUtil.MenuRoot + "表情改変/フェイスビューアー", priority = 32)]
        public static void Open()
        {
            var w = GetWindow<FaceViewerWindow>();
            w.titleContent = new GUIContent("フェイスビューアー");
            w.minSize = new Vector2(360, 360);
            if (w._avatar == null) w.SetAvatar(KitUtil.GuessAvatar());
        }

        void OnEnable()
        {
            _zoom = EditorPrefs.GetFloat("KaihenKit.FaceViewer.Zoom", 1f);
            _wholeHead = EditorPrefs.GetBool("KaihenKit.FaceViewer.Whole", false);
            _bg = EditorPrefs.GetInt("KaihenKit.FaceViewer.Bg", 0);
            KitPreview.EndAll += StopPreview;
        }

        void OnDisable()
        {
            KitPreview.EndAll -= StopPreview;
            StopPreview();
            ClearThumbs();
        }

        void SetAvatar(GameObject a)
        {
            StopPreview();
            _avatar = a != null ? KitUtil.FindAvatarRoot(a) ?? a : null;
            var face = _avatar != null ? KitUtil.FindFaceMesh(_avatar) : null;
            _facePath = face != null ? AnimationUtility.CalculateTransformPath(face.transform, _avatar.transform) : null;
            ClearThumbs();
        }

        void ClearThumbs()
        {
            foreach (var t in _thumbs.Values)
                if (t != null) DestroyImmediate(t);
            _thumbs.Clear();
            _queue.Clear();
        }

        // ───── 読み込み ─────
        void Load()
        {
            var list = new List<AnimationClip>();
            switch (_source)
            {
                case 0:
                    if (_folder != null)
                    {
                        string path = AssetDatabase.GetAssetPath(_folder);
                        if (AssetDatabase.IsValidFolder(path))
                            list.AddRange(AssetDatabase.FindAssets("t:AnimationClip", new[] { path })
                                .Select(g => AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(g))));
                    }
                    break;
                case 1:
                    foreach (var o in Selection.objects)
                    {
                        if (o is AnimationClip c) list.Add(c);
                        else if (o is DefaultAsset && AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(o)))
                            list.AddRange(AssetDatabase.FindAssets("t:AnimationClip", new[] { AssetDatabase.GetAssetPath(o) })
                                .Select(g => AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(g))));
                    }
                    break;
                case 2:
                    var d = _avatar != null ? _avatar.GetComponent<VRCAvatarDescriptor>() : null;
                    if (d != null)
                        foreach (var l in d.baseAnimationLayers)
                            if (l.type == VRCAvatarDescriptor.AnimLayerType.FX && l.animatorController != null)
                                list.AddRange(l.animatorController.animationClips);
                    break;
            }
            _clips = list.Where(c => c != null).Distinct().OrderBy(c => c.name, StringComparer.OrdinalIgnoreCase).ToList();
            _sel = null;
        }

        bool IsFace(AnimationClip c)
        {
            if (string.IsNullOrEmpty(_facePath)) return true;
            return AnimationUtility.GetCurveBindings(c).Any(b => FacePose.Retarget(_avatar, b).path == _facePath && b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal));
        }

        IEnumerable<AnimationClip> Shown()
        {
            var q = _clips.AsEnumerable();
            if (_faceOnly) q = q.Where(IsFace);
            if (!string.IsNullOrEmpty(_search)) q = q.Where(c => KitUtil.Search(_search, c.name));
            return q;
        }

        // ───── プレビュー ─────
        void Preview(AnimationClip clip)
        {
            if (_avatar == null || clip == null) return;
            if (!FacePose.Apply(_avatar, clip))
            {
                ShowNotification(new GUIContent("Animation ウィンドウのプレビュー中は使えません"));
                return;
            }
            _previewing = clip;
        }

        void StopPreview()
        {
            if (_previewing != null) FacePose.Stop();
            _previewing = null;
        }

        Texture2D Thumb(AnimationClip clip)
        {
            // 撮り終わったら、見ている表情（なければ元の顔）に戻る
            return FacePose.With(_avatar, clip, () => IconCapture.CaptureFace(_avatar, 160, Bgs[_bg], _zoom, _wholeHead));
        }

        void Pump()
        {
            if (_avatar == null || _queue.Count == 0 || Event.current.type != EventType.Repaint) return;
            // 1回の描画で数枚ずつ撮る
            for (int i = 0; i < 3 && _queue.Count > 0; i++)
            {
                var c = _queue.Dequeue();
                if (c == null || _thumbs.ContainsKey(c)) continue;
                try
                {
                    _thumbs[c] = Thumb(c);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[フェイスビューアー] サムネを作れませんでした: " + ex.Message);
                    _thumbs[c] = null;
                }
            }
            Repaint();
        }

        // ───── 画面 ─────
        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                var a = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
                if (EditorGUI.EndChangeCheck()) SetAvatar(a);
            }
            if (_avatar == null)
            {
                EditorGUILayout.HelpBox("顔を写すアバターを選んでください。", MessageType.Info);
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _source = GUILayout.Toolbar(_source, SourceNames, EditorStyles.miniButton, GUILayout.Width(200));
                if (_source == 0)
                {
                    EditorGUI.BeginChangeCheck();
                    _folder = (DefaultAsset)EditorGUILayout.ObjectField(_folder, typeof(DefaultAsset), false);
                    if (EditorGUI.EndChangeCheck()) Load();
                }
                else GUILayout.FlexibleSpace();
                if (GUILayout.Button(_source == 1 ? "選択中を読む" : "読み込む", EditorStyles.miniButton, GUILayout.Width(76))) Load();
            }
            if (_source == 0 && _folder == null)
                GUILayout.Label("表情アニメーションが入っているフォルダを、Project からここへドラッグしてください。", EditorStyles.wordWrappedMiniLabel);

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _search = KitUtil.SearchBox(_search);
                _faceOnly = GUILayout.Toggle(_faceOnly, new GUIContent("顔だけ", "顔のシェイプキーを動かすアニメーションだけ出します"), EditorStyles.toolbarButton, GUILayout.Width(44));
                _size = GUILayout.HorizontalSlider(_size, 64f, 200f, GUILayout.Width(70));
                if (GUILayout.Button(new GUIContent("撮り直し", "サムネを全部撮り直します"), EditorStyles.toolbarButton, GUILayout.Width(52))) ClearThumbs();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                _wholeHead = GUILayout.Toolbar(_wholeHead ? 1 : 0, new[] { "顔アップ", "頭全体" }, EditorStyles.miniButton, GUILayout.Width(120)) == 1;
                GUILayout.Label("寄り", EditorStyles.miniLabel, GUILayout.Width(26));
                _zoom = GUILayout.HorizontalSlider(_zoom, 0.6f, 1.6f, GUILayout.Width(70));
                GUILayout.Label("背景", EditorStyles.miniLabel, GUILayout.Width(26));
                _bg = GUILayout.Toolbar(_bg, new[] { "暗", "灰", "明" }, EditorStyles.miniButton, GUILayout.Width(90));
                if (EditorGUI.EndChangeCheck())
                {
                    EditorPrefs.SetFloat("KaihenKit.FaceViewer.Zoom", _zoom);
                    EditorPrefs.SetBool("KaihenKit.FaceViewer.Whole", _wholeHead);
                    EditorPrefs.SetInt("KaihenKit.FaceViewer.Bg", _bg);
                    ClearThumbs();
                }
                GUILayout.FlexibleSpace();
            }

            var shown = Shown().ToList();
            GUILayout.Label($"{shown.Count} 個　クリックでシーンの顔に当てる／ドラッグで他の欄へ入れる／ダブルクリックで Project", EditorStyles.miniLabel);

            float detailH = _sel != null ? 120f : 0f;
            var gridH = position.height - GUILayoutUtility.GetLastRect().yMax - detailH - 8f;
            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.Height(Mathf.Max(80f, gridH)));
            float cw = _size, ch = _size + 16f, gap = 4f;
            int cols = Mathf.Max(1, Mathf.FloorToInt((position.width - 20f) / (cw + gap)));
            int rows = (shown.Count + cols - 1) / cols;
            var area = GUILayoutUtility.GetRect(0, rows * (ch + gap) + gap, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Layout)
            {
                int first = Mathf.Max(0, Mathf.FloorToInt(_scroll.y / (ch + gap)));
                int last = Mathf.Min(rows, first + Mathf.CeilToInt(gridH / (ch + gap)) + 1);
                for (int r = first; r < last; r++)
                for (int c = 0; c < cols; c++)
                {
                    int i = r * cols + c;
                    if (i >= shown.Count) break;
                    DrawCell(new Rect(area.x + gap + c * (cw + gap), area.y + gap + r * (ch + gap), cw, ch), shown[i]);
                }
            }
            EditorGUILayout.EndScrollView();

            if (_sel != null) DrawDetail(detailH);
            Pump();
        }

        void DrawCell(Rect r, AnimationClip clip)
        {
            var img = new Rect(r.x, r.y, r.width, r.width);
            EditorGUI.DrawRect(img, new Color(0, 0, 0, 0.2f));
            if (_thumbs.TryGetValue(clip, out var tex))
            {
                if (tex != null) GUI.DrawTexture(img, tex, ScaleMode.ScaleToFit);
                else GUI.Label(img, "撮れません", EditorStyles.centeredGreyMiniLabel);
            }
            else
            {
                if (!_queue.Contains(clip)) _queue.Enqueue(clip);
                GUI.Label(img, "…", EditorStyles.centeredGreyMiniLabel);
            }
            if (_sel == clip) DrawFrame(img, new Color(0.3f, 0.65f, 1f), 3f);
            else if (_previewing == clip) DrawFrame(img, new Color(1f, 0.8f, 0.3f), 2f);
            GUI.Label(new Rect(r.x, r.y + r.width, r.width, 16f), clip.name, EditorStyles.miniLabel);

            var e = Event.current;
            if (!r.Contains(e.mousePosition)) return;
            if (e.type == EventType.MouseDown && e.button == 0)
            {
                if (e.clickCount == 2)
                {
                    EditorGUIUtility.PingObject(clip);
                    Selection.activeObject = clip;
                }
                else
                {
                    _sel = clip;
                    Preview(clip);
                    DragAndDrop.PrepareStartDrag();
                    DragAndDrop.objectReferences = new UnityEngine.Object[] { clip };
                    DragAndDrop.paths = new[] { AssetDatabase.GetAssetPath(clip) };
                }
                e.Use();
                Repaint();
            }
            else if (e.type == EventType.MouseDrag && e.button == 0 && _sel == clip)
            {
                DragAndDrop.StartDrag(clip.name);
                e.Use();
            }
        }

        static void DrawFrame(Rect r, Color c, float w)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, w), c);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - w, r.width, w), c);
            EditorGUI.DrawRect(new Rect(r.x, r.y, w, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax - w, r.y, w, r.height), c);
        }

        void DrawDetail(float h)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Height(h)))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(_sel.name, EditorStyles.boldLabel);
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("顔を戻す", EditorStyles.miniButton)) StopPreview();
                    if (GUILayout.Button(new GUIContent("表情作成で直す", "この表情のシェイプキーを表情作成に読み込んで、調整・別名保存できます"), EditorStyles.miniButton))
                    {
                        var clip = _sel;
                        StopPreview();
                        ExpressionWorkbench.OpenWith(_avatar, clip);
                    }
                    if (GUILayout.Button("Project で選択", EditorStyles.miniButton))
                    {
                        Selection.activeObject = _sel;
                        EditorGUIUtility.PingObject(_sel);
                    }
                }
                // 動かしているシェイプキー（0 以外を大きい順）
                var keys = AnimationUtility.GetCurveBindings(_sel)
                    .Where(b => b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
                    .Select(b => (name: b.propertyName.Substring(11), v: AnimationUtility.GetEditorCurve(_sel, b)?.Evaluate(0f) ?? 0f))
                    .Where(x => Mathf.Abs(x.v) > 0.01f).OrderByDescending(x => x.v).ToList();
                _detailScroll = EditorGUILayout.BeginScrollView(_detailScroll);
                GUILayout.Label(keys.Count == 0 ? "（0 以外のシェイプキーはありません）" : string.Join("　", keys.Select(k => k.name + " " + k.v.ToString("0"))),
                    EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.EndScrollView();
            }
        }
    }
}
#endif
