// 表情メニュー作成：まばたきのタブ
// 表情ごとに「まばたきでどこまで閉じるか」の上限を決める。目を細める表情でまばたきが足されて目が潰れるのを防ぐ
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.FaceAnim
{
    public partial class FaceAnimWindow
    {
        static readonly GUIContent[] BlinkModes =
        {
            new GUIContent("VRChat のまま", "まばたきは VRChat 標準のまま。表情によっては目が潰れることがあります"),
            new GUIContent("目が動く表情で止める", "目のシェイプキーを動かす表情のあいだは、まばたきと目線を止めます"),
            new GUIContent("表情ごとに上限（おすすめ）", "表情ごとに、まばたきで閉じる量の上限を決めます。目線はそのまま動きます"),
        };

        const int ThumbSize = 72;
        bool _previewBlink;
        bool _showOtherFaces;
        readonly Dictionary<AnimationClip, (Texture2D tex, int cap)> _blinkThumbs = new Dictionary<AnimationClip, (Texture2D, int)>();
        readonly List<AnimationClip> _blinkQueue = new List<AnimationClip>();
        static readonly Color ThumbBg = new Color(0.16f, 0.16f, 0.19f, 1f);

        readonly Dictionary<AnimationClip, float> _closure = new Dictionary<AnimationClip, float>();
        // Wider-eye keys put to 0 at the closed moment (the same list the upload uses)
        List<string> _cut = new List<string>();
        string _cutSig;

        void UpdateCut(SkinnedMeshRenderer mesh, string shape)
        {
            var cut = FaceAnimBuilder.BlinkCutKeys(_setup, _avatar, mesh, shape);
            string sig = string.Join("|", cut);
            if (sig == _cutSig) return;
            _cutSig = sig;
            _cut = cut;
            ClearBlinkThumbs();
            RefreshBlinkPreview();
        }

        /// <summary>この表情で元から閉じている分（0〜1。まばたきのキー以外で閉じている分も含む）</summary>
        float Closed(AnimationClip clip, SkinnedMeshRenderer mesh, string shape)
        {
            if (!_closure.TryGetValue(clip, out var c))
                _closure[clip] = c = FaceAnimBuilder.EyeClosure(_avatar, clip, mesh, shape, _cut);
            return Mathf.Max(BaseClosed(clip, mesh, shape), c);
        }

        // 画面を開いたときの、まばたきの設定（「開いたときに戻す」用）
        KaihenFaceSetup _snapFor;
        int _snapMode;
        string _snapShape;
        List<KaihenFaceSetup.BlinkLimit> _snapLimits;

        void TakeBlinkSnapshot(KaihenFaceSetup s)
        {
            if (_snapFor == s) return;
            _snapFor = s;
            _snapMode = s.blinkMode;
            _snapShape = s.blinkShape;
            _snapLimits = s.blinkLimits.Where(x => x != null).Select(CloneLimit).ToList();
        }

        bool BlinkChangedSinceOpen(KaihenFaceSetup s)
        {
            if (_snapFor != s) return false;
            if (s.blinkMode != _snapMode || s.blinkShape != _snapShape) return true;
            var cur = s.blinkLimits.Where(x => x != null).ToList();
            if (cur.Count != _snapLimits.Count) return true;
            return cur.Any(c => !_snapLimits.Any(o => o.clip == c.clip && Mathf.Approximately(o.max, c.max) && o.off == c.off &&
                                                     o.useKey == c.useKey && Mathf.Approximately(o.key, c.key)));
        }

        static KaihenFaceSetup.BlinkLimit CloneLimit(KaihenFaceSetup.BlinkLimit x) =>
            new KaihenFaceSetup.BlinkLimit { clip = x.clip, max = x.max, off = x.off, useKey = x.useKey, key = x.key };

        void RestoreBlinkSnapshot(KaihenFaceSetup s)
        {
            Undo.RecordObject(s, "まばたきを開いたときに戻す");
            s.blinkMode = _snapMode;
            s.blinkShape = _snapShape;
            s.blinkLimits = _snapLimits.Select(CloneLimit).ToList();
            EditorUtility.SetDirty(s);
            ClearBlinkThumbs();
            RefreshBlinkPreview();
        }

        void ClearBlinkThumbs()
        {
            _closure.Clear();
            foreach (var t in _blinkThumbs.Values)
                if (t.tex != null) DestroyImmediate(t.tex);
            _blinkThumbs.Clear();
            _blinkQueue.Clear();
        }

        // ───── 画面 ─────
        void DrawBlink()
        {
            var s = _setup;
            TakeBlinkSnapshot(s);
            GUILayout.Space(4);
            EditorGUI.BeginChangeCheck();
            int mode = GUILayout.Toolbar(s.blinkMode, BlinkModes, GUILayout.Height(30));
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(s, "まばたき");
                s.blinkMode = mode;
                EditorUtility.SetDirty(s);
            }

            if (s.blinkMode == 0)
            {
                EditorGUILayout.HelpBox("まばたきは VRChat 標準のままです。\n目を細める表情などでまばたきが足されて、目が潰れることがあります。", MessageType.None);
                return;
            }
            if (s.blinkMode == 1)
            {
                EditorGUILayout.HelpBox("目のシェイプキーを動かす表情のあいだだけ、まばたきと目線を止めます。\n" +
                                        "潰れはしませんが、その表情のあいだは一切まばたきしません。「表情ごとに上限を決める」の方が自然です。", MessageType.None);
                return;
            }

            // ── まばたきのシェイプキー ──
            var mesh = FaceAnimBuilder.BlinkMesh(_avatar);
            string shape = FaceAnimBuilder.BlinkShapeName(s, _avatar);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("① まばたきのシェイプキー", EditorStyles.boldLabel);
                if (mesh == null || mesh.sharedMesh == null)
                {
                    EditorGUILayout.HelpBox("顔のメッシュが見つかりません。", MessageType.Warning);
                    return;
                }
                var names = Enumerable.Range(0, mesh.sharedMesh.blendShapeCount).Select(mesh.sharedMesh.GetBlendShapeName).ToList();
                string auto = FaceAnimBuilder.DetectBlinkShape(_avatar);
                var options = new List<string> { "自動" + (auto != null ? "（" + auto + "）" : "（見つかりません）") };
                options.AddRange(names);
                int cur = string.IsNullOrEmpty(s.blinkShape) ? 0 : Mathf.Max(0, names.IndexOf(s.blinkShape) + 1);
                EditorGUI.BeginChangeCheck();
                int sel = EditorGUILayout.Popup(mesh.name, cur, options.ToArray());
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(s, "まばたき");
                    s.blinkShape = sel == 0 ? "" : names[sel - 1];
                    EditorUtility.SetDirty(s);
                    ClearBlinkThumbs();
                    RefreshBlinkPreview();
                }
                if (string.IsNullOrEmpty(shape) || mesh.sharedMesh.GetBlendShapeIndex(shape) < 0)
                {
                    EditorGUILayout.HelpBox("まばたきのシェイプキーを選んでください（両目を閉じるキー）。", MessageType.Warning);
                    return;
                }
                GUILayout.Label("アップロードのときだけ VRChat 標準のまばたきを切って、こちらのまばたきを使います（アバター本体は変えません）。目線はそのまま動きます。" +
                          (s.mmdOff ? "\nMMD ワールドでは、まばたきもダンス側に任せます（⚙ 設定で変えられます）。" : ""),
                    EditorStyles.wordWrappedMiniLabel);
            }

            UpdateCut(mesh, shape);
            DrawCutKeys(s, mesh, shape);

            // ── 表情ごとの上限 ──
            var uses = ClipUses(s);
            var clips = uses.Keys.ToList();
            if (clips.Count == 0)
            {
                EditorGUILayout.HelpBox("まだ表情が入っていません。「✋ ジェスチャー」や「📋 メニューで選ぶ表情」で入れてください。", MessageType.Info);
                return;
            }
            var eyeFaces = clips.Where(c => FaceAnimBuilder.MovesEyes(_avatar, c) || Closed(c, mesh, shape) > 0.05f).ToList();
            var others = clips.Except(eyeFaces).ToList();

            GUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("③ 表情ごとに、まばたきで閉じる量を決める", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!BlinkChangedSinceOpen(s)))
                    if (GUILayout.Button(new GUIContent("開いたときに戻す", "この画面を開いてから変えたまばたきの設定を、全部開いたときの状態に戻します"), EditorStyles.miniButton, GUILayout.Width(110)) &&
                        EditorUtility.DisplayDialog("まばたき", "この画面を開いてから変えたまばたきの設定を、開いたときの状態に戻しますか？", "戻す", "やめる"))
                        RestoreBlinkSnapshot(s);
            }
            EditorGUILayout.HelpBox($"バーは、その表情でまばたきしたときに「{shape}」を 0〜100 のどこまで入れるかです（0 = 開いたまま、100 = いっぱいまで閉じる）。\n" +
                                    "バーを動かすと、シーンの顔がその場で変わります。見ながら、ちょうど閉じた所に合わせてください。\n" +
                                    "最初は自動です（表情で元から閉じている分を引いて、目が潰れないようにしています）。左の顔は、バーを離すと撮り直します。", MessageType.None);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("🔍 シーンのカメラを顔に寄せる", "シーンのカメラを、このアバターの顔の正面に動かします"), GUILayout.Width(200), GUILayout.Height(22)))
                    FrameFace(_avatar);
                using (new EditorGUI.DisabledScope(!_previewBlink))
                    if (GUILayout.Button(new GUIContent("■ シーンの顔を元に戻す", "見ている表情をやめて、元の顔に戻します"), GUILayout.Width(160), GUILayout.Height(22)))
                        StopPreview();
                GUILayout.FlexibleSpace();
            }

            GUILayout.Label($"目が動く表情（{eyeFaces.Count}）　… ここを合わせるのがおすすめ", EditorStyles.miniBoldLabel);
            if (eyeFaces.Count == 0) GUILayout.Label("　目のシェイプキーを動かす表情はありません", EditorStyles.miniLabel);
            foreach (var c in eyeFaces) BlinkRow(s, c, uses[c], mesh, shape);

            GUILayout.Space(4);
            _showOtherFaces = EditorGUILayout.Foldout(_showOtherFaces, $"そのほかの表情（{others.Count}）　… ふつうはそのままで大丈夫", true);
            if (_showOtherFaces)
                foreach (var c in others) BlinkRow(s, c, uses[c], mesh, shape);

            PumpBlinkThumbs(mesh, shape);
        }

        void BlinkRow(KaihenFaceSetup s, AnimationClip clip, List<string> where, SkinnedMeshRenderer mesh, string shape)
        {
            bool on = s.BlinkOn(clip);
            int baseKey = Mathf.RoundToInt(BaseClosed(clip, mesh, shape) * 100);
            int closedPct = Mathf.RoundToInt(Closed(clip, mesh, shape) * 100);
            int keyNow = Mathf.RoundToInt(KeyAt(clip, mesh, shape));
            bool auto = IsAutoBlink(s, clip);
            bool viewing = _previewing == clip && _previewBlink;
            var bg = GUI.backgroundColor;
            if (viewing) GUI.backgroundColor = new Color(0.55f, 0.85f, 1f);
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox, GUILayout.Height(ThumbSize + 6)))
            {
                GUI.backgroundColor = bg;
                // 顔（その表情でまばたきしたとき）
                var rect = GUILayoutUtility.GetRect(ThumbSize, ThumbSize, GUILayout.Width(ThumbSize), GUILayout.Height(ThumbSize));
                if (_blinkThumbs.TryGetValue(clip, out var th) && th.tex != null)
                {
                    GUI.DrawTexture(rect, th.tex, ScaleMode.ScaleToFit);
                    if (th.cap != keyNow && GUIUtility.hotControl == 0 && !_blinkQueue.Contains(clip)) _blinkQueue.Add(clip);
                }
                else
                {
                    EditorGUI.DrawRect(rect, ThumbBg);
                    GUI.Label(rect, "…", new GUIStyle(EditorStyles.centeredGreyMiniLabel) { alignment = TextAnchor.MiddleCenter });
                    if (!_blinkQueue.Contains(clip)) _blinkQueue.Add(clip);
                }

                using (new EditorGUILayout.VerticalScope())
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUI.BeginChangeCheck();
                        bool nOn = EditorGUILayout.ToggleLeft(new GUIContent("まばたきする", "外すと、この表情のあいだはまばたきしません"), on, GUILayout.Width(92));
                        if (EditorGUI.EndChangeCheck()) SetBlinkOn(s, clip, nOn);
                        GUILayout.Label(clip.name, EditorStyles.boldLabel);
                        GUILayout.FlexibleSpace();
                        if (viewing) GUI.backgroundColor = new Color(0.55f, 0.85f, 1f);
                        if (GUILayout.Button(new GUIContent(viewing ? "■ 見るのをやめる" : "👀 シーンで見る",
                                    viewing ? "シーンの顔を元に戻します" : "この表情でまばたきして閉じたときの顔を、シーンで見ます"),
                                EditorStyles.miniButton, GUILayout.Width(100)))
                        {
                            if (viewing) StopPreview();
                            else PreviewBlink(clip);
                        }
                        GUI.backgroundColor = bg;
                    }
                    GUILayout.Label(string.Join("　", where), EditorStyles.miniLabel);
                    if (!on)
                    {
                        GUILayout.Label("この表情のあいだは、まばたきしません", EditorStyles.miniLabel);
                        return;
                    }
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(new GUIContent("閉じたとき", $"まばたきで目を閉じたときの「{shape}」の値"), GUILayout.Width(58));
                        EditorGUI.BeginChangeCheck();
                        int nv = EditorGUILayout.IntSlider(keyNow, 0, 100);
                        if (EditorGUI.EndChangeCheck())
                        {
                            SetBlinkKey(s, clip, Mathf.Max(nv, baseKey));
                            // Show it on the scene face while the bar moves
                            if (!(_previewing == clip && _previewBlink)) PreviewBlink(clip);
                        }
                        if (auto) GUILayout.Label("自動", EditorStyles.centeredGreyMiniLabel, GUILayout.Width(64));
                        else if (GUILayout.Button(new GUIContent("↺ 自動", "自動の値に戻します"), EditorStyles.miniButton, GUILayout.Width(64))) SetBlinkAuto(s, clip);
                    }
                    string note;
                    if (closedPct >= 95 && auto) note = "目を閉じている表情なので、まばたきしません（自動）";
                    else if (keyNow <= baseKey) note = baseKey > 0 ? $"まばたきしません（この表情で元から {baseKey} 入っています）" : "まばたきしません";
                    else if (auto && closedPct > baseKey + 3) note = $"この表情で元から目が {closedPct}% 閉じているので、自動では {keyNow} までにしています";
                    else if (baseKey > 3) note = $"この表情で元から {baseKey} 入っています。まばたきで {keyNow} まで閉じます";
                    else note = null;
                    if (note != null) GUILayout.Label(note, EditorStyles.miniLabel);
                }
            }
        }

        /// <summary>Keys that open the eyes wider (eye enlarge...): they go to 0 at the closed moment, so the blink closes all the way</summary>
        void DrawCutKeys(KaihenFaceSetup s, SkinnedMeshRenderer mesh, string shape)
        {
            var found = FaceAnimBuilder.FoundCutKeys(s, _avatar, mesh, shape);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("② まばたきで閉じる瞬間だけ 0 にするキー（目を大きくするキーなど）", EditorStyles.boldLabel);
                GUILayout.Label("目を大きくするキーなどが入っていると、まばたきしても閉じきらずに半目になります。" +
                                "ここのキーは、目を閉じる瞬間だけ 0 にします（ふだんの顔は変わりません）。", EditorStyles.wordWrappedMiniLabel);
                EditorGUI.BeginChangeCheck();
                bool use = EditorGUILayout.ToggleLeft("使う（おすすめ）", s.blinkCutOpen);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(s, "まばたき");
                    s.blinkCutOpen = use;
                    EditorUtility.SetDirty(s);
                }
                if (!s.blinkCutOpen) return;

                foreach (var n in found)
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(16);
                        bool on = !s.blinkCutSkip.Contains(n);
                        EditorGUI.BeginChangeCheck();
                        on = EditorGUILayout.ToggleLeft(n, on, GUILayout.MinWidth(120));
                        if (EditorGUI.EndChangeCheck())
                        {
                            Undo.RecordObject(s, "まばたき");
                            if (on) s.blinkCutSkip.Remove(n);
                            else
                            {
                                if (!s.blinkCutSkip.Contains(n)) s.blinkCutSkip.Add(n);
                                s.blinkCutAdd.Remove(n);
                            }
                            EditorUtility.SetDirty(s);
                        }
                        float w = FacePose.OriginalWeight(mesh, mesh.sharedMesh.GetBlendShapeIndex(n));
                        GUILayout.Label(Mathf.Abs(w) >= 0.5f ? $"自動で見つけた（いつもの顔で {w:0}）" : "自動で見つけた（表情で使っている）", EditorStyles.miniLabel);
                        GUILayout.FlexibleSpace();
                    }
                string remove = null;
                foreach (var n in s.blinkCutAdd)
                {
                    if (string.IsNullOrEmpty(n) || found.Contains(n) || mesh.sharedMesh.GetBlendShapeIndex(n) < 0) continue;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(16);
                        GUILayout.Label("✔ " + n, GUILayout.MinWidth(120));
                        GUILayout.Label("手で足した", EditorStyles.miniLabel);
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button(new GUIContent("×", "外す"), EditorStyles.miniButton, GUILayout.Width(22))) remove = n;
                    }
                }
                if (remove != null)
                {
                    Undo.RecordObject(s, "まばたき");
                    s.blinkCutAdd.Remove(remove);
                    EditorUtility.SetDirty(s);
                }
                if (found.Count == 0 && !s.blinkCutAdd.Any(n => !string.IsNullOrEmpty(n)))
                    GUILayout.Label("目を大きくするキーは見つかりませんでした。それでも半目になるときは、下で目を大きくしているキーを選んでください。", EditorStyles.wordWrappedMiniLabel);

                var cand = Enumerable.Range(0, mesh.sharedMesh.blendShapeCount).Select(mesh.sharedMesh.GetBlendShapeName)
                    .Where(n => n != shape && !found.Contains(n) && !s.blinkCutAdd.Contains(n)).ToList();
                int pick = EditorGUILayout.Popup("＋ キーを足す", 0, new[] { "（選ぶ）" }.Concat(cand).ToArray());
                if (pick > 0)
                {
                    Undo.RecordObject(s, "まばたき");
                    s.blinkCutAdd.Add(cand[pick - 1]);
                    s.blinkCutSkip.Remove(cand[pick - 1]);
                    EditorUtility.SetDirty(s);
                }
            }
        }

        static bool IsAutoBlink(KaihenFaceSetup s, AnimationClip clip)
        {
            var e = s.blinkLimits.FirstOrDefault(x => x != null && x.clip == clip);
            return e == null || (!e.useKey && Mathf.Abs(e.max - 1f) < 1e-4f);
        }

        void SetBlinkOn(KaihenFaceSetup s, AnimationClip clip, bool on)
        {
            Undo.RecordObject(s, "まばたき");
            var e = s.blinkLimits.FirstOrDefault(x => x != null && x.clip == clip);
            if (e == null) s.blinkLimits.Add(e = new KaihenFaceSetup.BlinkLimit { clip = clip });
            e.off = !on;
            if (!e.off && !e.useKey && Mathf.Abs(e.max - 1f) < 1e-4f) s.blinkLimits.Remove(e);
            EditorUtility.SetDirty(s);
            if (_previewing == clip && _previewBlink) RefreshBlinkPreview();
        }

        /// <summary>Sets the blink key's value with the eyes closed in this expression (0-100)</summary>
        void SetBlinkKey(KaihenFaceSetup s, AnimationClip clip, float v)
        {
            Undo.RecordObject(s, "まばたきで閉じる量");
            var e = s.blinkLimits.FirstOrDefault(x => x != null && x.clip == clip);
            if (e == null) s.blinkLimits.Add(e = new KaihenFaceSetup.BlinkLimit { clip = clip });
            e.useKey = true;
            e.key = Mathf.Clamp(v, 0f, 100f);
            EditorUtility.SetDirty(s);
            if (_previewing == clip && _previewBlink) RefreshBlinkPreview();
        }

        void SetBlinkAuto(KaihenFaceSetup s, AnimationClip clip)
        {
            var e = s.blinkLimits.FirstOrDefault(x => x != null && x.clip == clip);
            if (e == null) return;
            Undo.RecordObject(s, "まばたきを自動に戻す");
            if (e.off)
            {
                e.useKey = false;
                e.max = 1f;
            }
            else s.blinkLimits.Remove(e);
            EditorUtility.SetDirty(s);
            if (_previewing == clip && _previewBlink) RefreshBlinkPreview();
        }

        /// <summary>The blink key's value (0-100) with the eyes closed in this expression: the same as what the upload makes</summary>
        float KeyAt(AnimationClip clip, SkinnedMeshRenderer mesh, string shape)
        {
            float b = BaseClosed(clip, mesh, shape);
            if (!_setup.BlinkOn(clip)) return b * 100f;
            if (_setup.BlinkKey(clip, out var k)) return Mathf.Max(b * 100f, k);
            // automatic (or an older limit): the part the expression already closes is left out
            return (b + Mathf.Max(0f, _setup.BlinkMax(clip) - Closed(clip, mesh, shape))) * 100f;
        }

        /// <summary>Moves the scene camera to the front of the avatar's face</summary>
        static void FrameFace(GameObject avatar)
        {
            var sv = SceneView.lastActiveSceneView;
            var anim = avatar != null ? avatar.GetComponent<Animator>() : null;
            if (sv == null || anim == null || !anim.isHuman) return;
            var head = anim.GetBoneTransform(HumanBodyBones.Head);
            if (head == null) return;
            var up = avatar.transform.up;
            var eyeL = anim.GetBoneTransform(HumanBodyBones.LeftEye);
            var eyeR = anim.GetBoneTransform(HumanBodyBones.RightEye);
            Vector3 center;
            float size;
            if (eyeL != null && eyeR != null && Vector3.Distance(eyeL.position, eyeR.position) > 0.005f)
            {
                float d = Vector3.Distance(eyeL.position, eyeR.position);
                center = (eyeL.position + eyeR.position) * 0.5f - up * d * 0.3f;
                size = d * 2.2f;
            }
            else
            {
                center = head.position + up * 0.07f;
                size = 0.14f;
            }
            sv.LookAt(center, Quaternion.LookRotation(-avatar.transform.forward, up), size);
            sv.Repaint();
        }

        /// <summary>その表情で元から閉じている分（0〜1）</summary>
        float BaseClosed(AnimationClip clip, SkinnedMeshRenderer mesh, string shape)
        {
            string path = AnimationUtility.CalculateTransformPath(mesh.transform, _avatar.transform);
            var b = EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), "blendShape." + shape);
            var curve = AnimationUtility.GetEditorCurve(clip, b);
            if (curve != null) return Mathf.Clamp01(curve.Evaluate(0f) / 100f);
            // プレビュー中はシーンの値がまばたきを閉じた値になっているので、元の顔の値を使う
            int i = mesh.sharedMesh.GetBlendShapeIndex(shape);
            return i >= 0 ? Mathf.Clamp01(FacePose.OriginalWeight(mesh, i) / 100f) : 0f;
        }

        List<(SkinnedMeshRenderer, string, float)> ClosedExtra(AnimationClip clip, SkinnedMeshRenderer mesh, string shape)
        {
            // the same as what the upload makes: the blink key, and the wider-eye keys at 0 when the expression blinks
            float key = KeyAt(clip, mesh, shape);
            var r = new List<(SkinnedMeshRenderer, string, float)> { (mesh, shape, key) };
            if (key > BaseClosed(clip, mesh, shape) * 100f + 0.5f)
                foreach (var n in _cut) r.Add((mesh, n, 0f));
            return r;
        }

        void PreviewBlink(AnimationClip clip)
        {
            var mesh = FaceAnimBuilder.BlinkMesh(_avatar);
            var shape = FaceAnimBuilder.BlinkShapeName(_setup, _avatar);
            if (mesh == null || string.IsNullOrEmpty(shape)) return;
            if (!FacePose.Apply(_avatar, clip, ClosedExtra(clip, mesh, shape)))
            {
                ShowNotification(new GUIContent("Animation ウィンドウのプレビュー中は使えません"));
                return;
            }
            _previewing = clip;
            _previewBlink = true;
            _previewLip = -1;
        }

        void RefreshBlinkPreview()
        {
            if (_previewing != null && _previewBlink) PreviewBlink(_previewing);
        }

        void PumpBlinkThumbs(SkinnedMeshRenderer mesh, string shape)
        {
            if (_blinkQueue.Count == 0 || GUIUtility.hotControl != 0) return;
            if (Event.current.type != EventType.Repaint)
            {
                Repaint();
                return;
            }
            // 1回の描画で2枚ずつ（シーンの顔は撮り終わったら元に戻る）
            for (int i = 0; i < 2 && _blinkQueue.Count > 0; i++)
            {
                var clip = _blinkQueue[0];
                _blinkQueue.RemoveAt(0);
                if (clip == null) continue;
                int cap = Mathf.RoundToInt(KeyAt(clip, mesh, shape));
                var tex = FacePose.With(_avatar, clip, ClosedExtra(clip, mesh, shape), () => IconCapture.CaptureFace(_avatar, ThumbSize * 2, ThumbBg));
                if (_blinkThumbs.TryGetValue(clip, out var old) && old.tex != null) DestroyImmediate(old.tex);
                _blinkThumbs[clip] = (tex, cap);
            }
            Repaint();
        }

        /// <summary>表情ごとに、どこで使っているか（「通常 Fist（右）」「メニュー: 照れ」など）</summary>
        static Dictionary<AnimationClip, List<string>> ClipUses(KaihenFaceSetup s)
        {
            var d = new Dictionary<AnimationClip, List<string>>();
            void Add(AnimationClip c, string label)
            {
                if (c == null) return;
                if (!d.TryGetValue(c, out var l)) d[c] = l = new List<string>();
                if (!l.Contains(label)) l.Add(label);
            }
            bool multi = s.patterns.Count > 1;
            foreach (var p in s.patterns)
            {
                string pre = multi ? p.name + " " : "";
                Add(p.idle, pre + "いつもの顔");
                for (int g = 1; g <= 7; g++)
                {
                    Add(p.right[g], pre + FaceAnimBuilder.GestureShort[g] + (s.separateHands ? "（右）" : ""));
                    if (s.separateHands) Add(p.left[g], pre + FaceAnimBuilder.GestureShort[g] + "（左）");
                }
                foreach (var c in p.combos)
                    if (c.left >= 1 && c.left <= 7 && c.right >= 1 && c.right <= 7)
                        Add(c.clip, pre + "両手 " + FaceAnimBuilder.GestureShort[c.left] + "+" + FaceAnimBuilder.GestureShort[c.right]);
            }
            foreach (var m in s.menuFaces) Add(m.clip, "メニュー: " + m.name);
            return d;
        }
    }
}
#endif
