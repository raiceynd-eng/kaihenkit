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
        static List<(SkinnedMeshRenderer smr, string shape, float value)> s_extra;
        static readonly Dictionary<(SkinnedMeshRenderer, int), float> s_orig = new Dictionary<(SkinnedMeshRenderer, int), float>();
        static readonly Dictionary<(SkinnedMeshRenderer, int), float> s_tempOrig = new Dictionary<(SkinnedMeshRenderer, int), float>();

        /// <summary>
        /// 表情を当てる前の、元の顔のシェイプキーの値。
        /// プレビュー中は シーンの値（GetBlendShapeWeight）が表情の値になっているので、元の顔の値が欲しいときはこちらを使う
        /// </summary>
        public static float OriginalWeight(SkinnedMeshRenderer smr, int idx)
        {
            if (smr == null || idx < 0) return 0f;
            if (s_tempOrig.TryGetValue((smr, idx), out var t)) return t;
            if (s_orig.TryGetValue((smr, idx), out var v) && AnimationMode.InAnimationMode(Driver)) return v;
            return smr.GetBlendShapeWeight(idx);
        }

        /// <summary>アバターのシェイプキーの、元の顔での値（binding がシェイプキーでなければ false）</summary>
        public static bool OriginalValue(GameObject avatar, EditorCurveBinding b, out float value)
        {
            value = 0f;
            if (avatar == null || b.type != typeof(SkinnedMeshRenderer) || !b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) return false;
            var t = string.IsNullOrEmpty(b.path) ? avatar.transform : avatar.transform.Find(b.path);
            var smr = t != null ? t.GetComponent<SkinnedMeshRenderer>() : null;
            if (smr == null || smr.sharedMesh == null) return false;
            int idx = smr.sharedMesh.GetBlendShapeIndex(b.propertyName.Substring(11));
            if (idx < 0) return false;
            value = OriginalWeight(smr, idx);
            return true;
        }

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
        public static bool Apply(GameObject avatar, AnimationClip clip) => Apply(avatar, clip, null);

        /// <summary>clip に加えて、extra のシェイプキーも当てる（まばたきの閉じ具合の確認など）。extra が clip と同じキーなら extra が勝つ</summary>
        public static bool Apply(GameObject avatar, AnimationClip clip, IList<(SkinnedMeshRenderer smr, string shape, float value)> extra)
        {
            if (Busy) return false;
            Stop();
            if (avatar == null || (clip == null && (extra == null || extra.Count == 0))) return true;
            AnimationMode.StartAnimationMode(Driver);
            AnimationMode.BeginSampling();
            try
            {
                s_orig.Clear();
                foreach (var (smr, idx, value, binding) in Targets(avatar, clip, extra))
                {
                    s_orig[(smr, idx)] = smr.GetBlendShapeWeight(idx);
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
            s_extra = extra != null ? new List<(SkinnedMeshRenderer, string, float)>(extra) : null;
            SceneView.RepaintAll();
            return true;
        }

        /// <summary>キットが当てていた表情をやめて、元の顔に戻す（ほかのツールのプレビューには触らない）</summary>
        public static void Stop()
        {
            if (s_driver != null && AnimationMode.InAnimationMode(s_driver)) AnimationMode.StopAnimationMode(s_driver);
            s_avatar = null;
            s_clip = null;
            s_extra = null;
            s_orig.Clear();
            SceneView.RepaintAll();
        }

        /// <summary>
        /// 一時的に clip の顔にして f を実行し、終わったら元に戻す（サムネ撮影用）。
        /// 見ている表情があれば、それに戻す。ほかのツールがプレビュー中なら、直接当てて直接戻す。
        /// </summary>
        public static T With<T>(GameObject avatar, AnimationClip clip, Func<T> f) => With(avatar, clip, null, f);

        public static T With<T>(GameObject avatar, AnimationClip clip, IList<(SkinnedMeshRenderer smr, string shape, float value)> extra, Func<T> f)
        {
            if (!Busy)
            {
                bool had = AnimationMode.InAnimationMode(Driver);
                var prevAvatar = s_avatar;
                var prevClip = s_clip;
                var prevExtra = s_extra;
                Apply(avatar, clip, extra);
                try
                {
                    return f();
                }
                finally
                {
                    if (had && prevAvatar != null) Apply(prevAvatar, prevClip, prevExtra);
                    else Stop();
                }
            }

            // ほかのツールが AnimationMode を使っている：値を直接変えて、すぐ戻す
            var saved = new List<(SkinnedMeshRenderer smr, int idx, float v)>();
            try
            {
                foreach (var (smr, idx, value, _) in Targets(avatar, clip, extra))
                {
                    saved.Add((smr, idx, smr.GetBlendShapeWeight(idx)));
                    s_tempOrig[(smr, idx)] = smr.GetBlendShapeWeight(idx);
                    smr.SetBlendShapeWeight(idx, value);
                }
                return f();
            }
            finally
            {
                for (int i = saved.Count - 1; i >= 0; i--) saved[i].smr.SetBlendShapeWeight(saved[i].idx, saved[i].v);
                s_tempOrig.Clear();
            }
        }

        static IEnumerable<(SkinnedMeshRenderer smr, int idx, float value, EditorCurveBinding binding)> Targets(GameObject avatar, AnimationClip clip,
            IList<(SkinnedMeshRenderer smr, string shape, float value)> extra)
        {
            if (avatar == null) yield break;
            var over = new Dictionary<(SkinnedMeshRenderer, int), float>();
            if (extra != null)
                foreach (var (smr, shape, value) in extra)
                {
                    if (smr == null || smr.sharedMesh == null || string.IsNullOrEmpty(shape)) continue;
                    int i = smr.sharedMesh.GetBlendShapeIndex(shape);
                    if (i >= 0) over[(smr, i)] = value;
                }
            var done = new HashSet<(SkinnedMeshRenderer, int)>();
            foreach (var t in ClipTargets(avatar, clip))
            {
                var k = (t.smr, t.idx);
                if (!done.Add(k)) continue;
                yield return over.TryGetValue(k, out var v) ? (t.smr, t.idx, v, t.binding) : t;
            }
            foreach (var kv in over)
            {
                if (done.Contains(kv.Key)) continue;
                var (smr, idx) = kv.Key;
                string path = AnimationUtility.CalculateTransformPath(smr.transform, avatar.transform);
                var b = EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), "blendShape." + smr.sharedMesh.GetBlendShapeName(idx));
                yield return (smr, idx, kv.Value, b);
            }
        }

        static GameObject s_faceFor;
        static SkinnedMeshRenderer s_face;
        static string s_facePath;
        static double s_faceAt;

        /// <summary>
        /// Where a face key of a clip lands on this avatar. Expressions made for the same face on another avatar (a chimera that
        /// took this head) point to that avatar's mesh path, such as "Body", which here may be a different mesh without the key.
        /// Then, if the face mesh has the key, the face mesh's path is used instead. Other bindings come back unchanged
        /// </summary>
        public static EditorCurveBinding Retarget(GameObject avatar, EditorCurveBinding b)
        {
            if (avatar == null || b.type != typeof(SkinnedMeshRenderer) || !b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) return b;
            string shape = b.propertyName.Substring(11);
            var t = string.IsNullOrEmpty(b.path) ? avatar.transform : avatar.transform.Find(b.path);
            var smr = t != null ? t.GetComponent<SkinnedMeshRenderer>() : null;
            if (smr != null && smr.sharedMesh != null && smr.sharedMesh.GetBlendShapeIndex(shape) >= 0) return b;
            // The face mesh is looked up once a second at most (lists call this for every key of every clip)
            if (s_faceFor != avatar || EditorApplication.timeSinceStartup - s_faceAt > 1.0)
            {
                s_faceFor = avatar;
                s_faceAt = EditorApplication.timeSinceStartup;
                s_face = KitUtil.FindFaceMesh(avatar);
                s_facePath = s_face != null ? AnimationUtility.CalculateTransformPath(s_face.transform, avatar.transform) : null;
            }
            var face = s_face;
            if (face == null || face.sharedMesh == null || face.sharedMesh.GetBlendShapeIndex(shape) < 0) return b;
            string path = s_facePath;
            if (path == b.path) return b;
            return EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), b.propertyName);
        }

        /// <summary>Whether some face key of the clip has to be moved to this avatar's face mesh (see Retarget)</summary>
        public static bool NeedsRetarget(GameObject avatar, AnimationClip clip)
        {
            if (avatar == null || clip == null) return false;
            foreach (var b in AnimationUtility.GetCurveBindings(clip))
                if (Retarget(avatar, b) != b) return true;
            return false;
        }

        static IEnumerable<(SkinnedMeshRenderer smr, int idx, float value, EditorCurveBinding binding)> ClipTargets(GameObject avatar, AnimationClip clip)
        {
            if (avatar == null || clip == null) yield break;
            foreach (var src in AnimationUtility.GetCurveBindings(clip))
            {
                if (src.type != typeof(SkinnedMeshRenderer) || !src.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;
                var b = Retarget(avatar, src);
                var t = string.IsNullOrEmpty(b.path) ? avatar.transform : avatar.transform.Find(b.path);
                var smr = t != null ? t.GetComponent<SkinnedMeshRenderer>() : null;
                if (smr == null || smr.sharedMesh == null) continue;
                int idx = smr.sharedMesh.GetBlendShapeIndex(b.propertyName.Substring(11));
                if (idx < 0) continue;
                var curve = AnimationUtility.GetEditorCurve(clip, src);
                if (curve == null) continue;
                yield return (smr, idx, curve.Evaluate(0f), b);
            }
        }
    }
}
#endif
