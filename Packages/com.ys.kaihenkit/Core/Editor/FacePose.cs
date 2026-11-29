// 表情アニメーションのシェイプキーだけを、シーンのアバターに一時的に当てる
// （アニメーション全体を再生すると、Humanoid の体が落下ポーズになってしまうため）
#if UNITY_EDITOR
using System;
using System.Globalization;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.Core
{
    public static class FacePose
    {
        /// <summary>
        /// clip のシェイプキーをアバターに当てる。前に当てていた物は元に戻してから当てる。
        /// AnimationMode に記録するので、Stop() やシーン保存の前に元の値へ戻る。
        /// </summary>
        public static void Apply(GameObject avatar, AnimationClip clip)
        {
            Stop();
            if (avatar == null || clip == null) return;
            AnimationMode.StartAnimationMode();
            AnimationMode.BeginSampling();
            try
            {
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
                    var mod = new PropertyModification
                    {
                        target = smr,
                        propertyPath = "m_BlendShapeWeights.Array.data[" + idx + "]",
                        value = smr.GetBlendShapeWeight(idx).ToString(CultureInfo.InvariantCulture),
                    };
                    AnimationMode.AddPropertyModification(b, mod, true);
                    smr.SetBlendShapeWeight(idx, curve.Evaluate(0f));
                }
            }
            finally
            {
                AnimationMode.EndSampling();
            }
            SceneView.RepaintAll();
        }

        /// <summary>当てていた表情をやめて、元の顔に戻す</summary>
        public static void Stop()
        {
            if (AnimationMode.InAnimationMode()) AnimationMode.StopAnimationMode();
            SceneView.RepaintAll();
        }
    }
}
#endif
