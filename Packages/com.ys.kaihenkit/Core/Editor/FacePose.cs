// 表情アニメーションのシェイプキーだけを、シーンのアバターに一時的に当てる
// ・アニメーション全体を再生すると Humanoid の体が落下ポーズになるので、シェイプキーだけ当てる
// ・キット専用の AnimationMode の枠（Driver）を使うので、Animation ウィンドウの作業を止めない
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.Core
{
    public static class FacePose
    {
        static AnimationModeDriver s_driver;
        static GameObject s_avatar;
        static AnimationClip s_clip;

        static AnimationModeDriver Driver
        {
            get
            {
                if (s_driver == null)
                {
                    s_driver = ScriptableObject.CreateInstance<AnimationModeDriver>();
                    s_driver.name = "KaihenKit FacePose";
                    s_driver.hideFlags = HideFlags.HideAndDontSave;
                }
                return s_driver;
            }
        }

        /// <summary>ほかのツール（Animation ウィンドウなど）がプレビュー中</summary>
        public static bool Busy => AnimationMode.InAnimationMode() && !AnimationMode.InAnimationMode(Driver);

        /// <summary>今このキットが当てている表情</summary>
        public static AnimationClip Current => AnimationMode.InAnimationMode(Driver) ? s_clip : null;

        /// <summary>
        /// clip のシェイプキーをアバターに当てる（前に当てていた物は戻してから）。
        /// ほかのツールがプレビュー中なら何もせず false。
        /// </summary>
        public static bool Apply(GameObject avatar, AnimationClip clip)
        {
            if (Busy) return false;
            Stop();
            if (avatar == null || clip == null) return true;
            AnimationMode.StartAnimationMode(Driver);
            AnimationMode.BeginSampling();
            try
            {
                foreach (var (smr, idx, value, binding) in Targets(avatar, clip))
                {
                    var mod = new PropertyModification
                    {
                        target = smr,
                        propertyPath = "m_BlendShapeWeights.Array.data[" + idx + "]",
                        value = smr.GetBlendShapeWeight(idx).ToString(CultureInfo.InvariantCulture),
                    };
                    AnimationMode.AddPropertyModification(binding, mod, true);
                    smr.SetBlendShapeWeight(idx, value);
                }
            }
            finally
            {
                AnimationMode.EndSampling();
            }
            s_avatar = avatar;
            s_clip = clip;
            SceneView.RepaintAll();
            return true;
        }

        /// <summary>キットが当てていた表情をやめて、元の顔に戻す（ほかのツールのプレビューには触らない）</summary>
        public static void Stop()
        {
            if (s_driver != null && AnimationMode.InAnimationMode(s_driver)) AnimationMode.StopAnimationMode(s_driver);
            s_avatar = null;
            s_clip = null;
            SceneView.RepaintAll();
        }

        /// <summary>
        /// 一時的に clip の顔にして f を実行し、終わったら元に戻す（サムネ撮影用）。
        /// 見ている表情があれば、それに戻す。ほかのツールがプレビュー中なら、直接当てて直接戻す。
        /// </summary>
        public static T With<T>(GameObject avatar, AnimationClip clip, Func<T> f)
        {
            if (!Busy)
            {
                var prevAvatar = s_avatar;
                var prevClip = Current;
                Apply(avatar, clip);
                try
                {
                    return f();
                }
                finally
                {
                    if (prevClip != null && prevAvatar != null) Apply(prevAvatar, prevClip);
                    else Stop();
                }
            }

            // ほかのツールが AnimationMode を使っている：値を直接変えて、すぐ戻す
            var saved = new List<(SkinnedMeshRenderer smr, int idx, float v)>();
            try
            {
                foreach (var (smr, idx, value, _) in Targets(avatar, clip))
                {
                    saved.Add((smr, idx, smr.GetBlendShapeWeight(idx)));
                    smr.SetBlendShapeWeight(idx, value);
                }
                return f();
            }
            finally
            {
                for (int i = saved.Count - 1; i >= 0; i--) saved[i].smr.SetBlendShapeWeight(saved[i].idx, saved[i].v);
            }
        }

        static IEnumerable<(SkinnedMeshRenderer smr, int idx, float value, EditorCurveBinding binding)> Targets(GameObject avatar, AnimationClip clip)
        {
            if (avatar == null || clip == null) yield break;
            foreach (var b in AnimationUtility.GetCurveBindings(clip))
            {
                if (b.type != typeof(SkinnedMeshRenderer) || !b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;
                var t = string.IsNullOrEmpty(b.path) ? avatar.transform : avatar.transform.Find(b.path);
                var smr = t != null ? t.GetComponent<SkinnedMeshRenderer>() : null;
                if (smr == null || smr.sharedMesh == null) continue;
                int idx = smr.sharedMesh.GetBlendShapeIndex(b.propertyName.Substring(11));
                if (idx < 0) continue;
                var curve = AnimationUtility.GetEditorCurve(clip, b);
                if (curve == null) continue;
                yield return (smr, idx, curve.Evaluate(0f), b);
            }
        }
    }
}
#endif
