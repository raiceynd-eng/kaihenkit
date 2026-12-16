// 表情メニュー作成：設定からアニメーターコントローラーと MA の部品を作る
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KaihenKit.Core;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;
using Ctl = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

namespace KaihenKit.FaceAnim
{
    public static class FaceAnimBuilder
    {
        public const string PatternParam = "KaihenFace/Pattern";
        public const string SelectParam = "KaihenFace/Select";
        public const string LeftFirstParam = "KaihenFace/LeftFirst";
        // まばたき（表情のクリップがこの2つのパラメーターを動かし、まばたきのレイヤーが読む）
        public const string BlinkBaseParam = "KaihenFace/BlinkBase";    // 表情が元から閉じている分（0〜1）
        public const string BlinkRangeParam = "KaihenFace/BlinkRange";  // まばたきで閉じる分（上限 − 元から閉じている分）
        public const string OneParam = "KaihenFace/One";                // いつも 1（ブレンドツリー用）
        // Keys that open the eyes wider: the expressions set their value here (0-1), the blink layer writes the key and takes it to 0 at the closed moment
        public const string EyeOpenParam = "KaihenFace/EyeOpen";         // + index
        public const string BlinkCutParam = "KaihenFace/BlinkCut";      // 1 when this expression blinks (the wider-eye keys go to 0 at the closed moment)
        public static readonly string[] GestureNames = { "なし", "Fist（グー）", "Open（パー）", "Point（指さし）", "Peace（チョキ）", "RockNRoll", "Gun（銃）", "ThumbsUp（いいね）" };
        public static readonly string[] GestureShort = { "なし", "Fist", "Open", "Point", "Peace", "Rock", "Gun", "Thumbs" };

        // ───────────── FX から読み込む ─────────────
        /// <summary>アバターの FX にある手のジェスチャーの表情を読み取って、パターンに入れる</summary>
        public static int LoadFromFx(GameObject avatar, KaihenFaceSetup.Pattern p, out bool separate)
        {
            separate = false;
            var fx = FxController(avatar);
            if (fx == null) return 0;
            var left = new AnimationClip[8];
            var right = new AnimationClip[8];
            foreach (var layer in fx.layers)
            {
                var sm = layer.stateMachine;
                if (sm == null) continue;
                var trans = new List<AnimatorStateTransition>(sm.anyStateTransitions);
                foreach (var cs in sm.states) trans.AddRange(cs.state.transitions);
                foreach (var t in trans)
                {
                    var clip = ClipOf(t.destinationState?.motion);
                    if (clip == null) continue;
                    int gl = -1, gr = -1;
                    foreach (var c in t.conditions)
                    {
                        if (c.mode != AnimatorConditionMode.Equals) continue;
                        if (c.parameter == "GestureLeft") gl = (int)c.threshold;
                        if (c.parameter == "GestureRight") gr = (int)c.threshold;
                    }
                    if (gl >= 1 && gl <= 7 && gr < 0 && left[gl] == null) left[gl] = clip;
                    if (gr >= 1 && gr <= 7 && gl < 0 && right[gr] == null) right[gr] = clip;
                    if (gl == 0 && gr < 0 && p.idle == null) p.idle = clip;
                    if (gr == 0 && gl < 0 && p.idle == null) p.idle = clip;
                }
            }
            int n = 0;
            for (int g = 1; g <= 7; g++)
            {
                if (left[g] != null) { p.left[g] = left[g]; n++; }
                if (right[g] != null) { p.right[g] = right[g]; n++; }
                if (left[g] != null && right[g] != null && left[g] != right[g]) separate = true;
            }
            if (!separate)
                for (int g = 1; g <= 7; g++)
                    if (p.right[g] == null) p.right[g] = p.left[g];
            return n;
        }

        // ───── 表情が目・口を動かすか ─────
        static (HashSet<string> eye, HashSet<string> mouth) DescriptorShapes(GameObject avatar)
        {
            var eye = new HashSet<string>();
            var mouth = new HashSet<string>();
            var d = avatar != null ? avatar.GetComponent<VRCAvatarDescriptor>() : null;
            if (d == null) return (eye, mouth);
            try
            {
                var el = d.customEyeLookSettings;
                var mesh = el.eyelidsSkinnedMesh != null ? el.eyelidsSkinnedMesh.sharedMesh : null;
                if (mesh != null && el.eyelidsBlendshapes != null)
                    foreach (var i in el.eyelidsBlendshapes)
                        if (i >= 0 && i < mesh.blendShapeCount) eye.Add(mesh.GetBlendShapeName(i));
            }
            catch
            {
                // 設定が無い
            }
            if (d.VisemeBlendShapes != null)
                foreach (var n in d.VisemeBlendShapes)
                    if (!string.IsNullOrEmpty(n)) mouth.Add(n);
            return (eye, mouth);
        }

        static IEnumerable<AnimationClip> ClipsIn(Motion m)
        {
            if (m is AnimationClip c) yield return c;
            else if (m is BlendTree bt)
                foreach (var ch in bt.children)
                    foreach (var x in ClipsIn(ch.motion))
                        yield return x;
        }

        static bool IsMouthName(string n)
        {
            var l = n.ToLowerInvariant();
            if (KitUtil.HasAny(l, new[] { "mouth", "vrc.v_", "jaw", "tongue", "teeth", "lip", "口", "舌", "歯", "唇" })) return true;
            // 「あ」「い」「う」「え」「お」だけの名前（口の形）
            var t = n.Trim().Replace("_", "").Replace(" ", "");
            return t.Length == 1 && "あいうえおアイウエオ".IndexOf(t[0]) >= 0;
        }

        static bool IsEyeName(string n)
        {
            return KitUtil.HasAny(n.ToLowerInvariant(), new[] { "eye", "blink", "wink", "まばたき", "目", "瞳", "まぶた", "瞼", "閉じ", "ウィンク", "ｳｨﾝｸ", "ジト", "なごみ", "笑い" });
        }

        /// <summary>この表情が、目・口のシェイプキーを（元の顔から）動かすか</summary>
        static (bool eyes, bool mouth) MovesFace(Ctx ctx, Motion m)
        {
            var (eyeSet, mouthSet) = DescriptorShapes(ctx.avatar);
            bool eyes = false, mouth = false;
            foreach (var clip in ClipsIn(m))
            {
                if (clip == null) continue;
                foreach (var b in AnimationUtility.GetCurveBindings(clip))
                {
                    if (b.type != typeof(SkinnedMeshRenderer) || !b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;
                    string n = b.propertyName.Substring(11);
                    bool isEye = eyeSet.Contains(n) || IsEyeName(n);
                    bool isMouth = mouthSet.Contains(n) || IsMouthName(n);
                    if ((!isEye || eyes) && (!isMouth || mouth)) continue;
                    var curve = AnimationUtility.GetEditorCurve(clip, b);
                    if (curve == null) continue;
                    float def = ctx.defaults != null && ctx.defaults.TryGetValue(b, out var dv) ? dv : 0f;
                    bool moved = curve.keys.Any(k => Mathf.Abs(k.value - def) > 1f);
                    if (!moved) continue;
                    if (isEye) eyes = true;
                    if (isMouth) mouth = true;
                    if (eyes && mouth) return (true, true);
                }
            }
            return (eyes, mouth);
        }

        // ───── まばたき ─────
        /// <summary>まばたきのシェイプキーがあるメッシュ（Descriptor の Eyelids → 顔のメッシュ）</summary>
        public static SkinnedMeshRenderer BlinkMesh(GameObject avatar)
        {
            var d = avatar != null ? avatar.GetComponent<VRCAvatarDescriptor>() : null;
            if (d != null)
            {
                var el = d.customEyeLookSettings;
                if (el.eyelidsSkinnedMesh != null && el.eyelidsSkinnedMesh.sharedMesh != null && !KitUtil.IsEditorOnly(el.eyelidsSkinnedMesh.transform)) return el.eyelidsSkinnedMesh;
            }
            return KitUtil.FindFaceMesh(avatar);
        }

        /// <summary>まばたきのシェイプキーの名前を探す（Descriptor の Eyelids の Blink → 名前）</summary>
        public static string DetectBlinkShape(GameObject avatar)
        {
            var d = avatar != null ? avatar.GetComponent<VRCAvatarDescriptor>() : null;
            if (d != null)
            {
                var el = d.customEyeLookSettings;
                var mesh = el.eyelidsSkinnedMesh != null ? el.eyelidsSkinnedMesh.sharedMesh : null;
                if (el.eyelidType == VRCAvatarDescriptor.EyelidType.Blendshapes && mesh != null && el.eyelidsBlendshapes != null && el.eyelidsBlendshapes.Length > 0)
                {
                    int i = el.eyelidsBlendshapes[0];
                    if (i >= 0 && i < mesh.blendShapeCount) return mesh.GetBlendShapeName(i);
                }
            }
            var smr = BlinkMesh(avatar);
            if (smr == null || smr.sharedMesh == null) return null;
            var names = Enumerable.Range(0, smr.sharedMesh.blendShapeCount).Select(smr.sharedMesh.GetBlendShapeName).ToList();
            string[] sides = { "_l", "_r", ".l", ".r", "left", "right", "wink", "ウィンク", "左", "右", "half", "半" };
            foreach (var key in new[] { "blink", "まばたき", "eye_close", "eyeclose", "目閉じ", "目_閉じ", "閉じ" })
            {
                var hit = names.FirstOrDefault(n => n.ToLowerInvariant().Contains(key) && !sides.Any(x => n.ToLowerInvariant().Contains(x)));
                if (hit != null) return hit;
            }
            return null;
        }

        public static string BlinkShapeName(KaihenFaceSetup s, GameObject avatar)
        {
            return !string.IsNullOrEmpty(s.blinkShape) ? s.blinkShape : DetectBlinkShape(avatar);
        }

        // Eyelid vertices moved by the blink shape, plus the vertices around where each one lands when closed (the lower lid)
        class BlinkInfo
        {
            public int[] probe;      // vertices to read: [0, nUpper) upper lid, the rest are lower-lid candidates
            public int nUpper;
            public Vector3[] d;      // blink movement of each upper-lid vertex
            public int[][] near;     // for each upper-lid vertex: indices into probe of the vertices around its closed position
            public float denom;      // sum of |d|^2
        }

        static readonly Dictionary<(Mesh, string), BlinkInfo> s_blinkInfo = new Dictionary<(Mesh, string), BlinkInfo>();

        static BlinkInfo GetBlinkInfo(Mesh mesh, string shape)
        {
            if (s_blinkInfo.TryGetValue((mesh, shape), out var r)) return r;
            r = new BlinkInfo { probe = new int[0], d = new Vector3[0], near = new int[0][] };
            int si = mesh.GetBlendShapeIndex(shape);
            if (si >= 0 && mesh.vertexCount > 0)
            {
                var all = new Vector3[mesh.vertexCount];
                mesh.GetBlendShapeFrameVertices(si, mesh.GetBlendShapeFrameCount(si) - 1, all, null, null);
                float max = all.Max(v => v.sqrMagnitude);
                // Vertices the blink moves a lot (the eyelids)
                var upper = Enumerable.Range(0, all.Length).Where(i => all[i].sqrMagnitude > max * 0.04f).ToArray();
                var inUpper = new HashSet<int>(upper);
                var verts = mesh.vertices;

                // Where each eyelid vertex goes when the eye is closed = where the lower lid is
                var closedPos = upper.Select(i => verts[i] + all[i]).ToArray();
                var radius = upper.Select(i => Mathf.Max(all[i].magnitude * 0.4f, 1e-5f)).ToArray();
                var bounds = new Bounds(closedPos.Length > 0 ? closedPos[0] : Vector3.zero, Vector3.zero);
                foreach (var p in closedPos) bounds.Encapsulate(p);
                bounds.Expand(radius.DefaultIfEmpty(0f).Max() * 2f);
                var pool = Enumerable.Range(0, verts.Length).Where(j => !inUpper.Contains(j) && bounds.Contains(verts[j])).ToArray();

                var probe = new List<int>(upper);
                var probeOf = new Dictionary<int, int>();
                var near = new int[upper.Length][];
                for (int i = 0; i < upper.Length; i++)
                {
                    var list = new List<int>();
                    float r2 = radius[i] * radius[i];
                    foreach (var j in pool)
                    {
                        if ((verts[j] - closedPos[i]).sqrMagnitude > r2) continue;
                        if (!probeOf.TryGetValue(j, out var k))
                        {
                            k = probe.Count;
                            probe.Add(j);
                            probeOf[j] = k;
                        }
                        list.Add(k);
                    }
                    near[i] = list.ToArray();
                }
                var d = upper.Select(i => all[i]).ToArray();
                r = new BlinkInfo { probe = probe.ToArray(), nUpper = upper.Length, d = d, near = near, denom = d.Sum(v => v.sqrMagnitude) };
            }
            s_blinkInfo[(mesh, shape)] = r;
            return r;
        }

        /// <summary>
        /// この表情で、まぶたが「まばたき何回分」閉じているか（0〜1）。
        /// まばたきのシェイプキー以外（笑い目・なごみ目など）で閉じている分も、まぶたの頂点の動きから計算する。
        /// 上まぶたが下がった分に加えて、下まぶたが上がった分（下から細める笑い目）も数える
        /// </summary>
        public static float EyeClosure(GameObject avatar, AnimationClip clip, SkinnedMeshRenderer smr, string blinkShape, ICollection<string> leaveOut = null)
        {
            if (avatar == null || smr == null || smr.sharedMesh == null || string.IsNullOrEmpty(blinkShape)) return 0f;
            var mesh = smr.sharedMesh;
            var info = GetBlinkInfo(mesh, blinkShape);
            if (info.denom <= 1e-12f) return 0f;

            // The face this expression ends up with: the clip's value for keys it has, the avatar's own value for the rest.
            // Measured from the mesh with every key at 0 (where the blink shape is defined), not from the avatar's face,
            // so a face saved half-closed (e.g. eye_close = 49) and expressions that set it back to 0 come out right.
            var weights = new float[mesh.blendShapeCount];
            for (int si = 0; si < weights.Length; si++) weights[si] = FacePose.OriginalWeight(smr, si);
            if (clip != null)
            {
                string path = AnimationUtility.CalculateTransformPath(smr.transform, avatar.transform);
                foreach (var b in AnimationUtility.GetCurveBindings(clip))
                {
                    if (FacePose.Retarget(avatar, b).path != path || b.type != typeof(SkinnedMeshRenderer) || !b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;
                    int si = mesh.GetBlendShapeIndex(b.propertyName.Substring(11));
                    if (si < 0) continue;
                    var curve = AnimationUtility.GetEditorCurve(clip, b);
                    if (curve != null) weights[si] = curve.Evaluate(0f);
                }
            }
            if (leaveOut != null)
                foreach (var n in leaveOut)
                {
                    int si = mesh.GetBlendShapeIndex(n);
                    if (si >= 0) weights[si] = 0f;
                }

            var sum = new Vector3[info.probe.Length];
            var frame = new Vector3[mesh.vertexCount];
            bool any = false;
            for (int si = 0; si < weights.Length; si++)
            {
                float w = weights[si];
                if (Mathf.Abs(w) < 0.5f) continue;
                int fi = mesh.GetBlendShapeFrameCount(si) - 1;
                if (fi < 0) continue;
                float fw = mesh.GetBlendShapeFrameWeight(si, fi);
                if (Mathf.Abs(fw) < 1e-4f) continue;
                mesh.GetBlendShapeFrameVertices(si, fi, frame, null, null);
                float k = w / fw;
                for (int i = 0; i < info.probe.Length; i++) sum[i] += frame[info.probe[i]] * k;
                any = true;
            }
            if (!any) return 0f;
            float num = 0f;
            for (int i = 0; i < info.nUpper; i++)
            {
                var d = info.d[i];
                float len = d.magnitude;
                if (len < 1e-7f) continue;
                var dir = d / len;
                // Upper lid coming down
                num += Vector3.Dot(sum[i], d);
                // Lower lid coming up: the vertex around the closed position that rises most toward the upper lid
                // (taking the most-rising one ignores vertices that do not move, like the eyeball behind)
                // Only movement that looks like an eyelid: mostly toward the upper lid and not much longer than a blink
                // (skips hidden extras such as blush or sweat meshes that pop out from inside the face)
                float rise = 0f;
                foreach (var k in info.near[i])
                {
                    var m = sum[k];
                    float up = -Vector3.Dot(m, dir);
                    float mag = m.magnitude;
                    if (up <= 0f || mag > len * 2f || up < mag * 0.5f) continue;
                    rise = Mathf.Max(rise, up);
                }
                num += Mathf.Min(rise, len) * len;
            }
            return Mathf.Clamp01(num / info.denom);
        }

        static readonly Dictionary<(Mesh, string), List<string>> s_opening = new Dictionary<(Mesh, string), List<string>>();

        /// <summary>
        /// Keys that open the eyes wider at full weight (eye enlarge, surprised eyes...): the gap between the eyelids grows by at least
        /// 5% of a blink. With such a key on, the blink key alone stops half-way. Keys that move the whole eye (up, down) are not counted
        /// </summary>
        public static List<string> OpeningShapes(SkinnedMeshRenderer smr, string blinkShape)
        {
            var mesh = smr != null ? smr.sharedMesh : null;
            if (mesh == null || string.IsNullOrEmpty(blinkShape)) return new List<string>();
            if (s_opening.TryGetValue((mesh, blinkShape), out var r)) return r;
            r = new List<string>();
            var info = GetBlinkInfo(mesh, blinkShape);
            int blinkIdx = mesh.GetBlendShapeIndex(blinkShape);
            if (info.denom > 1e-12f)
            {
                var frame = new Vector3[mesh.vertexCount];
                for (int si = 0; si < mesh.blendShapeCount; si++)
                {
                    if (si == blinkIdx) continue;
                    int fi = mesh.GetBlendShapeFrameCount(si) - 1;
                    if (fi < 0) continue;
                    mesh.GetBlendShapeFrameVertices(si, fi, frame, null, null);
                    float num = 0f;
                    for (int i = 0; i < info.nUpper; i++)
                    {
                        var d = info.d[i];
                        float len = d.magnitude;
                        if (len < 1e-7f) continue;
                        var dir = d / len;
                        float up = -Vector3.Dot(frame[info.probe[i]], dir);   // upper lid going up
                        // Lower lid: the most-moving eyelid-like vertex around the closed position (+ = going down)
                        float low = 0f, best = 0f;
                        foreach (var k in info.near[i])
                        {
                            var m = frame[info.probe[k]];
                            float along = Vector3.Dot(m, dir);
                            float mag = m.magnitude;
                            if (mag > len * 2f || Mathf.Abs(along) < mag * 0.5f) continue;
                            if (Mathf.Abs(along) > best) { best = Mathf.Abs(along); low = along; }
                        }
                        num += Mathf.Clamp(up + low, -len, len) * len;
                    }
                    if (num / info.denom > 0.05f) r.Add(mesh.GetBlendShapeName(si));
                }
            }
            s_opening[(mesh, blinkShape)] = r;
            return r;
        }

        /// <summary>Wider-eye keys that are on in the face or used by an expression of this setup (found automatically)</summary>
        public static List<string> FoundCutKeys(KaihenFaceSetup s, GameObject avatar, SkinnedMeshRenderer smr, string blinkShape)
        {
            var open = OpeningShapes(smr, blinkShape);
            if (open.Count == 0 || avatar == null) return new List<string>();
            var mesh = smr.sharedMesh;
            var used = new HashSet<string>(open.Where(n => Mathf.Abs(FacePose.OriginalWeight(smr, mesh.GetBlendShapeIndex(n))) >= 0.5f));
            string path = AnimationUtility.CalculateTransformPath(smr.transform, avatar.transform);
            foreach (var c in AllClips(s))
            {
                if (c == null) continue;
                foreach (var b in AnimationUtility.GetCurveBindings(c))
                {
                    if (b.type != typeof(SkinnedMeshRenderer) || !b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;
                    string n = b.propertyName.Substring(11);
                    if (used.Contains(n) || !open.Contains(n) || FacePose.Retarget(avatar, b).path != path) continue;
                    var curve = AnimationUtility.GetEditorCurve(c, b);
                    if (curve != null && curve.keys.Any(k => Mathf.Abs(k.value) >= 0.5f)) used.Add(n);
                }
            }
            return open.Where(used.Contains).ToList();
        }

        /// <summary>Keys put to 0 at the moment a blink closes the eyes: the found wider-eye keys the user kept, plus the ones picked by hand</summary>
        public static List<string> BlinkCutKeys(KaihenFaceSetup s, GameObject avatar, SkinnedMeshRenderer smr, string blinkShape)
        {
            var r = new List<string>();
            if (s == null || !s.blinkCutOpen || smr == null || smr.sharedMesh == null) return r;
            foreach (var n in FoundCutKeys(s, avatar, smr, blinkShape))
                if (!s.blinkCutSkip.Contains(n)) r.Add(n);
            foreach (var n in s.blinkCutAdd)
                if (!string.IsNullOrEmpty(n) && n != blinkShape && smr.sharedMesh.GetBlendShapeIndex(n) >= 0 && !r.Contains(n)) r.Add(n);
            return r;
        }

        /// <summary>この表情が目のシェイプキーを動かすか（まばたきの画面で、上限を合わせた方がいい表情を先に出すため）</summary>
        public static bool MovesEyes(GameObject avatar, AnimationClip clip)
        {
            if (avatar == null || clip == null) return false;
            var (eyeSet, _) = DescriptorShapes(avatar);
            foreach (var b in AnimationUtility.GetCurveBindings(clip))
            {
                if (b.type != typeof(SkinnedMeshRenderer) || !b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;
                string n = b.propertyName.Substring(11);
                if (!eyeSet.Contains(n) && !IsEyeName(n)) continue;
                // プレビュー中でも、表情を当てる前の元の顔の値と比べる
                float def = FacePose.OriginalValue(avatar, FacePose.Retarget(avatar, b), out var dv) ? dv : 0f;
                var curve = AnimationUtility.GetEditorCurve(clip, b);
                if (curve != null && curve.keys.Any(key => Mathf.Abs(key.value - def) > 1f)) return true;
            }
            return false;
        }

        /// <summary>Whether this expression moves mouth shape keys (then "stop lip sync" keeps the mouth while it is shown)</summary>
        public static bool MovesMouth(GameObject avatar, AnimationClip clip)
        {
            if (avatar == null || clip == null) return false;
            var (_, mouthSet) = DescriptorShapes(avatar);
            foreach (var b in AnimationUtility.GetCurveBindings(clip))
            {
                if (b.type != typeof(SkinnedMeshRenderer) || !b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;
                string n = b.propertyName.Substring(11);
                if (!mouthSet.Contains(n) && !IsMouthName(n)) continue;
                float def = FacePose.OriginalValue(avatar, FacePose.Retarget(avatar, b), out var dv) ? dv : 0f;
                var curve = AnimationUtility.GetEditorCurve(clip, b);
                if (curve != null && curve.keys.Any(key => Mathf.Abs(key.value - def) > 1f)) return true;
            }
            return false;
        }

        /// <summary>Trigger amount (GestureWeight) where a Fist expression reaches full strength</summary>
        public const float FistFullAt = 0.5f;

        static AnimationClip ClipOf(Motion m)
        {
            if (m is AnimationClip c) return c;
            if (m is BlendTree bt)
            {
                // 握り具合のブレンドツリーなら、いちばん強い方
                var last = bt.children.LastOrDefault();
                return last.motion as AnimationClip;
            }
            return null;
        }

        public static AnimatorController FxController(GameObject avatar)
        {
            var d = avatar != null ? avatar.GetComponent<VRCAvatarDescriptor>() : null;
            if (d == null || !d.customizeAnimationLayers) return null;
            foreach (var l in d.baseAnimationLayers)
                if (l.type == VRCAvatarDescriptor.AnimLayerType.FX && !l.isDefault)
                    return l.animatorController as AnimatorController;
            return null;
        }

        /// <summary>FX の Write Defaults が ON の状態が多いか</summary>
        public static bool DetectWriteDefaults(GameObject avatar)
        {
            var fx = FxController(avatar);
            if (fx == null) return false;
            int on = 0, off = 0;
            foreach (var l in fx.layers)
                if (l.stateMachine != null)
                    foreach (var s in l.stateMachine.states)
                        if (s.state.writeDefaultValues) on++;
                        else off++;
            return on > off;
        }

        // ───────────── 作成 ─────────────
        class Ctx
        {
            public KaihenFaceSetup setup;
            public GameObject avatar;
            public string folder;
            public bool wd;
            public List<EditorCurveBinding> keys;
            public Dictionary<EditorCurveBinding, float> defaults;
            public Dictionary<AnimationClip, AnimationClip> filled = new Dictionary<AnimationClip, AnimationClip>();
            public AnimationClip defaultClip;
            public AnimatorController ctrl;
            public bool blink;                    // まばたきを自分で作る
            public EditorCurveBinding blinkBinding;
            public float blinkDefault;            // まばたきのシェイプキーの普段の値（0〜100）
            public SkinnedMeshRenderer blinkMesh;
            public string blinkShape;
            public List<string> cutNames = new List<string>();              // wider-eye keys put to 0 at the closed moment
            public List<EditorCurveBinding> cutBindings = new List<EditorCurveBinding>();
            public List<float> cutDefaults = new List<float>();             // their usual value (0-100)
        }

        /// <summary>Folder for this avatar's generated files (separate per avatar, even when names match)</summary>
        public static string AvatarFolder(GameObject avatar)
        {
            return KitUtil.AvatarAssetPath(avatar, n => KitUtil.GeneratedDir + "/FaceAnimator/" + n);
        }

        public static string Build(KaihenFaceSetup setup, GameObject avatar, string folder = null)
        {
            // Read the face without any kit preview applied (another window may be showing an expression)
            FacePose.Stop();
            var ctx = new Ctx { setup = setup, avatar = avatar };
            ctx.wd = setup.writeDefaults == 0 ? DetectWriteDefaults(avatar) : setup.writeDefaults == 1;
            ctx.folder = folder ?? AvatarFolder(avatar);
            KitUtil.EnsureFolder(ctx.folder);
            KitUtil.EnsureFolder(ctx.folder + "/Clips");

            var clips = AllClips(setup).ToList();
            if (clips.Count == 0) return null;

            // 動かすプロパティ（全部の表情の和）と、その普段の値
            var set = new HashSet<EditorCurveBinding>();
            foreach (var c in clips)
                foreach (var b in AnimationUtility.GetCurveBindings(c))
                    set.Add(FacePose.Retarget(avatar, b));
            if (setup.includeFxFaceKeys)
            {
                var fx = FxController(avatar);
                var face = KitUtil.FindFaceMesh(avatar);
                if (fx != null && face != null)
                {
                    string facePath = AnimationUtility.CalculateTransformPath(face.transform, avatar.transform);
                    foreach (var c in fx.animationClips.Distinct())
                        foreach (var b in AnimationUtility.GetCurveBindings(c))
                            if (b.path == facePath && b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) set.Add(b);
                }
            }
            ctx.keys = set.ToList();
            ctx.defaults = new Dictionary<EditorCurveBinding, float>();
            foreach (var b in ctx.keys)
                // Shape keys through FacePose: it skips EditorOnly meshes that share the path (a chimera keeping the old "Body"),
                // which Unity's own lookup would pick and then report 0 for every key of the real face
                ctx.defaults[b] = FacePose.OriginalValue(avatar, b, out var fv) ? fv
                    : AnimationUtility.GetFloatValue(avatar, b, out var v) ? v : 0f;

            // まばたき：表情のレイヤーからはまばたきのキーを外し、まばたきのレイヤーだけが動かす
            ctx.blink = false;
            if (setup.blinkMode == 2)
            {
                var bm = BlinkMesh(avatar);
                var bn = BlinkShapeName(setup, avatar);
                if (bm != null && bm.sharedMesh != null && !string.IsNullOrEmpty(bn) && bm.sharedMesh.GetBlendShapeIndex(bn) >= 0)
                {
                    ctx.blink = true;
                    ctx.blinkMesh = bm;
                    ctx.blinkShape = bn;
                    s_blinkInfo.Clear();
                    s_opening.Clear();
                    ctx.blinkBinding = EditorCurveBinding.FloatCurve(AnimationUtility.CalculateTransformPath(bm.transform, avatar.transform), typeof(SkinnedMeshRenderer), "blendShape." + bn);
                    ctx.blinkDefault = bm.GetBlendShapeWeight(bm.sharedMesh.GetBlendShapeIndex(bn));
                    ctx.keys.Remove(ctx.blinkBinding);
                    // Wider-eye keys: only the blink layer writes them, like the blink key
                    string mpath = AnimationUtility.CalculateTransformPath(bm.transform, avatar.transform);
                    foreach (var n in BlinkCutKeys(setup, avatar, bm, bn))
                    {
                        var cb = EditorCurveBinding.FloatCurve(mpath, typeof(SkinnedMeshRenderer), "blendShape." + n);
                        ctx.cutNames.Add(n);
                        ctx.cutBindings.Add(cb);
                        ctx.cutDefaults.Add(bm.GetBlendShapeWeight(bm.sharedMesh.GetBlendShapeIndex(n)));
                        ctx.keys.Remove(cb);
                    }
                }
            }
            setup.generatedBlink = ctx.blink;

            ctx.defaultClip = MakeClip(ctx, "_Default", null);

            // コントローラー（同じ場所に作り直す）
            string path = ctx.folder + "/FaceAnimator.controller";
            if (AssetDatabase.LoadAssetAtPath<AnimatorController>(path) != null) AssetDatabase.DeleteAsset(path);
            ctx.ctrl = AnimatorController.CreateAnimatorControllerAtPath(path);
            var c0 = ctx.ctrl;
            c0.RemoveLayer(0);
            c0.AddParameter("GestureLeft", AnimatorControllerParameterType.Int);
            c0.AddParameter("GestureRight", AnimatorControllerParameterType.Int);
            c0.AddParameter("GestureLeftWeight", AnimatorControllerParameterType.Float);
            c0.AddParameter("GestureRightWeight", AnimatorControllerParameterType.Float);
            c0.AddParameter(PatternParam, AnimatorControllerParameterType.Int);
            c0.AddParameter(SelectParam, AnimatorControllerParameterType.Int);
            c0.AddParameter(new AnimatorControllerParameter { name = LeftFirstParam, type = AnimatorControllerParameterType.Bool, defaultBool = setup.handPriority == 1 });
            if (ctx.blink)
            {
                c0.AddParameter(new AnimatorControllerParameter { name = OneParam, type = AnimatorControllerParameterType.Float, defaultFloat = 1f });
                c0.AddParameter(new AnimatorControllerParameter { name = BlinkBaseParam, type = AnimatorControllerParameterType.Float, defaultFloat = ctx.blinkDefault / 100f });
                c0.AddParameter(new AnimatorControllerParameter { name = BlinkRangeParam, type = AnimatorControllerParameterType.Float, defaultFloat = 1f - ctx.blinkDefault / 100f });
                if (ctx.cutBindings.Count > 0)
                {
                    c0.AddParameter(new AnimatorControllerParameter { name = BlinkCutParam, type = AnimatorControllerParameterType.Float, defaultFloat = 1f });
                    for (int i = 0; i < ctx.cutBindings.Count; i++)
                        c0.AddParameter(new AnimatorControllerParameter { name = EyeOpenParam + i, type = AnimatorControllerParameterType.Float, defaultFloat = ctx.cutDefaults[i] / 100f });
                }
            }

            BuildLayer(ctx);
            if (ctx.blink) BuildBlinkLayer(ctx);
            EditorUtility.SetDirty(c0);
            AssetDatabase.SaveAssets();

            setup.generated = c0;
            BuildMa(ctx);
            string blinkMsg = setup.blinkMode == 2
                ? (ctx.blink ? "、まばたきは表情ごとの上限つき" : "。まばたきのシェイプキーが見つからないので、まばたきは VRChat のままです")
                : "";
            return $"表情 {clips.Count} 個で作りました（Write Defaults {(ctx.wd ? "ON" : "OFF")}、遷移 {setup.transition:0.##} 秒{blinkMsg}）。保存先: {ctx.folder}";
        }

        public static IEnumerable<AnimationClip> AllClips(KaihenFaceSetup s)
        {
            var list = new List<AnimationClip>();
            foreach (var p in s.patterns)
            {
                list.Add(p.idle);
                list.AddRange(p.right);
                if (s.separateHands) list.AddRange(p.left);
                list.AddRange(p.combos.Select(c => c.clip));
            }
            list.AddRange(s.menuFaces.Select(m => m.clip));
            return list.Where(c => c != null).Distinct();
        }

        /// <summary>
        /// Write Defaults OFF のときは、どの表情も全部のプロパティを持っていないと前の表情が残る。
        /// 足りないプロパティを「普段の値」で埋めたコピーを作る（元のアニメーションは変えない）。
        /// </summary>
        static AnimationClip Filled(Ctx ctx, AnimationClip src)
        {
            if (src == null) return ctx.defaultClip;
            if (ctx.wd && !ctx.blink && !FacePose.NeedsRetarget(ctx.avatar, src)) return src;
            if (ctx.filled.TryGetValue(src, out var f)) return f;
            // 同じ名前の別アニメーションと混ざらないよう、元ファイルの ID を少し付ける
            var guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(src));
            f = MakeClip(ctx, src.name + (string.IsNullOrEmpty(guid) ? "" : "_" + guid.Substring(0, 6)), src);
            ctx.filled[src] = f;
            return f;
        }

        static AnimationClip MakeClip(Ctx ctx, string name, AnimationClip src)
        {
            var clip = new AnimationClip { name = name };
            var have = new HashSet<EditorCurveBinding>();
            if (src != null)
            {
                foreach (var sb in AnimationUtility.GetCurveBindings(src))
                {
                    var b = FacePose.Retarget(ctx.avatar, sb); // keys aimed at another avatar's face path go to this face mesh
                    if (ctx.blink && (b == ctx.blinkBinding || ctx.cutBindings.Contains(b))) continue; // まばたきのキーは、まばたきのレイヤーへ
                    AnimationUtility.SetEditorCurve(clip, b, AnimationUtility.GetEditorCurve(src, sb));
                    have.Add(b);
                }
                foreach (var b in AnimationUtility.GetObjectReferenceCurveBindings(src))
                    AnimationUtility.SetObjectReferenceCurve(clip, b, AnimationUtility.GetObjectReferenceCurve(src, b));
            }
            foreach (var b in ctx.keys)
            {
                if (have.Contains(b)) continue;
                float v = ctx.defaults[b];
                AnimationUtility.SetEditorCurve(clip, b, new AnimationCurve(new Keyframe(0, v), new Keyframe(1f / 60f, v)));
            }
            if (ctx.blink)
            {
                // この表情で元から閉じている分と、まばたきで閉じてよい分
                float baseV = ctx.blinkDefault;
                if (src != null)
                {
                    var bsrc = AnimationUtility.GetCurveBindings(src).FirstOrDefault(x => FacePose.Retarget(ctx.avatar, x) == ctx.blinkBinding);
                    var bc = bsrc.type != null ? AnimationUtility.GetEditorCurve(src, bsrc) : null;
                    if (bc != null) baseV = bc.Evaluate(0f);
                }
                float b01 = Mathf.Clamp01(baseV / 100f);
                float cap = src != null ? ctx.setup.BlinkMax(src) : 1f;
                // 元から閉じている分（まばたきのキー以外で閉じている分も含む）を引いた残りだけ、まばたきで閉じる
                // (src == null is the avatar's own face, which may also be saved half-closed)
                // (the wider-eye keys are left out: they are 0 when the blink closes the eyes)
                float closed = Mathf.Max(b01, EyeClosure(ctx.avatar, src, ctx.blinkMesh, ctx.blinkShape, ctx.cutNames));
                float range = Mathf.Max(0f, cap - closed);
                // Set with the bar: the blink key goes up to exactly that value (never below the expression's own value)
                if (src != null && ctx.setup.BlinkOn(src) && ctx.setup.BlinkKey(src, out var key)) range = Mathf.Max(0f, key / 100f - b01);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), BlinkBaseParam), Flat(b01));
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), BlinkRangeParam), Flat(range));
                if (ctx.cutBindings.Count > 0)
                {
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), BlinkCutParam), Flat(range > 0.005f ? 1f : 0f));
                    for (int i = 0; i < ctx.cutBindings.Count; i++)
                    {
                        float ev = ctx.cutDefaults[i];
                        if (src != null)
                        {
                            var esrc = AnimationUtility.GetCurveBindings(src).FirstOrDefault(x => FacePose.Retarget(ctx.avatar, x) == ctx.cutBindings[i]);
                            var ec = esrc.type != null ? AnimationUtility.GetEditorCurve(src, esrc) : null;
                            if (ec != null) ev = ec.Evaluate(0f);
                        }
                        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), EyeOpenParam + i), Flat(ev / 100f));
                    }
                }
            }
            return SaveClip(ctx, clip, name);
        }

        static AnimationCurve Flat(float v, float len = 1f / 60f) => new AnimationCurve(new Keyframe(0, v), new Keyframe(len, v));

        static AnimationClip SaveClip(Ctx ctx, AnimationClip clip, string name)
        {
            string p = ctx.folder + "/Clips/" + KitUtil.SafeFileName(name) + ".anim";
            var exist = AssetDatabase.LoadAssetAtPath<AnimationClip>(p);
            if (exist != null)
            {
                EditorUtility.CopySerialized(clip, exist);
                exist.name = Path.GetFileNameWithoutExtension(p);
                UnityEngine.Object.DestroyImmediate(clip);
                EditorUtility.SetDirty(exist);
                return exist;
            }
            AssetDatabase.CreateAsset(clip, p);
            return clip;
        }

        // ───── レイヤー ─────
        struct Cond
        {
            public string p;
            public AnimatorConditionMode m;
            public float v;
            public Cond(string p, AnimatorConditionMode m, float v) { this.p = p; this.m = m; this.v = v; }
        }

        static void BuildLayer(Ctx ctx)
        {
            var s = ctx.setup;
            var sm = new AnimatorStateMachine { name = "Kaihen Face", hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(sm, ctx.ctrl);
            ctx.ctrl.AddLayer(new AnimatorControllerLayer { name = "Kaihen Face", stateMachine = sm, defaultWeight = 1f });
            MmdOff(ctx, sm);

            var states = new Dictionary<string, AnimatorState>();
            int col = 0;
            AnimatorState StateFor(string key, string label, Func<Motion> motion, bool isIdle, int row, AnimationClip src)
            {
                if (states.TryGetValue(key, out var st)) return st;
                st = sm.AddState(label, new Vector3(300 + 250 * (col / 12), 60 * (col % 12), 0));
                col++;
                st.motion = motion();
                st.writeDefaultValues = ctx.wd;
                bool stopEyes = s.blinkMode == 1;
                bool lipCtl = s.AnyLipStop();
                if (stopEyes || lipCtl)
                {
                    // 目を動かす表情だけまばたきを止め、口を動かす表情だけ口パクを止める（待機に戻ったら両方とも元どおり）
                    var (eyes, mouth) = isIdle ? (false, false) : MovesFace(ctx, st.motion);
                    var tc = st.AddStateMachineBehaviour<VRCAnimatorTrackingControl>();
                    const VRC_AnimatorTrackingControl.TrackingType Track = VRC_AnimatorTrackingControl.TrackingType.Tracking;
                    const VRC_AnimatorTrackingControl.TrackingType Anim = VRC_AnimatorTrackingControl.TrackingType.Animation;
                    const VRC_AnimatorTrackingControl.TrackingType Keep = VRC_AnimatorTrackingControl.TrackingType.NoChange;
                    tc.trackingEyes = !stopEyes ? Keep : eyes ? Anim : Track;
                    // 口パク：表情ごとに決めた物を優先。決めていなければ、口を動かす表情だけ止める
                    bool stopLip = isIdle ? (s.LipStop(src) ?? false) : s.StopsMouth(src, mouth);
                    tc.trackingMouth = !lipCtl ? Keep : stopLip ? Anim : Track;
                }
                states[key] = st;
                return st;
            }

            void AnyTo(AnimatorState dst, IEnumerable<Cond> conds)
            {
                var t = sm.AddAnyStateTransition(dst);
                t.hasExitTime = false;
                t.hasFixedDuration = true;
                t.duration = Mathf.Max(0f, s.transition);
                t.canTransitionToSelf = false;
                t.interruptionSource = TransitionInterruptionSource.None;
                foreach (var c in conds) t.AddCondition(c.m, c.v, c.p);
            }

            // 最初の状態（何もしていないとき）
            var entry = StateFor("default", "Default", () => Filled(ctx, s.patterns.Count > 0 ? s.patterns[0].idle : null), true, 0, s.patterns.Count > 0 ? s.patterns[0].idle : null);
            sm.defaultState = entry;

            // メニューで選んだ表情（いちばん優先）
            for (int k = 0; k < s.menuFaces.Count; k++)
            {
                var mf = s.menuFaces[k];
                if (mf.clip == null) continue;
                var st = StateFor("menu:" + k, "Menu " + (k + 1) + " " + mf.name, () => Filled(ctx, mf.clip), false, k, mf.clip);
                AnyTo(st, new[] { new Cond(SelectParam, AnimatorConditionMode.Equals, k + 1) });
            }

            bool multi = s.patterns.Count > 1;
            bool hasMenu = s.menuFaces.Any(m => m.clip != null);

            // 優先する手：メニューで切り替えるなら、右優先・左優先の両方の遷移を作ってパラメータで分ける
            var modes = s.priorityMenu ? new[] { 0, 1 } : new[] { s.handPriority };
            foreach (var mode in modes)
            for (int pi = 0; pi < s.patterns.Count; pi++)
            {
                string P = mode == 0 ? "GestureRight" : "GestureLeft";   // 優先する手
                string S = mode == 0 ? "GestureLeft" : "GestureRight";
                var pat = s.patterns[pi];
                var baseConds = new List<Cond>();
                if (multi) baseConds.Add(new Cond(PatternParam, AnimatorConditionMode.Equals, pi));
                if (hasMenu) baseConds.Add(new Cond(SelectParam, AnimatorConditionMode.Equals, 0));
                if (s.priorityMenu) baseConds.Add(new Cond(LeftFirstParam, mode == 1 ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0));

                AnimationClip ClipFor(string hand, int g)
                {
                    if (g < 1 || g > 7) return null;
                    if (!s.separateHands) return pat.right[g];
                    return hand == "GestureRight" ? pat.right[g] : pat.left[g];
                }

                Motion MotionFor(string hand, int g, AnimationClip clip)
                {
                    var filled = Filled(ctx, clip);
                    if (g != 1 || !s.fistWeight) return filled;
                    // Fist は握り具合（トリガー）で強さが変わる
                    var bt = new BlendTree
                    {
                        name = "Fist " + hand,
                        blendType = BlendTreeType.Simple1D,
                        blendParameter = hand + "Weight",
                        useAutomaticThresholds = false,
                        hideFlags = HideFlags.HideInHierarchy,
                    };
                    AssetDatabase.AddObjectToAsset(bt, ctx.ctrl);
                    // Full strength from about half the trigger: below that the plain face would show through for most of the press
                    bt.AddChild(Filled(ctx, pat.idle), 0f);
                    bt.AddChild(filled, FistFullAt);
                    return bt;
                }

                AnimatorState GestureState(string hand, int g, AnimationClip clip)
                {
                    // 同じ表情なら同じ状態を使う（左右を持ち替えても表情が切り替わらない）。Fist の握り具合は手ごとに分ける
                    string key = "p" + pi + ":" + clip.GetInstanceID() + (g == 1 && s.fistWeight ? ":fist" + hand : "");
                    string label = (multi ? pat.name + " " : "") + (hand == "GestureRight" ? "R " : "L ") + GestureShort[g] + " " + clip.name;
                    return StateFor(key, label, () => MotionFor(hand, g, clip), false, g, clip);
                }

                var combos = pat.combos.Where(c => c.clip != null && c.left >= 1 && c.left <= 7 && c.right >= 1 && c.right <= 7).ToList();
                int PVal(KaihenFaceSetup.Combo c) => P == "GestureRight" ? c.right : c.left;
                int SVal(KaihenFaceSetup.Combo c) => P == "GestureRight" ? c.left : c.right;

                // 1) 両手の組み合わせ
                foreach (var c in combos)
                {
                    var st = StateFor("p" + pi + ":combo:" + c.clip.GetInstanceID(), (multi ? pat.name + " " : "") + "LR " + GestureShort[c.left] + "+" + GestureShort[c.right] + " " + c.clip.name,
                        () => Filled(ctx, c.clip), false, 0, c.clip);
                    AnyTo(st, baseConds.Concat(new[]
                    {
                        new Cond("GestureLeft", AnimatorConditionMode.Equals, c.left),
                        new Cond("GestureRight", AnimatorConditionMode.Equals, c.right),
                    }));
                }

                // 2) 優先する手
                var pFall = new List<int> { 0 }; // 優先する手がこの値なら、もう片方の手を見る
                for (int g = 1; g <= 7; g++)
                {
                    var clip = ClipFor(P, g);
                    if (clip == null)
                    {
                        pFall.Add(g);
                        continue;
                    }
                    var conds = baseConds.Concat(new[] { new Cond(P, AnimatorConditionMode.Equals, g) }).ToList();
                    foreach (var c in combos.Where(c => PVal(c) == g))
                        conds.Add(new Cond(S, AnimatorConditionMode.NotEqual, SVal(c)));
                    AnyTo(GestureState(P, g, clip), conds);
                }

                // 3) もう片方の手（優先する手が何もしていないか、表情の無いジェスチャーのとき）
                var sFall = new List<int> { 0 };
                for (int g = 1; g <= 7; g++)
                {
                    var clip = ClipFor(S, g);
                    if (clip == null)
                    {
                        sFall.Add(g);
                        continue;
                    }
                    foreach (var pv in pFall)
                    {
                        if (combos.Any(c => PVal(c) == pv && SVal(c) == g)) continue;
                        AnyTo(GestureState(S, g, clip), baseConds.Concat(new[]
                        {
                            new Cond(P, AnimatorConditionMode.Equals, pv),
                            new Cond(S, AnimatorConditionMode.Equals, g),
                        }));
                    }
                }

                // 4) どちらの手も表情なし → いつもの顔
                var idle = pi == 0 ? entry : StateFor("p" + pi + ":idle", pat.name + " Idle", () => Filled(ctx, pat.idle), true, 0, pat.idle);
                foreach (var pv in pFall)
                    foreach (var sv in sFall)
                    {
                        if (combos.Any(c => PVal(c) == pv && SVal(c) == sv)) continue;
                        AnyTo(idle, baseConds.Concat(new[]
                        {
                            new Cond(P, AnimatorConditionMode.Equals, pv),
                            new Cond(S, AnimatorConditionMode.Equals, sv),
                        }));
                    }
            }
        }

        /// <summary>MMD ワールドでは、このレイヤーを止める（MA MMD Layer Control。レイヤーそのものに付ける必要がある）</summary>
        static void MmdOff(Ctx ctx, AnimatorStateMachine sm)
        {
            if (!ctx.setup.mmdOff) return;
            var b = sm.AddStateMachineBehaviour<ModularAvatarMMDLayerControl>();
            b.DisableInMMDMode = true;
        }

        // ───── まばたきのレイヤー ─────
        // 閉じ具合 = 100 × BlinkBase（表情で元から閉じている分）＋ まばたき × BlinkRange（上限まで）
        // BlinkBase / BlinkRange は表情のクリップが動かすので、表情が切り替わるとなめらかに追いつく。同期パラメーターは使わない
        static void BuildBlinkLayer(Ctx ctx)
        {
            var b = ctx.blinkBinding;
            // Every clip of the blink trees writes the blink key and every wider-eye key (0 where it does not move it),
            // so the trees add up the same way whatever Unity does with keys a child does not have
            AnimationClip Make(string name, AnimationCurve curve, int cut = -1, AnimationCurve cutCurve = null)
            {
                var c = new AnimationClip { name = name };
                float len = curve.keys[curve.length - 1].time;
                AnimationUtility.SetEditorCurve(c, b, cut < 0 ? curve : Flat(0f, len));
                for (int i = 0; i < ctx.cutBindings.Count; i++)
                    AnimationUtility.SetEditorCurve(c, ctx.cutBindings[i], i == cut ? cutCurve : Flat(0f, len));
                return SaveClip(ctx, c, name);
            }
            // A Direct tree plays for (sum of weight x length) of its children, and every child follows the tree's normalized time.
            // So only the children weighted by One have the real length (1 s wait, 0.2 s blink); the others are made very short
            // (their curves squeezed to fit), or the waits and the blink would get slower as the expression's values grow
            const float BlinkLen = 0.2f;
            const float Tiny = 0.001f;
            AnimationCurve Squeeze(params (float t, float v)[] keys) =>
                new AnimationCurve(keys.Select(k => new Keyframe(k.t / BlinkLen * Tiny, k.v)).ToArray());
            var zeroLong = Make("_Blink_Open1s", Flat(0f, 1f));            // 待つ間（1秒の長さ）
            var closedLong = Make("_Blink_Closed1s", Flat(100f, Tiny));
            var zeroShort = Make("_Blink_Open", Flat(0f, BlinkLen));
            var closed = Make("_Blink_Closed", Flat(100f, Tiny));
            var blinkAnim = Make("_Blink_Anim", Squeeze((0f, 0f), (0.06f, 100f), (0.1f, 100f), (BlinkLen, 0f)));

            BlendTree Direct(string name, params (Motion m, string p)[] children)
            {
                var bt = new BlendTree { name = name, blendType = BlendTreeType.Direct, hideFlags = HideFlags.HideInHierarchy };
                AssetDatabase.AddObjectToAsset(bt, ctx.ctrl);
                bt.children = children.Select(x => new ChildMotion { motion = x.m, directBlendParameter = x.p, timeScale = 1f }).ToArray();
                return bt;
            }
            var openList = new List<(Motion, string)> { (zeroLong, OneParam), (closedLong, BlinkBaseParam) };
            var blinkList = new List<(Motion, string)> { (zeroShort, OneParam), (closed, BlinkBaseParam), (blinkAnim, BlinkRangeParam) };
            // Wider-eye keys: the expression's value (100 x EyeOpen), taken down to 0 at the closed moment when the expression blinks
            if (ctx.cutBindings.Count > 0)
            {
                var dips = new List<(Motion, string)>();
                var dip = Squeeze((0f, 0f), (0.06f, -100f), (0.1f, -100f), (BlinkLen, 0f));
                for (int i = 0; i < ctx.cutBindings.Count; i++)
                {
                    string p = EyeOpenParam + i;
                    openList.Add((Make("_Blink_Wide" + i + "_1s", Flat(0f, Tiny), i, Flat(100f, Tiny)), p));
                    blinkList.Add((Make("_Blink_Wide" + i, Flat(0f, Tiny), i, Flat(100f, Tiny)), p));
                    dips.Add((Make("_Blink_Wide" + i + "_Dip", Flat(0f, Tiny), i, dip), p));
                }
                blinkList.Add((Direct("Blink Wide Cut", dips.ToArray()), BlinkCutParam));
            }
            var openTree = Direct("Blink Open", openList.ToArray());
            var blinkTree = Direct("Blink", blinkList.ToArray());

            var sm = new AnimatorStateMachine { name = "Kaihen Blink", hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(sm, ctx.ctrl);
            ctx.ctrl.AddLayer(new AnimatorControllerLayer { name = "Kaihen Blink", stateMachine = sm, defaultWeight = 1f });
            MmdOff(ctx, sm);

            // 待つ時間を少しずつ変えて、規則的に見えないように（秒）
            float[] waits = { 3.2f, 4.6f, 2.5f, 3.9f, 5.2f, 2.9f };
            var opens = new List<AnimatorState>();
            var blinks = new List<AnimatorState>();
            for (int i = 0; i < waits.Length; i++)
            {
                var o = sm.AddState("Open " + (i + 1), new Vector3(300, 60 * i, 0));
                o.motion = openTree;
                o.writeDefaultValues = ctx.wd;
                var k = sm.AddState("Blink " + (i + 1), new Vector3(550, 60 * i, 0));
                k.motion = blinkTree;
                k.writeDefaultValues = ctx.wd;
                opens.Add(o);
                blinks.Add(k);
            }
            sm.defaultState = opens[0];
            for (int i = 0; i < waits.Length; i++)
            {
                var t1 = opens[i].AddTransition(blinks[i]);
                t1.hasExitTime = true;
                t1.exitTime = waits[i];   // Open の長さは 1 秒なので、そのまま秒
                t1.hasFixedDuration = true;
                t1.duration = 0f;
                var t2 = blinks[i].AddTransition(opens[(i + 1) % waits.Length]);
                t2.hasExitTime = true;
                t2.exitTime = 1f;
                t2.hasFixedDuration = true;
                t2.duration = 0f;
            }
        }

        // ───── MA の部品（メニュー・パラメータ・FX への合体） ─────
        static void BuildMa(Ctx ctx)
        {
            var s = ctx.setup;
            var root = s.gameObject;

            var merge = root.GetComponent<ModularAvatarMergeAnimator>() ?? Undo.AddComponent<ModularAvatarMergeAnimator>(root);
            Undo.RecordObject(merge, "表情メニュー作成");
            merge.animator = ctx.ctrl;
            merge.layerType = VRCAvatarDescriptor.AnimLayerType.FX;
            merge.pathMode = MergeAnimatorPathMode.Absolute;
            merge.deleteAttachedAnimator = true;
            merge.matchAvatarWriteDefaults = false;
            merge.layerPriority = 100; // 元の FX の表情より後（上書きする側）
            EditorUtility.SetDirty(merge);

            var prm = root.GetComponent<ModularAvatarParameters>() ?? Undo.AddComponent<ModularAvatarParameters>(root);
            Undo.RecordObject(prm, "表情メニュー作成");
            prm.parameters = new List<ParameterConfig>();
            if (s.patterns.Count > 1)
                prm.parameters.Add(new ParameterConfig
                {
                    nameOrPrefix = PatternParam, syncType = ParameterSyncType.Int, saved = true, defaultValue = 0, hasExplicitDefaultValue = true,
                });
            if (s.menuFaces.Any(m => m.clip != null))
                prm.parameters.Add(new ParameterConfig
                {
                    nameOrPrefix = SelectParam, syncType = ParameterSyncType.Int, saved = false, defaultValue = 0, hasExplicitDefaultValue = true,
                });
            if (s.priorityMenu)
                prm.parameters.Add(new ParameterConfig
                {
                    nameOrPrefix = LeftFirstParam, syncType = ParameterSyncType.Bool, saved = true,
                    defaultValue = s.handPriority == 1 ? 1 : 0, hasExplicitDefaultValue = true,
                });
            EditorUtility.SetDirty(prm);

            // メニュー（作り直す）
            var old = root.transform.Find("Menu");
            if (old != null) Undo.DestroyObjectImmediate(old.gameObject);
            bool needPatternMenu = s.patterns.Count > 1;
            bool needFaceMenu = s.menuFaces.Any(m => m.clip != null);
            if (!needPatternMenu && !needFaceMenu && !s.priorityMenu) return;

            var top = new GameObject("Menu");
            Undo.RegisterCreatedObjectUndo(top, "表情メニュー作成");
            top.transform.SetParent(root.transform, false);
            top.AddComponent<ModularAvatarMenuInstaller>();
            var topItem = top.AddComponent<ModularAvatarMenuItem>();
            topItem.label = s.menuName;
            topItem.MenuSource = SubmenuSource.Children;
            topItem.Control = new Ctl { name = s.menuName, type = Ctl.ControlType.SubMenu, icon = DefaultIcon("kk_face") };

            GameObject Sub(Transform parent, string name, Texture2D icon)
            {
                var g = new GameObject(name);
                g.transform.SetParent(parent, false);
                var mi = g.AddComponent<ModularAvatarMenuItem>();
                mi.label = name;
                mi.MenuSource = SubmenuSource.Children;
                mi.Control = new Ctl { name = name, type = Ctl.ControlType.SubMenu, icon = icon };
                return g;
            }

            void Toggle(Transform parent, string name, string param, int value, Texture2D icon, bool isDefault)
            {
                var g = new GameObject(name);
                g.transform.SetParent(parent, false);
                var mi = g.AddComponent<ModularAvatarMenuItem>();
                mi.label = name;
                mi.isSynced = true;
                mi.isSaved = param == PatternParam;
                mi.isDefault = isDefault;
                mi.Control = new Ctl
                {
                    name = name, type = Ctl.ControlType.Toggle, value = value, icon = icon,
                    parameter = new Ctl.Parameter { name = param },
                };
            }

            if (s.priorityMenu)
            {
                // ON で左手優先、OFF で右手優先
                var g = new GameObject("左手を優先");
                g.transform.SetParent(top.transform, false);
                var mi = g.AddComponent<ModularAvatarMenuItem>();
                mi.label = "左手を優先";
                mi.isSynced = true;
                mi.isSaved = true;
                mi.isDefault = s.handPriority == 1;
                mi.Control = new Ctl { name = "左手を優先", type = Ctl.ControlType.Toggle, value = 1, icon = DefaultIcon("kk_hand"), parameter = new Ctl.Parameter { name = LeftFirstParam } };
            }
            if (needFaceMenu)
            {
                var faces = (needPatternMenu || s.priorityMenu) ? Sub(top.transform, "表情を選ぶ", DefaultIcon("kk_faces")).transform : top.transform;
                for (int k = 0; k < s.menuFaces.Count; k++)
                    if (s.menuFaces[k].clip != null)
                        Toggle(faces, string.IsNullOrEmpty(s.menuFaces[k].name) ? s.menuFaces[k].clip.name : s.menuFaces[k].name,
                            SelectParam, k + 1, (s.menuFaces[k].icon != null ? s.menuFaces[k].icon : DefaultIcon("kk_face")), false);
            }
            if (needPatternMenu)
            {
                var pats = (needFaceMenu || s.priorityMenu) ? Sub(top.transform, "パターン", DefaultIcon("kk_pattern")).transform : top.transform;
                for (int i = 0; i < s.patterns.Count; i++)
                    Toggle(pats, s.patterns[i].name, PatternParam, i, (s.patterns[i].icon != null ? s.patterns[i].icon : DefaultIcon("kk_pattern")), i == 0);
            }
        }

        /// <summary>The kit's default menu icons (FaceAnim/Icons): kk_face, kk_faces, kk_pattern, kk_hand</summary>
        public static Texture2D DefaultIcon(string name)
        {
            return AssetDatabase.LoadAssetAtPath<Texture2D>("Packages/com.ys.kaihenkit/FaceAnim/Icons/" + name + ".png");
        }

        // ───── 顔アイコン ─────
        /// <summary>clip を当てた顔を撮る（シーンは変えない）</summary>
        public static Texture2D CaptureFace(GameObject avatar, AnimationClip clip, int size = 256)
        {
            if (avatar == null || clip == null) return null;
            return FacePose.With(avatar, clip, () => IconCapture.CaptureFace(avatar, size, new Color(0.16f, 0.16f, 0.19f, 1f)));
        }
    }
}
#endif
