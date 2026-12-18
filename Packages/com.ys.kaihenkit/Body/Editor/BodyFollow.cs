// 体型・位置調整：体の骨を手で動かしても、髪・服を付いてこさせる
// ・MA Merge Armature で着せた服・髪 … 同じ名前の骨に、体の骨と同じ変更を当てる（Unity の画面では本来付いてこない）
// ・頭の下に置いた髪・アクセ（と、MA で着せた髪の頭の骨）… 首や頭を縦だけ・横だけ縮めても、つぶれずに頭の大きさに合わせる
// Inspector / Scene で Transform を変えたとき（Undo.postprocessModifications）と、かんたん体型・位置調整パッドから使う。
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using HB = UnityEngine.HumanBodyBones;

namespace KaihenKit.Body
{
    /// <summary>
    /// Keeps hair, accessories and outfits fitted when body bones (Armature, Hips, Neck, Head, ...) are moved,
    /// rotated or scaled by hand. Outfit bones of MA Merge Armature get the same local change; hair and head
    /// accessories get their scale corrected so they follow the head's size without being squashed.
    /// MA keeps the outfit bones' offsets at build time (it rebinds meshes from the real bone transforms),
    /// so what the editor shows is what gets uploaded.
    /// </summary>
    [InitializeOnLoad]
    public static class BodyFollow
    {
        /// <summary>How hair and head accessories react when the head's size changes</summary>
        public enum HairMode
        {
            KeepShape = 0,  // follow the head's size (volume), never squashed
            KeepSize = 1,   // keep the size; follow only the size of the whole body
            Stretch = 2,    // stretch exactly like the head (Unity's own behaviour)
        }

        const string PrefOn = "KaihenKit.BodyFollow.On";
        const string PrefMode = "KaihenKit.BodyFollow.HairMode";
        const string UndoName = "髪・服を体に合わせる";

        public static bool On
        {
            get => EditorPrefs.GetBool(PrefOn, true);
            set => EditorPrefs.SetBool(PrefOn, value);
        }

        public static HairMode Mode
        {
            get => (HairMode)Mathf.Clamp(EditorPrefs.GetInt(PrefMode, 0), 0, 2);
            set => EditorPrefs.SetInt(PrefMode, (int)value);
        }

        static int s_suppress;
        static readonly HashSet<Transform> s_ignore = new HashSet<Transform>();
        static int s_ignoreTicks;

        static BodyFollow()
        {
            Undo.postprocessModifications += OnModifications;
        }

        // ───────────── 自分で変えた分には反応しない ─────────────
        /// <summary>Runs kit code whose bone changes are handled by the kit itself (no automatic follow for them)</summary>
        public static void Suppressed(Action a)
        {
            s_suppress++;
            try
            {
                a();
                Undo.FlushUndoRecordObjects();
            }
            finally { s_suppress--; }
        }

        /// <summary>Transforms the kit just changed: their pending undo records must not be followed again</summary>
        public static void Ignore(IEnumerable<Transform> ts)
        {
            foreach (var t in ts)
                if (t != null) s_ignore.Add(t);
            if (s_ignore.Count == 0) return;
            if (s_ignoreTicks == 0) EditorApplication.update += TickIgnore;
            s_ignoreTicks = 3;
        }

        static void TickIgnore()
        {
            if (--s_ignoreTicks > 0) return;
            s_ignoreTicks = 0;
            s_ignore.Clear();
            EditorApplication.update -= TickIgnore;
        }

        // ───────────── Inspector / Scene で変えたとき ─────────────
        static UndoPropertyModification[] OnModifications(UndoPropertyModification[] mods)
        {
            if (s_suppress > 0 || mods == null || mods.Length == 0 || !On) return mods;
            if (EditorApplication.isPlayingOrWillChangePlaymode || AnimationMode.InAnimationMode()) return mods;
            try { Handle(mods); }
            catch (Exception ex) { Debug.LogWarning("[改変キット] 髪・服を体に合わせるところでエラー: " + ex.Message); }
            return mods;
        }

        static void Handle(UndoPropertyModification[] mods)
        {
            // 変える前の値（骨ごと）
            Dictionary<Transform, Dictionary<string, float>> prev = null;
            foreach (var m in mods)
            {
                var p = m.currentValue ?? m.previousValue;
                if (p == null || !(p.target is Transform t) || t == null) continue;
                var path = p.propertyPath;
                if (path == null || !(path.StartsWith("m_LocalPosition.") || path.StartsWith("m_LocalRotation.") || path.StartsWith("m_LocalScale."))) continue;
                if (s_ignore.Contains(t) || EditorUtility.IsPersistent(t)) continue;
                if (m.previousValue == null || !float.TryParse(m.previousValue.value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
                if (prev == null) prev = new Dictionary<Transform, Dictionary<string, float>>();
                if (!prev.TryGetValue(t, out var d)) prev[t] = d = new Dictionary<string, float>();
                if (!d.ContainsKey(path)) d[path] = v;
            }
            if (prev == null) return;

            foreach (var g in prev.Keys.GroupBy(AvatarOf))
            {
                if (g.Key == null) continue;
                if (s_pending.TryGetValue(g.Key, out var pend))
                {
                    // まだ合わせていない変更に足す（合わせるときは、最初の変更の前からの分をまとめて合わせる）
                    foreach (var t in g.Where(pend.cap.rig.Relevant))
                        if (!pend.cap.before.ContainsKey(t))
                        {
                            pend.cap.before[t] = Local.Of(t).WithOld(prev[t]);
                            pend.cap.moved.Add(t);
                        }
                    pend.cap.skip.UnionWith(g);
                    continue;
                }
                var rig = Rig.Of(g.Key);
                var moved = g.Where(rig.Relevant).ToList();
                if (moved.Count == 0) continue;
                // 一瞬だけ変える前の値に戻して様子を記録し、今の値に戻す
                var now = moved.ToDictionary(t => t, Local.Of);
                foreach (var t in moved) now[t].WithOld(prev[t]).Set(t);
                var cap = Snap(rig, moved, g);
                foreach (var t in moved) now[t].Set(t);
                // 合わせるのは、この Undo の記録が終わってから（記録の途中で変えた分は Undo に残らない）
                s_pending[g.Key] = new Pending { cap = cap, group = Undo.GetCurrentGroup() };
                if (s_pending.Count == 1) EditorApplication.delayCall += ProcessPending;
            }
        }

        class Pending
        {
            public Capture cap;
            public int group;
        }

        static readonly Dictionary<GameObject, Pending> s_pending = new Dictionary<GameObject, Pending>();

        /// <summary>Fits hair / outfits to the hand edits seen in the last undo flush (one Undo step with the edit)</summary>
        internal static void ProcessPending()
        {
            EditorApplication.delayCall -= ProcessPending;
            var list = s_pending.Values.ToList();
            s_pending.Clear();
            foreach (var p in list)
            {
                if (p.cap.rig.avatar == null) continue;
                try
                {
                    var changed = Apply(p.cap, true);
                    Ignore(changed);
                    if (changed.Count > 0) Undo.CollapseUndoOperations(p.group);
                }
                catch (Exception ex) { Debug.LogWarning("[改変キット] 髪・服を体に合わせるところでエラー: " + ex.Message); }
            }
        }

        static GameObject AvatarOf(Transform t)
        {
            var d = t.GetComponentInParent<VRCAvatarDescriptor>(true);
            return d != null ? d.gameObject : null;
        }

        // ───────────── かんたん体型・位置調整パッドから ─────────────
        /// <summary>
        /// Records how things are before the kit moves <paramref name="bones"/> (may be null: only the hair
        /// size is kept then). Returns null when there is nothing to keep fitted.
        /// </summary>
        public static Capture Begin(GameObject avatar, IEnumerable<Transform> bones)
        {
            if (!On || avatar == null) return null;
            var rig = Rig.Of(avatar);
            var all = (bones ?? Enumerable.Empty<Transform>()).Where(t => t != null).Distinct().ToList();
            var moved = all.Where(rig.Relevant).ToList();
            if (moved.Count == 0 && rig.keep.Count == 0) return null;
            return Snap(rig, moved, all);
        }

        /// <summary>
        /// Fits hair and outfits to the bones' new state. <paramref name="followOutfits"/>: also give MA outfit
        /// bones the same change as the body bones (off when the caller already did that).
        /// Returns the transforms that were changed.
        /// </summary>
        public static List<Transform> End(Capture cap, bool followOutfits = true)
        {
            if (cap == null) return new List<Transform>();
            var changed = Apply(cap, followOutfits);
            Ignore(changed);
            return changed;
        }

        /// <summary>The bones that End may change for these body bones (to record them beforehand)</summary>
        public static List<Transform> Followers(GameObject avatar, IEnumerable<Transform> bones)
        {
            var res = new List<Transform>();
            if (!On || avatar == null) return res;
            var rig = Rig.Of(avatar);
            foreach (var t in bones.Where(t => t != null).Distinct())
                res.AddRange(Counterparts(avatar, t));
            res.AddRange(rig.keep);
            return res.Distinct().ToList();
        }

        // ───────────── しくみ ─────────────
        public class Capture
        {
            internal Rig rig;
            internal List<Transform> moved;
            internal HashSet<Transform> skip;   // everything the user moved: left as it is
            internal Dictionary<Transform, Local> before;
            internal Vector3 headScale, bodyScale;
            internal Dictionary<Transform, Vector3> keepScale;
        }

        static Capture Snap(Rig rig, List<Transform> moved, IEnumerable<Transform> touched)
        {
            var c = new Capture
            {
                rig = rig,
                moved = moved.ToList(),
                skip = new HashSet<Transform>(touched.Concat(moved)),
                before = moved.ToDictionary(t => t, Local.Of),
                keepScale = new Dictionary<Transform, Vector3>(),
            };
            if (rig.head != null)
            {
                c.headScale = Abs(rig.head.lossyScale);
                c.bodyScale = Abs((rig.hips != null ? rig.hips : rig.avatar.transform).lossyScale);
                foreach (var k in rig.keep) c.keepScale[k] = Abs(k.lossyScale);
            }
            return c;
        }

        static List<Transform> Apply(Capture c, bool followOutfits)
        {
            var changed = new List<Transform>();
            var rig = c.rig;
            var movedSet = c.skip;

            // 1) MA で着せた服・髪の骨に、体の骨と同じ変更を当てる
            if (followOutfits)
            {
                foreach (var t in c.moved.Where(t => t != null).OrderBy(Depth))
                {
                    if (t == null) continue;
                    var b = c.before[t];
                    var n = Local.Of(t);
                    var ratio = SafeDiv(n.scale, b.scale);
                    var dPos = n.pos - b.pos;
                    var dRot = n.rot * Quaternion.Inverse(b.rot);
                    bool scaled = (ratio - Vector3.one).sqrMagnitude > 1e-12f;
                    bool movedPos = dPos.sqrMagnitude > 1e-14f;
                    bool rotated = Quaternion.Angle(dRot, Quaternion.identity) > 1e-4f;
                    if (!scaled && !movedPos && !rotated) continue;
                    var worldMove = t.parent != null ? t.parent.TransformVector(dPos) : dPos;
                    var pr = t.parent != null ? t.parent.rotation : Quaternion.identity;
                    var worldRot = pr * dRot * Quaternion.Inverse(pr);
                    foreach (var f in Counterparts(rig.avatar, t))
                    {
                        if (movedSet.Contains(f)) continue;   // 服の骨も一緒に選んで動かしたときは、そのまま
                        Undo.RecordObject(f, UndoName);
                        if (scaled) f.localScale = Vector3.Scale(f.localScale, ratio);
                        if (movedPos) f.localPosition += f.parent != null ? f.parent.InverseTransformVector(worldMove) : worldMove;
                        if (rotated)
                        {
                            var fr = f.parent != null ? f.parent.rotation : Quaternion.identity;
                            f.localRotation = Quaternion.Inverse(fr) * worldRot * fr * f.localRotation;
                        }
                        changed.Add(f);
                    }
                }
            }

            // 2) 髪・頭のアクセの大きさを、頭に合わせる（つぶれないように）
            // （頭の大きさが変わったときだけ。髪そのものを手で動かしたときは、そのまま）
            var headRatio = rig.head != null ? SafeDiv(Abs(rig.head.lossyScale), c.headScale) : Vector3.one;
            if (rig.head != null && rig.keep.Count > 0 && Mode != HairMode.Stretch && (headRatio - Vector3.one).sqrMagnitude > 1e-12f)
            {
                float s = Mode == HairMode.KeepShape
                    ? Volume(headRatio)
                    : Volume(SafeDiv(Abs((rig.hips != null ? rig.hips : rig.avatar.transform).lossyScale), c.bodyScale));
                var pivot = rig.Pivot();
                foreach (var k in rig.keep)
                {
                    if (k == null || movedSet.Contains(k) || !c.keepScale.TryGetValue(k, out var was)) continue;
                    var k3 = SafeDiv(was * s, Abs(k.lossyScale));
                    if ((k3 - Vector3.one).sqrMagnitude < 1e-10f) continue;
                    // 頭の下に置いた物は、目のあたりを中心に大きさを変える（頭のてっぺん・横に均等に合う）。
                    // MA の髪の頭の骨は、体の頭の骨と同じ位置のまま（首の長さスライダーなどで位置がずれないように）
                    bool merged = rig.mergedHeads.Contains(k);
                    var pivotLocal = k.InverseTransformPoint(pivot);
                    Undo.RecordObject(k, UndoName);
                    // 斜めに付けた物は軸が少しずつ混ざるので、何回か合わせ直す
                    for (int it = 0; it < 4 && (k3 - Vector3.one).sqrMagnitude > 1e-12f; it++)
                    {
                        k.localScale = Vector3.Scale(k.localScale, k3);
                        k3 = SafeDiv(was * s, Abs(k.lossyScale));
                    }
                    var shift = pivot - k.TransformPoint(pivotLocal);
                    if (!merged && shift.sqrMagnitude > 1e-14f) k.position += shift;
                    changed.Add(k);
                }
            }
            return changed;
        }

        /// <summary>Outfit bones with the same name under MA Merge Armature (prefix / suffix included)</summary>
        public static List<Transform> Counterparts(GameObject avatar, Transform avatarBone)
        {
            var res = new List<Transform>();
            if (avatar == null || avatarBone == null) return res;
            foreach (var mm in avatar.GetComponentsInChildren<ModularAvatarMergeArmature>(true))
            {
                var f = Counterpart(mm, avatarBone);
                if (f != null) res.Add(f);
            }
            return res;
        }

        static Transform Counterpart(ModularAvatarMergeArmature mm, Transform avatarBone)
        {
            var target = mm.mergeTargetObject != null ? mm.mergeTargetObject.transform : null;
            if (target == null || !avatarBone.IsChildOf(target) || mm.transform.IsChildOf(target)) return null;
            var path = new List<string>();
            for (var t = avatarBone; t != target; t = t.parent) path.Insert(0, t.name);
            Transform cur = mm.transform;
            foreach (var n in path)
            {
                var next = cur.Find((mm.prefix ?? "") + n + (mm.suffix ?? "")) ?? cur.Find(n);
                if (next == null) return null;
                cur = next;
            }
            return cur != avatarBone ? cur : null;
        }

        /// <summary>What a change on an avatar affects</summary>
        internal class Rig
        {
            public GameObject avatar;
            public Transform head, hips, eyeL, eyeR;
            public readonly List<ModularAvatarMergeArmature> merges = new List<ModularAvatarMergeArmature>();
            public readonly List<Transform> keep = new List<Transform>();   // hair / head accessories whose shape is kept
            public readonly HashSet<Transform> mergedHeads = new HashSet<Transform>();   // of those, the head bones of MA hair

            public static Rig Of(GameObject avatar)
            {
                var r = new Rig { avatar = avatar };
                foreach (var mm in avatar.GetComponentsInChildren<ModularAvatarMergeArmature>(true))
                    if (mm.mergeTargetObject != null && !mm.transform.IsChildOf(mm.mergeTargetObject.transform)) r.merges.Add(mm);
                var anim = avatar.GetComponent<Animator>();
                if (anim != null && anim.isHuman && anim.avatar != null)
                {
                    r.head = anim.GetBoneTransform(HB.Head);
                    r.hips = anim.GetBoneTransform(HB.Hips);
                    r.eyeL = anim.GetBoneTransform(HB.LeftEye);
                    r.eyeR = anim.GetBoneTransform(HB.RightEye);
                    if (r.head != null && Mode != HairMode.Stretch)
                    {
                        var human = new HashSet<Transform>();
                        for (var b = HB.Hips; b < HB.LastBone; b++)
                        {
                            var t = anim.GetBoneTransform(b);
                            if (t != null) human.Add(t);
                        }
                        r.FindAttached(human);
                        r.FindMergedHeads();
                    }
                }
                return r;
            }

            /// <summary>Changing this bone moves outfit bones or hair</summary>
            public bool Relevant(Transform t)
            {
                if (t == null) return false;
                if (merges.Any(mm => Counterpart(mm, t) != null)) return true;
                return keep.Count > 0 && head != null && head.IsChildOf(t);
            }

            public Vector3 Pivot()
            {
                if (eyeL != null && eyeR != null) return (eyeL.position + eyeR.position) * 0.5f;
                if (eyeL != null) return eyeL.position;
                if (eyeR != null) return eyeR.position;
                return head.position;
            }

            // 頭の下に置いた髪・アクセ（アバターに元から付いている物は除く）
            void FindAttached(HashSet<Transform> human)
            {
                string headSrc = SourcePath(head);
                var outsideBones = new HashSet<Transform>();
                if (headSrc != null)
                    foreach (var smr in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                        if (!smr.transform.IsChildOf(head))
                            foreach (var b in smr.bones)
                                if (b != null && b.IsChildOf(head)) outsideBones.Add(b);
                var stack = new Stack<Transform>();
                stack.Push(head);
                while (stack.Count > 0)
                {
                    var n = stack.Pop();
                    foreach (Transform ch in n)
                    {
                        bool added = !human.Contains(ch) && (headSrc == null || SourcePath(ch) != headSrc);
                        if (added && (ch.GetComponentInChildren<Renderer>(true) != null || outsideBones.Any(b => b.IsChildOf(ch))))
                            keep.Add(ch);
                        else stack.Push(ch);
                    }
                }
            }

            // MA で着せた髪・帽子など（頭の骨より下だけを使っている物）の、頭の骨
            void FindMergedHeads()
            {
                var smrs = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                foreach (var mm in merges)
                {
                    var fh = Counterpart(mm, head);
                    if (fh == null && mm.mergeTargetObject.transform == head) fh = mm.transform;
                    if (fh == null) continue;
                    var used = new List<Transform>();
                    foreach (var smr in smrs)
                        if (smr.bones.Any(b => b != null && b.IsChildOf(mm.transform)))
                            used.AddRange(smr.bones.Where(b => b != null));
                    foreach (var r in mm.GetComponentsInChildren<Renderer>(true))
                        if (!(r is SkinnedMeshRenderer)) used.Add(r.transform);
                    if (used.Count == 0) continue;
                    if (used.All(b => b.IsChildOf(fh) || (b.IsChildOf(mm.transform) && fh.IsChildOf(b))) && !keep.Contains(fh))
                    {
                        keep.Add(fh);
                        mergedHeads.Add(fh);
                    }
                }
            }

            static string SourcePath(Transform t)
            {
                if (!PrefabUtility.IsPartOfPrefabInstance(t)) return null;
                var src = PrefabUtility.GetCorrespondingObjectFromOriginalSource(t);
                return src != null ? AssetDatabase.GetAssetPath(src) : "";
            }
        }

        internal struct Local
        {
            public Vector3 pos, scale;
            public Quaternion rot;

            public static Local Of(Transform t) => new Local { pos = t.localPosition, rot = t.localRotation, scale = t.localScale };

            public void Set(Transform t)
            {
                t.localPosition = pos;
                t.localRotation = rot;
                t.localScale = scale;
            }

            /// <summary>This pose with the old values of the changed properties</summary>
            public Local WithOld(Dictionary<string, float> old)
            {
                var p = this;
                var q = new Vector4(rot.x, rot.y, rot.z, rot.w);
                foreach (var kv in old)
                {
                    var parts = kv.Key.Split('.');
                    if (parts.Length != 2) continue;
                    int i = "xyzw".IndexOf(parts[1], StringComparison.Ordinal);
                    if (i < 0) continue;
                    switch (parts[0])
                    {
                        case "m_LocalPosition": if (i < 3) p.pos[i] = kv.Value; break;
                        case "m_LocalScale": if (i < 3) p.scale[i] = kv.Value; break;
                        case "m_LocalRotation": q[i] = kv.Value; break;
                    }
                }
                if (q.sqrMagnitude > 1e-12f)
                {
                    q /= Mathf.Sqrt(q.sqrMagnitude);
                    p.rot = new Quaternion(q.x, q.y, q.z, q.w);
                }
                return p;
            }
        }

        static int Depth(Transform t)
        {
            int d = 0;
            for (var p = t; p != null; p = p.parent) d++;
            return d;
        }

        static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        static float Volume(Vector3 r) => Mathf.Pow(Mathf.Max(1e-9f, r.x * r.y * r.z), 1f / 3f);

        static Vector3 SafeDiv(Vector3 a, Vector3 b)
        {
            return new Vector3(Mathf.Abs(b.x) > 1e-6f ? a.x / b.x : 1f, Mathf.Abs(b.y) > 1e-6f ? a.y / b.y : 1f, Mathf.Abs(b.z) > 1e-6f ? a.z / b.z : 1f);
        }
    }
}
#endif
