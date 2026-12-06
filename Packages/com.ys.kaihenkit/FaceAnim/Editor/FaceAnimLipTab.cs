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
            EditorGUILayout.HelpBox("それぞれの表情で「あ・い・う・え・お」としゃべったときの顔です。\n" +
                                    "口が裂けたり、歯や舌が突き抜けたりしていないかを、アップロード前に確認できます。\n" +
                                    "サムネを押すと、シーンの顔でも確認できます（もう一度押すと元に戻ります）。", MessageType.None);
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
            // 口を動かす表情は、口パクを止める設定ならしゃべっても口が変わらない
            var stopped = s.stopMouth ? clips.Where(MouthMoved).ToList() : new List<AnimationClip>();
            var talking = clips.Except(stopped).OrderByDescending(MouthMoved).ToList();

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"しゃべると口が動く表情（{talking.Count}）", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("撮り直す", "表情やシェイプキーを直したあとに押してください"), EditorStyles.miniButton, GUILayout.Width(70)))
                    ClearLipThumbs();
            }
            if (!s.stopMouth)
                GUILayout.Label("⚙ 設定の「口を動かす表情では口パクを止める」がオフなので、口の形を変える表情でも口パクします。崩れやすいので上に並べています。", EditorStyles.wordWrappedMiniLabel);
            foreach (var c in talking) LipRow(c, uses[c], d);

            if (stopped.Count > 0)
            {
                GUILayout.Space(4);
                _showMouthStopped = EditorGUILayout.Foldout(_showMouthStopped, $"口パクを止める表情（{stopped.Count}）　… 口の形を変える表情なので、しゃべっても口は動きません", true);
                if (_showMouthStopped)
                    foreach (var c in stopped)
                        using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                        {
                            GUILayout.Label(c.name, EditorStyles.boldLabel, GUILayout.Width(160));
                            GUILayout.Label(string.Join("　", uses[c]), EditorStyles.miniLabel);
                        }
            }

            PumpLipThumbs(d);
        }

        void LipRow(AnimationClip clip, List<string> where, VRCAvatarDescriptor d)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(clip.name, EditorStyles.boldLabel);
                    GUILayout.Label(string.Join("　", where), EditorStyles.miniLabel);
                    GUILayout.FlexibleSpace();
                    if (MouthMoved(clip)) GUILayout.Label("口の形を変える表情", EditorStyles.miniLabel);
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
