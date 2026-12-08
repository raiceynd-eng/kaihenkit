// 表情メニュー作成：口パクのタブ
// それぞれの表情で「あ・い・う・え・お」を話したときの顔をサムネで並べて、口の崩れをアップロード前に見つける
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;

namespace KaihenKit.FaceAnim
{
    public partial class FaceAnimWindow
    {
        // Viseme slots in VRCAvatarDescriptor.VisemeBlendShapes: aa=10, E=11, ih=12, oh=13, ou=14
        static readonly int[] LipVowels = { 10, 12, 14, 11, 13 };
        static readonly string[] LipLabels = { "あ", "い", "う", "え", "お" };
        const int LipThumb = 64;

        int _previewLip = -1;
        bool _showMouthStopped;
        readonly Dictionary<(AnimationClip, int), Texture2D> _lipThumbs = new Dictionary<(AnimationClip, int), Texture2D>();
        readonly List<(AnimationClip clip, int vowel)> _lipQueue = new List<(AnimationClip, int)>();
        readonly Dictionary<AnimationClip, bool> _movesMouth = new Dictionary<AnimationClip, bool>();

        void ClearLipThumbs()
        {
            foreach (var t in _lipThumbs.Values)
                if (t != null) DestroyImmediate(t);
            _lipThumbs.Clear();
            _lipQueue.Clear();
            _movesMouth.Clear();
        }

        bool MouthMoved(AnimationClip clip)
        {
            if (!_movesMouth.TryGetValue(clip, out var m))
                _movesMouth[clip] = m = FaceAnimBuilder.MovesMouth(_avatar, clip);
            return m;
        }

        /// <summary>Lip sync shape keys as VRChat sets them while saying one vowel (that one 100, the other visemes 0)</summary>
        List<(SkinnedMeshRenderer, string, float)> LipExtra(VRCAvatarDescriptor d, int vowel)
        {
            var list = new List<(SkinnedMeshRenderer, string, float)>();
            var mesh = d.VisemeSkinnedMesh;
            var names = d.VisemeBlendShapes;
            if (mesh == null || names == null) return list;
            string on = vowel < names.Length ? names[vowel] : null;
            foreach (var n in names.Where(n => !string.IsNullOrEmpty(n)).Distinct())
                list.Add((mesh, n, n == on ? 100f : 0f));
            return list;
        }

        // ───── 画面 ─────
        void DrawLip()
        {
            var s = _setup;
            var d = _avatar.GetComponent<VRCAvatarDescriptor>();
            GUILayout.Space(4);
            if (d == null || d.lipSync != VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShape || d.VisemeSkinnedMesh == null ||
                d.VisemeBlendShapes == null || d.VisemeBlendShapes.Length < 15)
            {
                EditorGUILayout.HelpBox("アバターの口パクが「シェイプキー（Viseme Blend Shape）」になっていないので、確認できません。\n" +
                                        "VRC Avatar Descriptor の Lip Sync を確認してください。", MessageType.Warning);
                return;
            }

            var uses = ClipUses(s);
            var clips = uses.Keys.ToList();
            if (clips.Count == 0)
            {
                EditorGUILayout.HelpBox("まだ表情が入っていません。「✋ ジェスチャー」や「📋 メニューで選ぶ表情」で入れてください。", MessageType.Info);
                return;
            }

            // ① 自動の決め方
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("① 口パクを止める表情の決め方", EditorStyles.boldLabel);
                EditorGUI.BeginChangeCheck();
                bool sm = EditorGUILayout.ToggleLeft(new GUIContent("口の形を変える表情は、口パクを止める（自動）", "口の形を変える表情のときだけ、しゃべったときの口パクを止めて、口の形が崩れないようにします"), s.stopMouth);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(s, "口パク");
                    s.stopMouth = sm;
                    EditorUtility.SetDirty(s);
                }
                GUILayout.Label("下の一覧で、表情ごとに「口パクする」を付け外しすると、そちらが優先されます。", EditorStyles.wordWrappedMiniLabel);
            }

            var mouthFaces = clips.Where(MouthMoved).ToList();
            var others = clips.Except(mouthFaces).ToList();

            GUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("② 表情ごとに、口パクするかを決める", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(s.lipSettings.Count == 0))
                    if (GUILayout.Button(new GUIContent("全部自動に戻す", "表情ごとに決めた物を消して、①の決め方に戻します"), EditorStyles.miniButton, GUILayout.Width(96)))
                    {
                        Undo.RecordObject(s, "口パク");
                        s.lipSettings.Clear();
                        EditorUtility.SetDirty(s);
                    }
                if (GUILayout.Button(new GUIContent("撮り直す", "表情やシェイプキーを直したあとに押してください"), EditorStyles.miniButton, GUILayout.Width(70)))
                    ClearLipThumbs();
            }
            EditorGUILayout.HelpBox("顔は、その表情で「あ・い・う・え・お」としゃべったときの顔です。口が裂けたり、歯や舌が突き抜けたりしていたら、「口パクする」を外してください。\n" +
                                    "顔を押すと、シーンの顔でも確認できます（もう一度押すと元に戻ります）。", MessageType.None);

            GUILayout.Label($"口の形を変える表情（{mouthFaces.Count}）　… ここを確認するのがおすすめ", EditorStyles.miniBoldLabel);
            if (mouthFaces.Count == 0) GUILayout.Label("　口のシェイプキーを動かす表情はありません", EditorStyles.miniLabel);
            foreach (var c in mouthFaces) LipRow(s, c, uses[c], d);

            GUILayout.Space(4);
            _showMouthStopped = EditorGUILayout.Foldout(_showMouthStopped, $"そのほかの表情（{others.Count}）　… ふつうはそのままで大丈夫", true);
            if (_showMouthStopped)
                foreach (var c in others) LipRow(s, c, uses[c], d);

            PumpLipThumbs(d);
        }

        void LipRow(KaihenFaceSetup s, AnimationClip clip, List<string> where, VRCAvatarDescriptor d)
        {
            bool moves = MouthMoved(clip);
            bool? ov = s.LipStop(clip);
            bool talk = !s.StopsMouth(clip, moves);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    bool nTalk = EditorGUILayout.ToggleLeft(new GUIContent("口パクする", "外すと、この表情のあいだはしゃべっても口が動きません（表情の口の形のまま）"), talk, GUILayout.Width(80));
                    if (EditorGUI.EndChangeCheck()) SetLip(s, clip, !nTalk, moves);
                    GUILayout.Label(clip.name, EditorStyles.boldLabel);
                    GUILayout.FlexibleSpace();
                    if (ov.HasValue)
                    {
                        GUILayout.Label("手で設定", EditorStyles.miniLabel);
                        if (GUILayout.Button(new GUIContent("↺", "自動に戻す"), EditorStyles.miniButton, GUILayout.Width(22))) SetLip(s, clip, null, moves);
                    }
                    else GUILayout.Label("自動", EditorStyles.miniLabel);
                }
                GUILayout.Label(string.Join("　", where), EditorStyles.miniLabel);
                if (!talk)
                {
                    GUILayout.Label("この表情のあいだは口パクしません（しゃべっても口の形はそのまま）", EditorStyles.miniLabel);
                    return;
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int i = 0; i < LipVowels.Length; i++)
                    {
                        using (new EditorGUILayout.VerticalScope(GUILayout.Width(LipThumb)))
                        {
                            var rect = GUILayoutUtility.GetRect(LipThumb, LipThumb, GUILayout.Width(LipThumb), GUILayout.Height(LipThumb));
                            bool viewing = _previewing == clip && _previewLip == LipVowels[i];
                            if (_lipThumbs.TryGetValue((clip, LipVowels[i]), out var tex) && tex != null)
                                GUI.DrawTexture(rect, tex, ScaleMode.ScaleToFit);
                            else
                            {
                                EditorGUI.DrawRect(rect, ThumbBg);
                                GUI.Label(rect, "…", new GUIStyle(EditorStyles.centeredGreyMiniLabel) { alignment = TextAnchor.MiddleCenter });
                                if (!_lipQueue.Contains((clip, LipVowels[i]))) _lipQueue.Add((clip, LipVowels[i]));
                            }
                            if (viewing)
                            {
                                var c = new Color(0.55f, 0.85f, 1f);
                                EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 2), c);
                                EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 2, rect.width, 2), c);
                                EditorGUI.DrawRect(new Rect(rect.x, rect.y, 2, rect.height), c);
                                EditorGUI.DrawRect(new Rect(rect.xMax - 2, rect.y, 2, rect.height), c);
                            }
                            if (GUI.Button(rect, new GUIContent("", viewing ? "見るのをやめる" : "この顔をシーンで見る"), GUIStyle.none))
                            {
                                if (viewing) StopPreview();
                                else PreviewLip(clip, LipVowels[i], d);
                            }
                            GUILayout.Label(LipLabels[i], EditorStyles.centeredGreyMiniLabel, GUILayout.Width(LipThumb));
                        }
                    }
                    GUILayout.FlexibleSpace();
                }
            }
        }

        /// <summary>stop: true / false = decided for this expression, null = automatic</summary>
        void SetLip(KaihenFaceSetup s, AnimationClip clip, bool? stop, bool moves)
        {
            Undo.RecordObject(s, "口パク");
            s.lipSettings.RemoveAll(x => x == null || x.clip == clip);
            // Same as automatic: no need to remember it
            if (stop.HasValue && stop.Value != (s.stopMouth && moves))
                s.lipSettings.Add(new KaihenFaceSetup.LipSetting { clip = clip, stop = stop.Value });
            EditorUtility.SetDirty(s);
            if (_previewing == clip && _previewLip >= 0) StopPreview();
        }

        void PreviewLip(AnimationClip clip, int vowel, VRCAvatarDescriptor d)
        {
            if (!FacePose.Apply(_avatar, clip, LipExtra(d, vowel)))
            {
                ShowNotification(new GUIContent("Animation ウィンドウのプレビュー中は使えません"));
                return;
            }
            _previewing = clip;
            _previewBlink = false;
            _previewLip = vowel;
        }

        void PumpLipThumbs(VRCAvatarDescriptor d)
        {
            if (_lipQueue.Count == 0 || GUIUtility.hotControl != 0) return;
            if (Event.current.type != EventType.Repaint)
            {
                Repaint();
                return;
            }
            // 1回の描画で3枚ずつ（シーンの顔は撮り終わったら元に戻る）
            for (int i = 0; i < 3 && _lipQueue.Count > 0; i++)
            {
                var (clip, vowel) = _lipQueue[0];
                _lipQueue.RemoveAt(0);
                if (clip == null) continue;
                var tex = FacePose.With(_avatar, clip, LipExtra(d, vowel), () => IconCapture.CaptureFace(_avatar, LipThumb * 2, ThumbBg));
                if (_lipThumbs.TryGetValue((clip, vowel), out var old) && old != null) DestroyImmediate(old);
                _lipThumbs[(clip, vowel)] = tex;
            }
            Repaint();
        }
    }
}
#endif
