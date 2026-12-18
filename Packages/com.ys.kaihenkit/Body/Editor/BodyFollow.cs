// 体型・位置調整：体の骨を動かしても、髪・服を付いてこさせる
// 髪・服の骨は「くっつく先の体の骨（MA がアップロード時にくっつける骨）」から見た位置・向き・大きさを保つ。
// くっつく先だけを見るので、髪の骨組みが体と違っても（Neck がない・骨の間隔や向きが違う・Head に直接くっつく）合う。
// Armature・Neck・Head などを全部合わせた、くっつく先の最終的な位置・大きさから計算する。
// ・MA Merge Armature で着せた服・髪 … 名前が合う骨ごとに、くっつく先の体の骨に合わせる
// ・MA Bone Proxy … 付ける先の骨に合わせる（MA が画面で合わせる位置・向きは MA に任せる）
// ・頭の下に置いた髪・アクセ、MA で着せた髪 … 縦横同じ割合で頭の大きさに合わせる（形を保つ）
// Inspector / Scene で Transform を変えたとき（Undo.postprocessModifications）と、かんたん体型・位置調整パッドから使う。
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using HB = UnityEngine.HumanBodyBones;

namespace KaihenKit.Body
{
    /// <summary>
    /// Keeps hair, accessories and outfits fitted when body bones (Armature, Hips, Neck, Head, ...) are moved,
    /// rotated or scaled. Every outfit / hair bone keeps its pose relative to the body bone it is glued to
    /// (the bone MA merges it into, or the Bone Proxy target), so the hair's own skeleton does not have to
    /// match the body's. Hair keeps its shape: it follows the head's position and turn, and its size changes
    /// by the same ratio on every axis. MA rebinds meshes from the real bone transforms at build time, so what
    /// the editor shows is what gets uploaded.
    /// </summary>
    [InitializeOnLoad]
    public static class BodyFollow
    {
        /// <summary>How hair and head accessories react when the head's size changes</summary>
        public enum HairMode
        {
            KeepShape = 0,  // follow the head's size (volume), never squashed
            KeepSize = 1,   // keep the size; follow only the size of the whole body
            Stretch = 2,    // stretch exactly like the head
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
            Undo.undoRedoPerformed += OnUndoRedo;
            Selection.selectionChanged += RememberSelected;
            EditorApplication.delayCall += RememberSelected;
        }

        static bool Quiet => !On || EditorApplication.isPlayingOrWillChangePlaymode || AnimationMode.InAnimationMode();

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

        // ───────────── 髪・服が今どこにあるかを覚えておく ─────────────
        // MA の「ロック」は Undo に残さずに服の骨を動かすので、手で体の骨を動かした後に見ても、動かす前に服の骨が
        // どこにあったか分からないことがある。くっつく先から見た位置を覚えておき、そこから合わせる。
        struct Rel
        {
            public Transform anchor;
            public Matrix4x4 m;
        }

        static readonly Dictionary<Transform, Rel> s_rel = new Dictionary<Transform, Rel>();
        static readonly HashSet<GameObject> s_known = new HashSet<GameObject>();
        static readonly HashSet<GameObject> s_refresh = new HashSet<GameObject>();

        static void Remember(Rig rig)
        {
            if (rig == null || rig.avatar == null) return;
            if (s_rel.Count > 20000)
                foreach (var k in s_rel.Keys.Where(k => k == null).ToList()) s_rel.Remove(k);
            foreach (var f in rig.followers)
                if (f.t != null && f.anchor != null)
                    s_rel[f.t] = new Rel { anchor = f.anchor, m = f.anchor.worldToLocalMatrix * f.t.localToWorldMatrix };
            s_known.Add(rig.avatar);
        }

        static void RememberSelected()
        {
            if (Quiet || s_pending.Count > 0) return;
            try
            {
                foreach (var a in Selection.transforms.Select(AvatarOf).Where(a => a != null).Distinct())
                    Remember(Rig.Of(a));
            }
            catch (Exception ex) { Debug.LogWarning("[改変キット] 髪・服の位置を覚えるところでエラー: " + ex.Message); }
        }

        static void OnUndoRedo()
        {
            s_known.RemoveWhere(a => a == null);
            s_refresh.UnionWith(s_known);
            QueueRefresh();
        }

        static void QueueRefresh()
        {
            EditorApplication.delayCall -= ProcessRefresh;
            EditorApplication.delayCall += ProcessRefresh;
        }

        static void ProcessRefresh()
        {
            EditorApplication.delayCall -= ProcessRefresh;
            var list = s_refresh.ToList();
            s_refresh.Clear();
            if (Quiet) return;
            foreach (var a in list)
            {
                if (a == null || s_pending.ContainsKey(a)) continue;
                try { Remember(Rig.Of(a)); }
                catch (Exception ex) { Debug.LogWarning("[改変キット] 髪・服の位置を覚えるところでエラー: " + ex.Message); }
            }
        }

        // ───────────── Inspector / Scene で変えたとき ─────────────
        static UndoPropertyModification[] OnModifications(UndoPropertyModification[] mods)
        {
            if (s_suppress > 0 || mods == null || mods.Length == 0 || Quiet) return mods;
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
                    pend.cap.skip.UnionWith(g);
                    continue;
                }
                var rig = Rig.Of(g.Key);
                if (rig.followers.Count == 0) continue;
                var moved = g.ToList();
                if (!moved.Any(rig.Relevant))
                {
                    // 髪・服そのもの（や、その入れ物）を手で動かした：今の位置を「合っている」として覚え直す
                    s_refresh.Add(g.Key);
                    QueueRefresh();
                    continue;
                }
                // 一瞬だけ変える前の値に戻して様子を記録し、今の値に戻す
                var now = moved.ToDictionary(t => t, Local.Of);
                foreach (var t in moved) now[t].WithOld(prev[t]).Set(t);
                var cap = Snap(rig, moved, true);
                foreach (var t in moved) now[t].Set(t);
                cap.outfits = cap.hair = true;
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
                    var changed = Apply(p.cap);
                    Ignore(changed);
                    if (changed.Count > 0) Undo.CollapseUndoOperations(p.group);
                    Remember(p.cap.rig);
                }
                catch (Exception ex) { Debug.LogWarning("[改変キット] 髪・服を体に合わせるところでエラー: " + ex.Message); }
            }
        }

        static GameObject AvatarOf(Transform t)
        {
            if (t == null) return null;
            var d = t.GetComponentInParent<VRCAvatarDescriptor>(true);
            return d != null ? d.gameObject : null;
        }

        // ───────────── 位置調整パッドなど（キットから手で動かすとき） ─────────────
        /// <summary>
        /// Records how things are before the kit moves <paramref name="moved"/> by hand. Returns null when there
        /// is nothing to keep fitted.
        /// </summary>
        public static Capture Begin(GameObject avatar, IEnumerable<Transform> moved)
        {
            if (!On || avatar == null) return null;
            var rig = Rig.Of(avatar);
            if (rig.followers.Count == 0) return null;
            var c = Snap(rig, moved, false);
            c.outfits = c.hair = true;
            return c;
        }

        /// <summary>Fits hair and outfits to the bones' new state. Returns the transforms that were changed.</summary>
        public static List<Transform> End(Capture c)
        {
            if (c == null) return new List<Transform>();
            var changed = Apply(c);
            Ignore(changed);
            Remember(c.rig);
            return changed;
        }

        // ───────────── かんたん体型から ─────────────
        /// <summary>
        /// Before かんたん体型 re-applies the shape. Outfits already fitted to the shape keep following the body;
        /// outfits put on after it (not in the record yet) are fitted from the body as it was before the shape.
        /// </summary>
        internal static Capture BeginShape(GameObject avatar, KaihenBodyShape s)
        {
            var rig = Rig.Of(avatar);
            var c = Snap(rig, null, false);
            c.shape = true;
            c.outfits = s.syncOutfits;
            c.hair = On;
            c.fitted = new HashSet<Transform>();
            if (s.followVer < 1)
            {
                // 前の版：記録に骨がある衣装は、体型に合わせ済み
                foreach (var u in rig.units)
                    if (u.root != null && u.kind != Kind.Attached && s.transforms.Any(o => o.t != null && o.t.IsChildOf(u.root)))
                        c.fitted.Add(u.root);
            }
            else
                foreach (var t in s.followFitted)
                    if (t != null) c.fitted.Add(t);
            return c;
        }

        /// <summary>Call when the body is back as it was before the shape (between restoring and re-applying)</summary>
        internal static void OriginalBody(Capture c)
        {
            if (c == null) return;
            c.anchorOrig = new Dictionary<Transform, Matrix4x4>();
            foreach (var a in c.rig.anchors) c.anchorOrig[a] = a.localToWorldMatrix;
            c.pivotOrig = c.rig.Pivot();
            c.bodyOrig = c.rig.Body();
        }

        /// <summary>After かんたん体型 re-applied the shape: fits hair / outfits and records which are fitted</summary>
        internal static List<Transform> EndShape(Capture c, KaihenBodyShape s)
        {
            if (c == null) return new List<Transform>();
            if (c.anchorOrig == null) OriginalBody(c);
            var changed = Apply(c);
            if (s != null)
            {
                Undo.RecordObject(s, "かんたん体型");
                s.followFitted.Clear();
                if (c.outfits)
                    s.followFitted.AddRange(c.rig.units.Where(u => u.root != null && u.kind != Kind.Attached && u.bones > 0).Select(u => u.root).Distinct());
                s.followVer = 1;
                EditorUtility.SetDirty(s);
            }
            Ignore(changed);
            Remember(c.rig);
            return changed;
        }

        /// <summary>The outfits, hair and accessories found on the avatar, and what each is glued to</summary>
        public static List<Unit> Describe(GameObject avatar) => avatar == null ? new List<Unit>() : Rig.Of(avatar).units;

        // ───────────── しくみ ─────────────
        public class Capture
        {
            internal Rig rig;
            internal HashSet<Transform> skip;   // what the user moved: left as it is
            internal readonly Dictionary<Transform, Matrix4x4> anchor0 = new Dictionary<Transform, Matrix4x4>();
            internal readonly Dictionary<Transform, Matrix4x4> follow0 = new Dictionary<Transform, Matrix4x4>();
            internal Vector3 pivot0;
            internal Matrix4x4 body0;
            internal bool outfits, hair;
            // かんたん体型から
            internal bool shape;
            internal HashSet<Transform> fitted;
            internal Dictionary<Transform, Matrix4x4> anchorOrig;
            internal Vector3 pivotOrig;
            internal Matrix4x4 bodyOrig;

            /// <summary>Bones the follow places itself (かんたん体型 must not reset them from its record)</summary>
            internal bool Handles(Transform t) => t != null && rig.byT.ContainsKey(t);
        }

        static Capture Snap(Rig rig, IEnumerable<Transform> touched, bool useMemory)
        {
            var c = new Capture { rig = rig, skip = new HashSet<Transform>((touched ?? Enumerable.Empty<Transform>()).Where(t => t != null)) };
            foreach (var a in rig.anchors) c.anchor0[a] = a.localToWorldMatrix;
            foreach (var f in rig.followers)
                c.follow0[f.t] = useMemory && s_rel.TryGetValue(f.t, out var r) && r.anchor == f.anchor
                    ? c.anchor0[f.anchor] * r.m
                    : f.t.localToWorldMatrix;
            c.pivot0 = rig.Pivot();
            c.body0 = rig.Body();
            return c;
        }

        static List<Transform> Apply(Capture c)
        {
            var changed = new List<Transform>();
            var moved = new HashSet<Transform>();
            var rig = c.rig;
            var mode = Mode;
            var body1 = rig.Body();
            foreach (var f in rig.followers)
            {
                if (f.t == null || f.anchor == null || c.skip.Contains(f.t)) continue;
                if (!c.follow0.TryGetValue(f.t, out var F0) || !c.anchor0.TryGetValue(f.anchor, out var A0)) continue;
                var A1 = f.anchor.localToWorldMatrix;
                var c0 = c.pivot0;
                Matrix4x4 B0 = c.body0, B1 = body1;
                bool keep = f.hair && c.hair && mode != HairMode.Stretch;
                if (f.kind == Kind.Attached)
                {
                    if (!keep) continue;   // 頭の下の物は、何もしなくても頭と同じだけ伸び縮みする
                }
                else if (c.shape)
                {
                    bool fitted = c.fitted.Contains(f.root);
                    if (c.outfits)
                    {
                        if (!fitted && c.anchorOrig.TryGetValue(f.anchor, out var ao))
                        {
                            // 後から着せた物：体型を変える前の体に合っているので、そこから合わせる
                            A0 = ao;
                            c0 = c.pivotOrig;
                            B0 = c.bodyOrig;
                        }
                    }
                    else if (fitted && c.anchorOrig.TryGetValue(f.anchor, out var ao))
                    {
                        // 衣装には当てない：体型を変える前の体に合わせて戻す
                        A1 = ao;
                        B1 = c.bodyOrig;
                    }
                    else continue;
                }
                else if (!c.outfits) continue;

                if (Same(A0, A1) && !HasAncestorIn(f.t, moved)) continue;

                Matrix4x4 w;
                var fix = Vector3.zero;
                if (keep)
                {
                    // 頭の中心（目のあたり）ごと動かして回し、縦横同じ割合で大きさを変える（形を保つ）
                    var c1 = A1.MultiplyPoint3x4(A0.inverse.MultiplyPoint3x4(c0));
                    var rd = Rot(A1) * Quaternion.Inverse(Rot(A0));
                    float s = mode == HairMode.KeepShape ? VolumeRatio(A1, A0) : VolumeRatio(B1, B0);
                    w = Matrix4x4.TRS(c1, rd, new Vector3(s, s, s)) * Matrix4x4.Translate(-c0) * F0;
                    fix = F0.inverse.MultiplyPoint3x4(c0);   // 合わせきれないときも、頭の中心でずれないように
                }
                else
                {
                    // くっつく先の骨から見た位置・向き・大きさを保つ（MA がアップロード時にくっつけるのと同じ）
                    w = A1 * A0.inverse * F0;
                }
                if (Place(f, w, fix))
                {
                    changed.Add(f.t);
                    moved.Add(f.t);
                }
            }
            return changed;
        }

        /// <summary>
        /// Puts the transform as close as Unity allows to the world matrix <paramref name="w"/>. Solved in the
        /// parent's space, so it is exact whenever the parent can show it (e.g. outfit bones on a matching
        /// skeleton); under a parent stretched unevenly it keeps each axis length exact, and the point
        /// <paramref name="fix"/> (in the object's own space) lands exactly where <paramref name="w"/> puts it.
        /// </summary>
        static bool Place(Follower f, Matrix4x4 w, Vector3 fix)
        {
            var t = f.t;
            var l = (t.parent != null ? t.parent.worldToLocalMatrix : Matrix4x4.identity) * w;
            var ls = t.localScale;
            var sign = new Vector3(ls.x < 0 ? -1 : 1, ls.y < 0 ? -1 : 1, ls.z < 0 ? -1 : 1);
            Vector3 cy = (Vector3)l.GetColumn(1) * sign.y, cz = (Vector3)l.GetColumn(2) * sign.z;
            var lr = cz.sqrMagnitude > 1e-20f && cy.sqrMagnitude > 1e-20f ? Quaternion.LookRotation(cz, cy) : t.localRotation;
            var want = w.MultiplyPoint3x4(fix);
            var size = ColLens(w);
            bool needPos = f.setPos && (t.TransformPoint(fix) - want).sqrMagnitude > 1e-12f;
            bool needRot = f.setRot && Quaternion.Angle(t.localRotation, lr) > 1e-3f;
            bool needScale = f.setScale && (ColLens(t.localToWorldMatrix) - size).sqrMagnitude > 1e-12f * Mathf.Max(1f, size.sqrMagnitude);
            if (!needPos && !needRot && !needScale) return false;
            Undo.RecordObject(t, UndoName);
            if (needRot) t.localRotation = lr;
            if (f.setScale && (needRot || needScale))
            {
                t.localScale = Vector3.Scale(ColLens(l), sign);
                // 軸ごとの長さは、その軸の大きさにそのまま比例する（斜めの親の下でも合わせ直せる）
                for (int i = 0; i < 2; i++)
                {
                    var r = SafeDiv(size, ColLens(t.localToWorldMatrix));
                    if ((r - Vector3.one).sqrMagnitude < 1e-12f) break;
                    t.localScale = Vector3.Scale(t.localScale, r);
                }
            }
            if (f.setPos) t.position += want - t.TransformPoint(fix);
            return true;
        }

        internal enum Kind { Merge, Proxy, Attached }

        internal class Follower
        {
            public Transform t, anchor, root;
            public Kind kind;
            public bool hair;
            public bool setPos = true, setRot = true, setScale = true;
        }

        /// <summary>One outfit, hair or accessory found on the avatar (for the list on screen)</summary>
        public class Unit
        {
            public Transform root;
            public string name = "";
            internal Kind kind;
            public bool hair;       // keeps its shape and follows the head
            public bool exact;      // MA bidirectional lock: MA keeps it exactly on the body, the kit does not move it
            public string glue = "";
            public string note = "";
            public string warn = "";
            public int bones;

            public string KindLabel => kind == Kind.Merge ? "MA で着せた" : kind == Kind.Proxy ? "Bone Proxy" : "Head の下";
        }

        static readonly FieldInfo s_matchScale = typeof(ModularAvatarBoneProxy).GetField("matchScale", BindingFlags.Public | BindingFlags.Instance);

        /// <summary>What a change on an avatar affects</summary>
        internal class Rig
        {
            public GameObject avatar;
            public Transform head, hips, eyeL, eyeR;
            public readonly List<Follower> followers = new List<Follower>();   // parents first
            public readonly Dictionary<Transform, Follower> byT = new Dictionary<Transform, Follower>();
            public readonly HashSet<Transform> anchors = new HashSet<Transform>();
            public readonly List<Unit> units = new List<Unit>();

            public static Rig Of(GameObject avatar)
            {
                var r = new Rig { avatar = avatar };
                var human = new HashSet<Transform>();
                var anim = avatar.GetComponent<Animator>();
                if (anim != null && anim.isHuman && anim.avatar != null)
                {
                    r.head = anim.GetBoneTransform(HB.Head);
                    r.hips = anim.GetBoneTransform(HB.Hips);
                    r.eyeL = anim.GetBoneTransform(HB.LeftEye);
                    r.eyeR = anim.GetBoneTransform(HB.RightEye);
                    for (var b = HB.Hips; b < HB.LastBone; b++)
                    {
                        var t = anim.GetBoneTransform(b);
                        if (t != null) human.Add(t);
                    }
                }
                var smrs = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                var handled = new HashSet<Transform>();
                foreach (var mm in avatar.GetComponentsInChildren<ModularAvatarMergeArmature>(true)) r.AddMerge(mm, smrs, handled);
                foreach (var bp in avatar.GetComponentsInChildren<ModularAvatarBoneProxy>(true)) r.AddProxy(bp, smrs, handled);
                if (r.head != null) r.FindAttached(human, smrs, handled);
                // 親から順に（Bone Proxy は、付ける先が服の骨のこともあるので最後）
                var order = r.followers.Select((f, i) => (f, i))
                    .OrderBy(x => x.f.kind == Kind.Proxy ? 1 : 0).ThenBy(x => Depth(x.f.t)).ThenBy(x => x.i)
                    .Select(x => x.f).ToList();
                r.followers.Clear();
                r.followers.AddRange(order);
                foreach (var f in r.followers) r.anchors.Add(f.anchor);
                return r;
            }

            void Add(Follower f)
            {
                if (f.t == null || f.anchor == null || byT.ContainsKey(f.t)) return;
                followers.Add(f);
                byT[f.t] = f;
            }

            /// <summary>Changing this transform moves something hair / outfits are glued to</summary>
            public bool Relevant(Transform t) => t != null && anchors.Any(a => a.IsChildOf(t));

            public Vector3 Pivot()
            {
                if (eyeL != null && eyeR != null) return (eyeL.position + eyeR.position) * 0.5f;
                if (eyeL != null) return eyeL.position;
                if (eyeR != null) return eyeR.position;
                return head != null ? head.position : avatar.transform.position;
            }

            public Matrix4x4 Body() => (hips != null ? hips : avatar.transform).localToWorldMatrix;

            // MA Merge Armature：MA と同じ決まりで、名前が合う骨をたどる
            void AddMerge(ModularAvatarMergeArmature mm, SkinnedMeshRenderer[] smrs, HashSet<Transform> handled)
            {
                var target = mm.mergeTargetObject != null ? mm.mergeTargetObject.transform : null;
                if (target != null && (mm.transform == target || mm.transform.IsChildOf(target) || !target.IsChildOf(avatar.transform))) return;   // 体の骨の下に置いた物は、そのまま付いてくる
                var u = new Unit { root = mm.transform, kind = Kind.Merge, name = UnitName(mm.transform) };
                units.Add(u);
                if (target == null)
                {
                    u.warn = "くっつける先（Merge Target）が見つかりません。";
                    return;
                }
                handled.Add(mm.transform);
                if (mm.LockMode == ArmatureLockMode.BidirectionalExact || (mm.LockMode == ArmatureLockMode.Legacy && mm.legacyLocked))
                {
                    u.exact = true;
                    u.glue = "体と同じ骨";
                    u.note = "MA の「双方向ロック」なので、MA が体とぴったり合わせます（キットは動かしません）";
                    return;
                }
                var list = new List<Follower>();
                var queue = new Queue<(Transform f, Transform a)>();
                queue.Enqueue((mm.transform, target));
                while (queue.Count > 0)
                {
                    var (f, a) = queue.Dequeue();
                    list.Add(new Follower { t = f, anchor = a, root = mm.transform, kind = Kind.Merge });
                    foreach (Transform ch in f)
                    {
                        var sub = ch.GetComponent<ModularAvatarMergeArmature>();
                        if (sub != null && sub != mm) continue;
                        var bc = Corresponding(mm, ch, a);
                        if (bc != null) queue.Enqueue((ch, bc));
                    }
                }
                // 髪・帽子など（頭の骨より下だけを使っている物）は、形を保って頭に合わせる
                var hh = head == null ? null : list.FirstOrDefault(x => x.anchor.IsChildOf(head));
                if (hh != null)
                {
                    var used = UsedBones(mm.transform, smrs);
                    if (used.Count > 0 && used.All(b => b.IsChildOf(hh.t) || (b.IsChildOf(mm.transform) && hh.t.IsChildOf(b))))
                    {
                        hh.hair = u.hair = true;
                        list.RemoveAll(x => x != hh && x.t.IsChildOf(hh.t));   // 髪の中の骨は、髪の頭の骨と一緒に動く
                    }
                }
                foreach (var x in list)
                {
                    Add(x);
                    handled.Add(x.t);
                }
                u.bones = list.Count;
                if (u.hair) u.glue = hh.anchor.name;
                else
                {
                    var inner = list.Where(x => x.t != mm.transform).Select(x => x.anchor.name).ToList();
                    u.glue = inner.Count == 0 ? target.name
                        : inner.Count <= 3 ? string.Join("・", inner)
                        : string.Join("・", inner.Take(2)) + " など " + inner.Count + " 本";
                }
                if (!u.hair && list.Count <= 1 && (hips == null || hips.IsChildOf(target)))
                    u.warn = "体の骨と同じ名前の骨が見つかりません。アップロード後も体に付いてこない可能性があります（MA Merge Armature の prefix / suffix を確かめてください）。";
                else if (head != null && !u.hair && list.All(x => !x.anchor.IsChildOf(head)) && LooksLikeHair(mm.transform, smrs))
                    u.warn = "髪のようですが、Head と同じ名前の骨がないので頭に付きません。アップロード後、頭と一緒に動かない可能性があります。";
            }

            static Transform Corresponding(ModularAvatarMergeArmature mm, Transform ch, Transform baseParent)
            {
                string n = ch.name, p = mm.prefix ?? "", s = mm.suffix ?? "";
                if (!n.StartsWith(p, StringComparison.Ordinal) || !n.EndsWith(s, StringComparison.Ordinal) || n.Length <= p.Length + s.Length) return null;
                return baseParent.Find(n.Substring(p.Length, n.Length - p.Length - s.Length));
            }

            // MA Bone Proxy：付ける先の骨に合わせる
            void AddProxy(ModularAvatarBoneProxy bp, SkinnedMeshRenderer[] smrs, HashSet<Transform> handled)
            {
                var t = bp.transform;
                if (byT.ContainsKey(t)) return;
                Transform target = null;
                try { target = bp.target; }
                catch { /* 付ける先が読めないときは、見つからない扱い */ }
                if (target != null && (t == target || t.IsChildOf(target) || !target.IsChildOf(avatar.transform))) return;   // もう付ける先の下にある
                var u = new Unit { root = t, kind = Kind.Proxy, name = t.name };
                units.Add(u);
                if (target == null)
                {
                    u.warn = "付ける先の骨が見つかりません。";
                    return;
                }
                bool match = s_matchScale != null && s_matchScale.GetValue(bp) is bool b && b;
                var f = new Follower { t = t, anchor = target, root = t, kind = Kind.Proxy, setScale = !match };
                switch (bp.attachmentMode)
                {
                    case BoneProxyAttachmentMode.AsChildKeepWorldPose: break;
                    case BoneProxyAttachmentMode.AsChildKeepPosition: f.setRot = false; break;
                    case BoneProxyAttachmentMode.AsChildKeepRotation: f.setPos = false; break;
                    default: f.setPos = f.setRot = false; break;   // 位置・向きは MA が付ける先に合わせる
                }
                f.hair = u.hair = head != null && target.IsChildOf(head) && HasVisual(t, smrs);
                u.glue = target.name;
                if (!f.setPos || !f.setRot) u.note = "位置・向きは MA が付ける先に合わせます";
                if (match) u.note = "大きさは MA が付ける先に合わせます（MA の Match Scale）";
                handled.Add(t);
                if (!f.setPos && !f.setRot && !f.setScale) return;
                Add(f);
                u.bones = 1;
            }

            // 頭の下に置いた髪・アクセ（アバターに元から付いている物・顔や体のメッシュの骨は除く）
            void FindAttached(HashSet<Transform> human, SkinnedMeshRenderer[] smrs, HashSet<Transform> handled)
            {
                string headSrc = SourcePath(head);
                var outside = new HashSet<Transform>();     // 頭の外に置いたメッシュが使う、頭の下の骨
                var bodyOwned = new HashSet<Transform>();   // そのうち、体・顔のメッシュが使う骨
                foreach (var smr in smrs)
                {
                    if (smr.transform.IsChildOf(head)) continue;
                    var bones = smr.bones;
                    bool body = (smr.sharedMesh != null && smr.sharedMesh.blendShapeCount >= 20)
                                || bones.Any(b => b != null && human.Contains(b) && !b.IsChildOf(head));
                    foreach (var b in bones)
                        if (b != null && b != head && b.IsChildOf(head))
                        {
                            outside.Add(b);
                            if (body) bodyOwned.Add(b);
                        }
                }
                var stack = new Stack<Transform>();
                stack.Push(head);
                while (stack.Count > 0)
                {
                    var n = stack.Pop();
                    foreach (Transform ch in n)
                    {
                        if (handled.Contains(ch)) continue;
                        bool added = !human.Contains(ch) && (headSrc == null || SourcePath(ch) != headSrc);
                        bool visual = ch.GetComponentInChildren<Renderer>(true) != null || outside.Any(b => b.IsChildOf(ch));
                        bool body = bodyOwned.Any(b => b.IsChildOf(ch));
                        if (added && visual && !body)
                        {
                            Add(new Follower { t = ch, anchor = head, kind = Kind.Attached, hair = true });
                            units.Add(new Unit { root = ch, kind = Kind.Attached, hair = true, glue = head.name, bones = 1, name = ch.name });
                        }
                        else stack.Push(ch);
                    }
                }
            }

            static List<Transform> UsedBones(Transform root, SkinnedMeshRenderer[] smrs)
            {
                var used = new List<Transform>();
                foreach (var smr in smrs)
                {
                    var bones = smr.bones;
                    if (smr.transform.IsChildOf(root) || bones.Any(b => b != null && b.IsChildOf(root)))
                        used.AddRange(bones.Where(b => b != null));
                }
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                    if (!(r is SkinnedMeshRenderer)) used.Add(r.transform);
                return used;
            }

            static bool HasVisual(Transform t, SkinnedMeshRenderer[] smrs)
            {
                if (t.GetComponentInChildren<Renderer>(true) != null) return true;
                return smrs.Any(s => s.bones.Any(b => b != null && b.IsChildOf(t)));
            }

            /// <summary>The name shown for an outfit: the object above its armature (e.g. "Outfit/Armature" → "Outfit")</summary>
            string UnitName(Transform root) => root.parent != null && root.parent != avatar.transform ? root.parent.name : root.name;

            bool LooksLikeHair(Transform root, SkinnedMeshRenderer[] smrs)
            {
                bool Hairy(string n)
                {
                    var l = n.ToLowerInvariant();
                    return l.Contains("hair") || l.Contains("髪") || l.Contains("ヘア") || l.Contains("ponytail") || l.Contains("ポニー") || l.Contains("ツインテ");
                }
                return Hairy(root.name) || Hairy(UnitName(root))
                       || root.GetComponentsInChildren<Renderer>(true).Any(r => Hairy(r.name))
                       || smrs.Any(m => Hairy(m.name) && m.bones.Any(b => b != null && b.IsChildOf(root)));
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

        // ───────────── 計算 ─────────────
        static int Depth(Transform t)
        {
            int d = 0;
            for (var p = t; p != null; p = p.parent) d++;
            return d;
        }

        static bool HasAncestorIn(Transform t, HashSet<Transform> set)
        {
            if (set.Count == 0) return false;
            for (var p = t.parent; p != null; p = p.parent)
                if (set.Contains(p)) return true;
            return false;
        }

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 4; j++)
                    if (Mathf.Abs(a[i, j] - b[i, j]) > 1e-6f) return false;
            return true;
        }

        /// <summary>Lengths of the local axes in world space (the size along the object's own axes)</summary>
        static Vector3 ColLens(Matrix4x4 m) =>
            new Vector3(((Vector3)m.GetColumn(0)).magnitude, ((Vector3)m.GetColumn(1)).magnitude, ((Vector3)m.GetColumn(2)).magnitude);

        static Quaternion Rot(Matrix4x4 m)
        {
            Vector3 z = m.GetColumn(2), y = m.GetColumn(1);
            if (z.sqrMagnitude < 1e-20f || y.sqrMagnitude < 1e-20f) return Quaternion.identity;
            return Quaternion.LookRotation(z, y);
        }

        static float Det3(Matrix4x4 m) =>
            m.m00 * (m.m11 * m.m22 - m.m12 * m.m21) - m.m01 * (m.m10 * m.m22 - m.m12 * m.m20) + m.m02 * (m.m10 * m.m21 - m.m11 * m.m20);

        /// <summary>How much bigger (by volume, as a length ratio) a1 is than a0</summary>
        static float VolumeRatio(Matrix4x4 a1, Matrix4x4 a0)
        {
            float d0 = Mathf.Abs(Det3(a0));
            return d0 < 1e-18f ? 1f : Mathf.Pow(Mathf.Abs(Det3(a1)) / d0, 1f / 3f);
        }

        static Vector3 SafeDiv(Vector3 a, Vector3 b)
        {
            return new Vector3(Mathf.Abs(b.x) > 1e-9f ? a.x / b.x : 1f, Mathf.Abs(b.y) > 1e-9f ? a.y / b.y : 1f, Mathf.Abs(b.z) > 1e-9f ? a.z / b.z : 1f);
        }
    }
}
#endif
