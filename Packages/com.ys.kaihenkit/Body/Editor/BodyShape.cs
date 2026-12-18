// 体型・位置調整：かんたん体型
// 「胸の大きさ」「脚の長さ」「小顔」のような分かりやすいスライダーで体型を変える。
// ・太さ・大きさ … MA Scale Adjuster（その部分だけ。子の骨や服には影響しない）
// ・長さ        … 関節の位置を伸ばす（先の骨はそのままの大きさで、位置だけ離れる）
// ・頭・手・足  … その骨ごと拡大縮小（髪やアクセも一緒に）
// 変える前の状態は KaihenBodyShape に記録するので、いつでも元に戻せる。着せている衣装の骨にも同じ変更をする。
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KaihenKit.Core;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using HB = UnityEngine.HumanBodyBones;

namespace KaihenKit.Body
{
    public partial class BodyWindow
    {
        // ───────────── スライダーの定義 ─────────────
        enum Kind
        {
            Thick,      // 骨の向きに直角な2軸（太さ）… Scale Adjuster
            Size,       // 3軸とも … Scale Adjuster
            Width,      // 左右方向だけ … Scale Adjuster
            Length,     // 子の関節の位置を伸ばす
            BoneScale,  // その骨ごと拡大縮小（子も一緒）
            Spread,     // 外側へずらす（cm）
            Raise,      // 上へずらす（cm）
        }

        class Ctl
        {
            public string id, label, cat, tip;
            public Kind kind;
            public HB[] bones;          // 対象（左右は自動で両方）
            public bool breast, butt;   // 名前で探す骨
            public float min = 0.8f, max = 1.2f, def = 1f;
            public bool cm => kind == Kind.Spread || kind == Kind.Raise;
        }

        static readonly string[] Cats = { "全体", "頭・首", "胴体", "胸", "腕", "脚", "手足" };

        static readonly Ctl[] Ctls =
        {
            new Ctl { id = "whole", cat = "全体", label = "全体の大きさ", kind = Kind.BoneScale, bones = new[] { HB.Hips }, min = 0.7f, max = 1.3f, tip = "体全体を大きく・小さく。足は床に、目の高さはビューポイントに自動で合わせます" },
            new Ctl { id = "head", cat = "頭・首", label = "頭の大きさ（小顔）", kind = Kind.BoneScale, bones = new[] { HB.Head }, min = 0.8f, max = 1.2f, tip = "髪や頭のアクセも一緒に大きさが変わります（下の「髪・服を体に付いてこさせる」で、髪の大きさを変えないようにもできます）" },
            new Ctl { id = "neckLen", cat = "頭・首", label = "首の長さ", kind = Kind.Length, bones = new[] { HB.Neck }, min = 0.6f, max = 1.6f },
            new Ctl { id = "neckThick", cat = "頭・首", label = "首の太さ", kind = Kind.Thick, bones = new[] { HB.Neck }, min = 0.7f, max = 1.3f },
            new Ctl { id = "torsoLen", cat = "胴体", label = "胴の長さ", kind = Kind.Length, bones = new[] { HB.Spine, HB.Chest }, min = 0.85f, max = 1.2f },
            new Ctl { id = "shoulder", cat = "胴体", label = "肩幅", kind = Kind.Length, bones = new[] { HB.LeftShoulder }, min = 0.8f, max = 1.25f },
            new Ctl { id = "chestThick", cat = "胴体", label = "胸板・背中の厚み", kind = Kind.Thick, bones = new[] { HB.Chest }, min = 0.85f, max = 1.2f },
            new Ctl { id = "waist", cat = "胴体", label = "ウエスト（小さいほどくびれる）", kind = Kind.Thick, bones = new[] { HB.Spine }, min = 0.75f, max = 1.2f },
            new Ctl { id = "hip", cat = "胴体", label = "腰・お尻の幅", kind = Kind.Width, bones = new[] { HB.Hips }, min = 0.85f, max = 1.3f },
            new Ctl { id = "butt", cat = "胴体", label = "お尻の大きさ", kind = Kind.Size, butt = true, min = 0.7f, max = 1.6f, tip = "お尻のボーンがあるアバターだけ" },
            new Ctl { id = "bust", cat = "胸", label = "胸の大きさ", kind = Kind.Size, breast = true, min = 0.5f, max = 2.0f },
            new Ctl { id = "bustSpread", cat = "胸", label = "胸の間隔（cm）", kind = Kind.Spread, breast = true, min = -3f, max = 3f, def = 0f },
            new Ctl { id = "bustRaise", cat = "胸", label = "胸の高さ（cm）", kind = Kind.Raise, breast = true, min = -3f, max = 3f, def = 0f },
            new Ctl { id = "armLen", cat = "腕", label = "腕の長さ", kind = Kind.Length, bones = new[] { HB.LeftUpperArm, HB.LeftLowerArm }, min = 0.85f, max = 1.2f },
            new Ctl { id = "upperArm", cat = "腕", label = "二の腕の太さ", kind = Kind.Thick, bones = new[] { HB.LeftUpperArm }, min = 0.75f, max = 1.35f },
            new Ctl { id = "forearm", cat = "腕", label = "前腕の太さ", kind = Kind.Thick, bones = new[] { HB.LeftLowerArm }, min = 0.75f, max = 1.35f },
            new Ctl { id = "legLen", cat = "脚", label = "脚の長さ", kind = Kind.Length, bones = new[] { HB.LeftUpperLeg, HB.LeftLowerLeg }, min = 0.8f, max = 1.25f, tip = "足は自動で床に合わせます" },
            new Ctl { id = "thigh", cat = "脚", label = "太もも", kind = Kind.Thick, bones = new[] { HB.LeftUpperLeg }, min = 0.75f, max = 1.45f },
            new Ctl { id = "calf", cat = "脚", label = "ふくらはぎ", kind = Kind.Thick, bones = new[] { HB.LeftLowerLeg }, min = 0.75f, max = 1.35f },
            new Ctl { id = "hand", cat = "手足", label = "手の大きさ", kind = Kind.BoneScale, bones = new[] { HB.LeftHand }, min = 0.8f, max = 1.25f },
            new Ctl { id = "fingerLen", cat = "手足", label = "指の長さ", kind = Kind.Length, bones = new[] {
                    HB.LeftMiddleProximal, HB.LeftMiddleIntermediate,   // 先頭の骨にシーンのハンドルが出るので中指を先に
                    HB.LeftThumbProximal, HB.LeftThumbIntermediate,
                    HB.LeftIndexProximal, HB.LeftIndexIntermediate,
                    HB.LeftRingProximal, HB.LeftRingIntermediate,
                    HB.LeftLittleProximal, HB.LeftLittleIntermediate },
                min = 0.8f, max = 1.3f, tip = "指の関節の間を伸ばします（手のひらと太さはそのまま）。手袋など、着せている衣装の指の骨にも反映します" },
            new Ctl { id = "foot", cat = "手足", label = "足の大きさ", kind = Kind.BoneScale, bones = new[] { HB.LeftFoot }, min = 0.8f, max = 1.25f },
        };

        // 内蔵のプリセット（作者のおすすめの目安。全部の値は後から動かせる）
        static readonly (string name, (string id, float v)[] vals)[] BuiltinPresets =
        {
            ("お姉さん", new[] { ("legLen", 1.06f), ("head", 0.94f), ("waist", 0.92f), ("bust", 1.15f), ("neckLen", 1.05f), ("hip", 1.04f) }),
            ("グラマー", new[] { ("bust", 1.35f), ("hip", 1.12f), ("butt", 1.2f), ("thigh", 1.12f), ("waist", 0.88f) }),
            ("ムチムチ", new[] { ("thigh", 1.22f), ("calf", 1.1f), ("hip", 1.12f), ("butt", 1.25f), ("upperArm", 1.1f), ("bust", 1.2f) }),
            ("モデル", new[] { ("legLen", 1.1f), ("head", 0.92f), ("armLen", 1.04f), ("waist", 0.9f), ("neckLen", 1.06f), ("shoulder", 1.03f) }),
            ("小顔", new[] { ("head", 0.9f) }),
            ("幼い体型", new[] { ("head", 1.12f), ("legLen", 0.86f), ("armLen", 0.92f), ("bust", 0.7f), ("hand", 0.9f), ("foot", 0.9f), ("neckLen", 0.85f) }),
        };

        int _cat;
        bool _sceneHandles = true;
        bool _showOriginal;
        bool _shapeHooked;

        // ───────────── 記録 ─────────────
        KaihenBodyShape Shape(bool create)
        {
            if (_avatar == null) return null;
            var s = _avatar.GetComponent<KaihenBodyShape>();
            if (s == null && create)
            {
                s = Undo.AddComponent<KaihenBodyShape>(_avatar);
                CaptureBase(s);
            }
            return s;
        }

        float Get(KaihenBodyShape s, Ctl c)
        {
            if (s == null) return c.def;
            var v = s.values.FirstOrDefault(x => x.id == c.id);
            return v != null ? v.v : c.def;
        }

        void Set(KaihenBodyShape s, Ctl c, float v)
        {
            var e = s.values.FirstOrDefault(x => x.id == c.id);
            if (e == null) s.values.Add(e = new KaihenBodyShape.Value { id = c.id });
            e.v = v;
        }

        void CaptureBase(KaihenBodyShape s)
        {
            s.hasBase = true;
            s.baseFloorY = FloorY();
            s.baseEyeLocal = _avatar.transform.InverseTransformPoint(EyePos());
            var d = _avatar.GetComponent<VRCAvatarDescriptor>();
            if (d != null) s.baseView = d.ViewPosition;
        }

        float FloorY()
        {
            float y = float.MaxValue;
            foreach (var b in new[] { HB.LeftToes, HB.RightToes, HB.LeftFoot, HB.RightFoot })
            {
                var t = _anim.GetBoneTransform(b);
                if (t != null) y = Mathf.Min(y, _avatar.transform.InverseTransformPoint(t.position).y);
            }
            return y == float.MaxValue ? 0f : y;
        }

        Vector3 EyePos()
        {
            var l = _anim.GetBoneTransform(HB.LeftEye);
            var r = _anim.GetBoneTransform(HB.RightEye);
            if (l != null && r != null) return (l.position + r.position) * 0.5f;
            var h = _anim.GetBoneTransform(HB.Head);
            return h != null ? h.position + _avatar.transform.up * 0.08f : _avatar.transform.position;
        }

        // ───────────── 対象の骨 ─────────────
        static HB? MirrorBone(HB b)
        {
            string n = b.ToString();
            if (n.StartsWith("Left")) return (HB)Enum.Parse(typeof(HB), "Right" + n.Substring(4));
            return null;
        }

        /// <summary>このスライダーが動かす骨（左右両方）</summary>
        List<Transform> TargetsOf(Ctl c)
        {
            var list = new List<Transform>();
            if (c.breast || c.butt)
            {
                foreach (var t in _extra)
                {
                    bool isBreast = KitUtil.HasAny(t.name, new[] { "breast", "bust", "oppai", "胸" });
                    bool isButt = KitUtil.HasAny(t.name, new[] { "butt", "hip_", "尻", "oshiri" });
                    if ((c.breast && isBreast) || (c.butt && isButt)) list.Add(t);
                }
                return list;
            }
            foreach (var b in c.bones)
            {
                var t = _anim.GetBoneTransform(b);
                if (t != null) list.Add(t);
                var m = MirrorBone(b);
                if (m.HasValue)
                {
                    var mt = _anim.GetBoneTransform(m.Value);
                    if (mt != null) list.Add(mt);
                }
            }
            return list;
        }

        /// <summary>骨の次の関節（長さを伸ばすときに動かす物）</summary>
        Transform NextJoint(Transform bone)
        {
            // ヒューマノイドの親子をたどって、すぐ下のヒューマノイドの骨
            Transform best = null;
            foreach (HB b in Enum.GetValues(typeof(HB)))
            {
                if (b == HB.LastBone) continue;
                var t = _anim.GetBoneTransform(b);
                if (t == null || t == bone || !t.IsChildOf(bone)) continue;
                // いちばん近い（階層が浅い）もの。Spine の下は Chest、Chest の下は UpperChest か Neck
                if (best == null || Depth(t) < Depth(best)) best = t;
            }
            return best;
        }

        /// <summary>親がこの骨そのものの、ヒューマノイドの骨</summary>
        List<Transform> HumanChildren(Transform bone)
        {
            var res = new List<Transform>();
            foreach (HB b in Enum.GetValues(typeof(HB)))
            {
                if (b == HB.LastBone) continue;
                var t = _anim.GetBoneTransform(b);
                if (t != null && t.parent == bone && !res.Contains(t)) res.Add(t);
            }
            return res;
        }

        static int Depth(Transform t)
        {
            int d = 0;
            for (; t != null; t = t.parent) d++;
            return d;
        }

        /// <summary>骨の長さ方向（ローカル軸）。0:X 1:Y 2:Z</summary>
        int LengthAxis(Transform bone)
        {
            // すぐ下の関節の向きを足し合わせる（胸なら首と両肩 → 左右が打ち消し合って「上」）
            Vector3 v = Vector3.zero;
            foreach (var ch in HumanChildren(bone)) v += ch.localPosition;
            if (v.sqrMagnitude < 1e-10f)
            {
                var next = NextJoint(bone);
                v = next != null ? bone.InverseTransformPoint(next.position) : Vector3.up;
            }
            v = new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
            return v.x >= v.y && v.x >= v.z ? 0 : v.y >= v.z ? 1 : 2;
        }

        /// <summary>アバターの左右方向にいちばん近いローカル軸</summary>
        int SideAxis(Transform bone)
        {
            var r = _avatar.transform.right;
            float x = Mathf.Abs(Vector3.Dot(bone.right, r)), y = Mathf.Abs(Vector3.Dot(bone.up, r)), z = Mathf.Abs(Vector3.Dot(bone.forward, r));
            return x >= y && x >= z ? 0 : y >= z ? 1 : 2;
        }

        // ───────────── 当てる ─────────────
        enum Op { MulPos, MulScale, AddWorld, Adjust }

        struct Change
        {
            public Transform t;
            public Op op;
            public Vector3 v;
        }

        /// <summary>全部のスライダーから、骨ごとの変更を作る</summary>
        List<Change> BuildChanges(KaihenBodyShape s, bool original)
        {
            var list = new List<Change>();
            if (original) return list;
            foreach (var c in Ctls)
            {
                float v = Get(s, c);
                if (Mathf.Abs(v - c.def) < 1e-4f) continue;
                foreach (var t in TargetsOf(c))
                {
                    switch (c.kind)
                    {
                        case Kind.Thick:
                        {
                            int a = LengthAxis(t);
                            var m = new Vector3(v, v, v);
                            m[a] = 1f;
                            list.Add(new Change { t = t, op = Op.Adjust, v = m });
                            break;
                        }
                        case Kind.Size:
                            list.Add(new Change { t = t, op = Op.Adjust, v = new Vector3(v, v, v) });
                            break;
                        case Kind.Width:
                        {
                            var m = Vector3.one;
                            m[SideAxis(t)] = v;
                            list.Add(new Change { t = t, op = Op.Adjust, v = m });
                            break;
                        }
                        case Kind.Length:
                        {
                            // すぐ下の関節を全部、骨の向きに離す（胸 → 首と両肩、など）
                            // 骨の向きの成分だけ伸ばす（胴を伸ばしても肩幅は変わらない）
                            var m = Vector3.one;
                            m[LengthAxis(t)] = v;
                            foreach (var ch in HumanChildren(t))
                                list.Add(new Change { t = ch, op = Op.MulPos, v = m });
                            break;
                        }
                        case Kind.BoneScale:
                            list.Add(new Change { t = t, op = Op.MulScale, v = new Vector3(v, v, v) });
                            break;
                        case Kind.Spread:
                        {
                            // 体の中心から外へ
                            float side = Mathf.Sign(Vector3.Dot(t.position - _avatar.transform.position, _avatar.transform.right));
                            list.Add(new Change { t = t, op = Op.AddWorld, v = _avatar.transform.right * side * v * 0.01f });
                            break;
                        }
                        case Kind.Raise:
                            list.Add(new Change { t = t, op = Op.AddWorld, v = _avatar.transform.up * v * 0.01f });
                            break;
                    }
                }
            }
            return list;
        }

        void RecordTransform(KaihenBodyShape s, Transform t)
        {
            if (t == null || s.transforms.Any(o => o.t == t)) return;
            s.transforms.Add(new KaihenBodyShape.OrigTransform { t = t, pos = t.localPosition, scale = t.localScale });
        }

        void RecordAdjuster(KaihenBodyShape s, Transform t)
        {
            if (t == null || s.adjusters.Any(o => o.t == t)) return;
            var a = t.GetComponent<ModularAvatarScaleAdjuster>();
            s.adjusters.Add(new KaihenBodyShape.OrigAdjuster { t = t, existed = a != null, scale = a != null ? a.Scale : Vector3.one });
        }

        /// <summary>記録してある元の状態に戻してから、スライダーの値を全部当て直す</summary>
        void ApplyShape(bool original = false)
        {
            var s = Shape(false);
            if (s == null || _anim == null) return;
            // 体の骨だけを当て直し、着せた服・髪は、くっつく先の体の骨に合わせて付いてこさせる。
            // 太さ（Scale Adjuster）は、アップロード時に服の骨が体の骨へ合体してから効くので、服には付けない
            var follow = BodyFollow.BeginShape(_avatar, s);
            BodyFollow.Suppressed(() => ApplyShapeCore(s, original, follow));
            BodyFollow.Ignore(s.transforms.Select(o => o.t));
            BodyFollow.EndShape(follow, s);
            SceneView.RepaintAll();
        }

        void ApplyShapeCore(KaihenBodyShape s, bool original, BodyFollow.Capture follow)
        {
            Undo.RecordObject(s, "かんたん体型");
            var changes = BuildChanges(s, original);

            // 元の状態を記録（はじめて触る物だけ）
            foreach (var c in changes)
                if (c.op == Op.Adjust) RecordAdjuster(s, c.t);
                else RecordTransform(s, c.t);
            var hips = _anim.GetBoneTransform(HB.Hips);
            RecordTransform(s, hips);

            // 1) 全部元に戻す（前の版で記録した服の骨は、付いてこさせる方で合わせるので戻さない）
            foreach (var o in s.transforms.Where(o => o.t != null && (follow == null || !follow.Handles(o.t))))
            {
                Undo.RecordObject(o.t, "かんたん体型");
                o.t.localPosition = o.pos;
                o.t.localScale = o.scale;
            }
            BodyFollow.OriginalBody(follow);
            var adjMul = new Dictionary<Transform, Vector3>();
            foreach (var o in s.adjusters.Where(o => o.t != null)) adjMul[o.t] = Vector3.one;

            // 2) 変更を当てる
            foreach (var c in changes)
            {
                switch (c.op)
                {
                    case Op.MulPos: c.t.localPosition = Vector3.Scale(c.t.localPosition, c.v); break;
                    case Op.MulScale: c.t.localScale = Vector3.Scale(c.t.localScale, c.v); break;
                    case Op.AddWorld: c.t.position += c.v; break;
                    case Op.Adjust: adjMul[c.t] = Vector3.Scale(adjMul.TryGetValue(c.t, out var m) ? m : Vector3.one, c.v); break;
                }
            }
            foreach (var o in s.adjusters.Where(o => o.t != null))
            {
                var target = Vector3.Scale(o.scale, adjMul[o.t]);
                var a = o.t.GetComponent<ModularAvatarScaleAdjuster>();
                if (!o.existed && (target - Vector3.one).sqrMagnitude < 1e-8f)
                {
                    if (a != null) Undo.DestroyObjectImmediate(a);
                    continue;
                }
                if (a == null) a = Undo.AddComponent<ModularAvatarScaleAdjuster>(o.t.gameObject);
                Undo.RecordObject(a, "かんたん体型");
                a.Scale = target;
                EditorUtility.SetDirty(a);
            }

            // 3) 足を床に合わせる（腰ごと上下）
            if (s.floorFix && s.hasBase && hips != null && !original)
            {
                float dy = s.baseFloorY - FloorY();
                if (Mathf.Abs(dy) > 1e-5f)
                {
                    hips.position += _avatar.transform.TransformVector(new Vector3(0, dy, 0));
                }
            }

            // 4) ビューポイントを目の位置に合わせる
            var d = _avatar.GetComponent<VRCAvatarDescriptor>();
            if (d != null && s.hasBase)
            {
                Undo.RecordObject(d, "かんたん体型");
                d.ViewPosition = s.viewFix && !original
                    ? s.baseView + (_avatar.transform.InverseTransformPoint(EyePos()) - s.baseEyeLocal)
                    : s.baseView;
                EditorUtility.SetDirty(d);
            }
            EditorUtility.SetDirty(s);
        }

        // ───────────── 手で変えた分を記録に取り込む ─────────────
        /// <summary>かんたん体型が記録している骨か（＝スライダーを動かすと当て直される骨）</summary>
        bool EasyManages(Transform t)
        {
            var s = Shape(false);
            return s != null && t != null && (s.adjusters.Any(o => o.t == t) || s.transforms.Any(o => o.t == t));
        }

        static Vector3 SafeDiv(Vector3 a, Vector3 b)
        {
            return new Vector3(Mathf.Abs(b.x) > 1e-6f ? a.x / b.x : 1f, Mathf.Abs(b.y) > 1e-6f ? a.y / b.y : 1f, Mathf.Abs(b.z) > 1e-6f ? a.z / b.z : 1f);
        }

        /// <summary>
        /// 「ボーンごと」タブや位置調整パッドで手で変えるときに使う。
        /// かんたん体型が記録している骨なら、手で変えた分を「元の状態」にも足しておく
        /// （そうしないと、次にスライダーを動かしたときに手で変えた分が消える）。
        /// </summary>
        void ManualEdit(IEnumerable<Transform> targets, Action edit, string undoName)
        {
            var s = Shape(false);
            var moved = targets.Where(t => t != null).Distinct().ToList();
            var before = moved.ToDictionary(t => t, t => (pos: t.localPosition, scale: t.localScale, adj: ScaleOf(t)));
            BeginShapeUndo(undoName);
            if (s != null) Undo.RecordObject(s, undoName);
            // 体の骨を動かしたら、着せた服・髪と、頭の下の髪・アクセも付いてこさせる
            var follow = BodyFollow.Begin(_avatar, moved);
            BodyFollow.Suppressed(edit);
            BodyFollow.Ignore(moved);
            BodyFollow.End(follow);
            if (s != null)
            {
                bool changed = false;
                foreach (var t in moved)
                {
                    if (t == null) continue;
                    var b = before[t];
                    var tr = s.transforms.FirstOrDefault(o => o.t == t);
                    if (tr != null && (t.localPosition != b.pos || t.localScale != b.scale))
                    {
                        // 体型で動かした後の位置からのずれを、元の位置にも足す（長さの倍率は元の位置にかかるので、倍率で割ってから足す）
                        tr.pos += SafeDiv(t.localPosition - b.pos, PosFactor(s, t));
                        tr.scale = Vector3.Scale(tr.scale, SafeDiv(t.localScale, b.scale));
                        changed = true;
                    }
                    var ar = s.adjusters.FirstOrDefault(o => o.t == t);
                    var now = ScaleOf(t);
                    if (ar != null && now != b.adj)
                    {
                        ar.scale = Vector3.Scale(ar.scale, SafeDiv(now, b.adj));
                        if ((ar.scale - Vector3.one).sqrMagnitude > 1e-8f) ar.existed = true;
                        changed = true;
                    }
                }
                if (changed) EditorUtility.SetDirty(s);
            }
            EndShapeUndo();
        }

        /// <summary>The length multiplier the sliders apply to this bone's local position (1 if none)</summary>
        Vector3 PosFactor(KaihenBodyShape s, Transform t)
        {
            var m = Vector3.one;
            if (s == null || t == null) return m;
            foreach (var c in BuildChanges(s, false))
            {
                if (c.op != Op.MulPos) continue;
                if (c.t == t) m = Vector3.Scale(m, c.v);
            }
            return m;
        }

        void ResetShape()
        {
            var s = Shape(false);
            if (s == null) return;
            Undo.SetCurrentGroupName("かんたん体型を元に戻す");
            int g = Undo.GetCurrentGroup();
            Undo.RecordObject(s, "かんたん体型");
            s.values.Clear();
            ApplyShape(true);
            Undo.DestroyObjectImmediate(s);
            Undo.CollapseUndoOperations(g);
        }

        // ───────────── 画面 ─────────────
        void DrawEasy()
        {
            if (_avatar == null) { EditorGUILayout.HelpBox("アバターを指定してください。", MessageType.Info); return; }
            if (_anim == null || !_anim.isHuman) { EditorGUILayout.HelpBox("ヒューマノイドの Animator が見つかりません。", MessageType.Warning); return; }
            HookScene();
            if (GUIUtility.hotControl == 0) _dragGroup = -1;
            var s = Shape(false);

            // プリセット
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("プリセット（押すと、その体型の目安になります。あとから全部動かせます）", EditorStyles.miniBoldLabel);
                int col = 0;
                EditorGUILayout.BeginHorizontal();
                foreach (var p in BuiltinPresets)
                {
                    if (GUILayout.Button(p.name, GUILayout.Height(24)))
                    {
                        BeginShapeUndo("体型プリセット");
                        var sh = Shape(true);
                        Undo.RecordObject(sh, "体型プリセット");
                        sh.values.Clear();
                        foreach (var (id, v) in p.vals)
                        {
                            var c = Ctls.FirstOrDefault(x => x.id == id);
                            if (c != null) Set(sh, c, v);
                        }
                        _showOriginal = false;
                        ApplyShape();
                        EndShapeUndo();
                    }
                    if (++col % 3 == 0)
                    {
                        EditorGUILayout.EndHorizontal();
                        EditorGUILayout.BeginHorizontal();
                    }
                }
                EditorGUILayout.EndHorizontal();
                DrawEasyPresets();
            }

            // 部位
            _cat = GUILayout.Toolbar(_cat, Cats, GUILayout.Height(26));
            using (new EditorGUILayout.HorizontalScope())
            {
                _sceneHandles = GUILayout.Toggle(_sceneHandles, new GUIContent("シーンにハンドルを出す", "選んでいる部位の骨に、ドラッグで変えられる印と % を出します"), EditorStyles.miniButton);
                bool so = GUILayout.Toggle(_showOriginal, new GUIContent(_showOriginal ? "👀 元の体型を表示中（押すと戻す）" : "元の体型と比べる", "押すと、変える前の体型を表示します。もう一度押すと今の体型に戻ります"), EditorStyles.miniButton);
                if (so != _showOriginal)
                {
                    _showOriginal = so;
                    ApplyShape(_showOriginal);
                }
            }

            bool any = false;
            foreach (var c in Ctls.Where(c => c.cat == Cats[_cat]))
            {
                var targets = TargetsOf(c);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(new GUIContent(c.label, c.tip), GUILayout.Width(190));
                    if (targets.Count == 0)
                    {
                        GUILayout.Label(c.breast ? "胸のボーンが見つかりません（「ボーンごと」タブで追加できます）" : c.butt ? "お尻のボーンがありません" : "この骨がありません",
                            EditorStyles.miniLabel);
                        continue;
                    }
                    any = true;
                    float v = Get(s, c);
                    EditorGUI.BeginChangeCheck();
                    float nv = EditorGUILayout.Slider(v, c.min, c.max);
                    GUILayout.Label(c.cm ? "" : Mathf.RoundToInt(nv * 100) + "%", EditorStyles.miniLabel, GUILayout.Width(36));
                    if (EditorGUI.EndChangeCheck()) SetAndApply(c, nv);
                    if (GUILayout.Button(new GUIContent("↺", "この項目だけ元に戻す"), EditorStyles.miniButton, GUILayout.Width(22))) SetAndApply(c, c.def);
                }
            }
            if (!any) EditorGUILayout.HelpBox("この部位で動かせる骨が見つかりません。", MessageType.Info);

            GUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                var sh = s;
                bool floor = sh == null || sh.floorFix, view = sh == null || sh.viewFix, sync = sh == null || sh.syncOutfits;
                EditorGUI.BeginChangeCheck();
                floor = EditorGUILayout.ToggleLeft(new GUIContent("足を床に合わせる", "脚の長さや全体の大きさを変えても、足が床から浮いたり沈んだりしないようにします"), floor);
                view = EditorGUILayout.ToggleLeft(new GUIContent("ビューポイントを目に合わせる", "目の高さが変わったら、VRChat の視点の位置も合わせます"), view);
                sync = EditorGUILayout.ToggleLeft(new GUIContent("着せている衣装にも同じ変更をする", "MA で着せた服・髪や Bone Proxy で付けた物も、くっつく先の体の骨に合わせて動かし、服が体に合うようにします（太さの変更はアップロード時に服にも効きます）"), sync);
                if (EditorGUI.EndChangeCheck())
                {
                    var sh2 = Shape(true);
                    Undo.RecordObject(sh2, "かんたん体型");
                    sh2.floorFix = floor;
                    sh2.viewFix = view;
                    sh2.syncOutfits = sync;
                    ApplyShape();
                }
            }
            DrawFollowOptions();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("衣装を着せ直したら押す", "あとから着せた衣装の骨にも、今の体型を当て直します"))) ApplyShape();
                using (new EditorGUI.DisabledScope(s == null))
                    if (GUILayout.Button("全部元に戻す") &&
                        EditorUtility.DisplayDialog("かんたん体型", "かんたん体型で変えたところを、全部変える前に戻しますか？", "戻す", "やめる"))
                        ResetShape();
            }
            if (s != null && Ctls.Any(c => Mathf.Abs(Get(s, c) - c.def) > 1e-4f))
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    GUILayout.Label("体型を変えたら、最後にバウンズ（表示範囲）を合わせ直すと、角度によって体や服が消えるのを防げます。", EditorStyles.wordWrappedMiniLabel);
                    if (GUILayout.Button("バウンズを\n合わせ直す", GUILayout.Width(84), GUILayout.Height(32)))
                        EditorApplication.ExecuteMenuItem(KitUtil.MenuRoot + "バウンズ・明るさ統一");
                }
            EditorGUILayout.HelpBox(
                "・太さ・大きさは MA Scale Adjuster で変えます（その部分だけ。非破壊）\n" +
                "・長さは関節の位置を、頭・手・足はその骨ごとの大きさを変えます。変える前の状態はアバターの「かんたん体型の記録」に残るので、「全部元に戻す」でいつでも戻せます",
                MessageType.None);
        }

        static readonly string[] HairModeNames =
        {
            "形を保ったまま、頭の大きさに合わせる（おすすめ）",
            "大きさを変えない（体全体の大きさだけ合わせる）",
            "頭と同じだけ伸び縮み（つぶれることもある）",
        };

        /// <summary>手で骨を動かしたときに、髪・服を体に合わせる設定（全プロジェクト共通）</summary>
        void DrawFollowOptions()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("髪・服を体に付いてこさせる", EditorStyles.boldLabel);
                bool on = EditorGUILayout.ToggleLeft(new GUIContent("Armature・Neck・Head などの骨を手で動かしても、髪や服を合わせる",
                    "Inspector やシーンで骨の位置・大きさ・向きを変えたとき、MA で着せた服・髪、Bone Proxy や頭の下に付けた物も、くっつく先の体の骨に合わせて動かします。Ctrl+Z で一緒に戻ります"), BodyFollow.On);
                if (on != BodyFollow.On) BodyFollow.On = on;
                using (new EditorGUI.DisabledScope(!on))
                {
                    GUILayout.Label("首や頭の大きさを変えたときの、髪・頭のアクセ", EditorStyles.miniLabel);
                    int m = EditorGUILayout.Popup((int)BodyFollow.Mode, HairModeNames);
                    if (m != (int)BodyFollow.Mode) BodyFollow.Mode = (BodyFollow.HairMode)m;
                }
                GUILayout.Label(
                    "・Armature・Neck・Head などを全部合わせた、くっつく先の骨の最終的な位置・大きさに合わせます。髪の骨組みが体と違っても（Neck がない・Head に直接付くなど）合います\n" +
                    "・髪は縦横同じ割合で大きさを変えるので、形はくずれません。頭を縦だけ・横だけ伸ばすと、髪の端が少し頭にめり込むことがあります。そのときはシェイプキーなどで直してください\n" +
                    "・いま付けている髪の位置・大きさを「合っている」として、そこから合わせ続けます",
                    EditorStyles.wordWrappedMiniLabel);
                DrawFollowList();
            }
        }

        bool _followListOpen;
        List<BodyFollow.Unit> _followUnits;
        GameObject _followUnitsFor;
        double _followUnitsAt;

        /// <summary>見つけた髪・服と、それぞれがくっつく体の骨</summary>
        void DrawFollowList()
        {
            if (_avatar == null) return;
            double now = EditorApplication.timeSinceStartup;
            if (_followUnits == null || _followUnitsFor != _avatar || now - _followUnitsAt > 2)
            {
                try { _followUnits = BodyFollow.Describe(_avatar); }
                catch (Exception ex) { _followUnits = new List<BodyFollow.Unit>(); Debug.LogWarning("[改変キット] 髪・服をさがすところでエラー: " + ex.Message); }
                _followUnitsFor = _avatar;
                _followUnitsAt = now;
            }
            int warn = _followUnits.Count(u => !string.IsNullOrEmpty(u.warn));
            _followListOpen = EditorGUILayout.Foldout(_followListOpen,
                "見つけた髪・服（" + _followUnits.Count + " 個" + (warn > 0 ? "・注意 " + warn : "") + "）と、くっつく先の骨", true);
            if (!_followListOpen) return;
            if (_followUnits.Count == 0)
            {
                GUILayout.Label("MA で着せた服・髪、Bone Proxy、頭の下に付けた物は見つかりませんでした。", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            var tag = new GUIStyle(EditorStyles.miniBoldLabel) { richText = true };
            foreach (var u in _followUnits)
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        string color = u.hair ? "#c06000" : u.exact ? "#707070" : "#2060c0";
                        GUILayout.Label("<color=" + color + ">" + (u.hair ? "髪・頭の物" : "服など") + "</color>", tag, GUILayout.Width(64));
                        GUILayout.Label(u.KindLabel, EditorStyles.miniLabel, GUILayout.Width(72));
                        if (GUILayout.Button(new GUIContent(u.root != null ? u.name : "（なし）", "クリックでヒエラルキーで選びます"), EditorStyles.linkLabel) && u.root != null)
                        {
                            Selection.activeTransform = u.root;
                            EditorGUIUtility.PingObject(u.root);
                        }
                        GUILayout.FlexibleSpace();
                    }
                    GUILayout.Label("くっつく先：" + (string.IsNullOrEmpty(u.glue) ? "－" : u.glue) + "　／　合わせ方：" + FollowHow(u), EditorStyles.wordWrappedMiniLabel);
                    if (!string.IsNullOrEmpty(u.note)) GUILayout.Label("・" + u.note, EditorStyles.wordWrappedMiniLabel);
                    if (!string.IsNullOrEmpty(u.warn)) EditorGUILayout.HelpBox(u.warn, MessageType.Warning);
                }
            }
        }

        static string FollowHow(BodyFollow.Unit u)
        {
            if (u.exact) return "MA が体とぴったり合わせる";
            if (!u.hair) return "体と同じだけ動き、伸び縮みする";
            if (!BodyFollow.On) return "頭と同じだけ伸び縮み（付いてこさせる設定がオフ）";
            switch (BodyFollow.Mode)
            {
                case BodyFollow.HairMode.KeepShape: return "形を保ったまま、頭の大きさに合わせる";
                case BodyFollow.HairMode.KeepSize: return "大きさを変えずに、頭に付いてくる";
                default: return "頭と同じだけ伸び縮み";
            }
        }

        int _dragGroup = -1;

        /// <summary>ドラッグ1回を Undo 1回にまとめる</summary>
        void BeginShapeUndo(string name = "かんたん体型")
        {
            if (_dragGroup >= 0 && GUIUtility.hotControl != 0) return;
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(name);
            _dragGroup = Undo.GetCurrentGroup();
        }

        void EndShapeUndo()
        {
            if (_dragGroup >= 0) Undo.CollapseUndoOperations(_dragGroup);
            if (GUIUtility.hotControl == 0) _dragGroup = -1;
        }

        void SetAndApply(Ctl c, float v)
        {
            BeginShapeUndo();
            var s = Shape(true);
            Undo.RecordObject(s, "かんたん体型");
            Set(s, c, v);
            _showOriginal = false;
            ApplyShape();
            EndShapeUndo();
        }

        // ───────────── 自分のプリセット（全プロジェクト共通・JSON で人に渡せる） ─────────────
        [Serializable]
        class EasyPreset
        {
            public string name;
            public List<KaihenBodyShape.Value> values = new List<KaihenBodyShape.Value>();
            public List<BoneScale> bones = new List<BoneScale>();   // 「ボーンごと」で手で変えた大きさ（Scale Adjuster。かんたん体型の分は含まない）
        }

        [Serializable]
        class EasyPresetData
        {
            public List<EasyPreset> presets = new List<EasyPreset>();
        }

        static string EasyPresetFile => Path.Combine(Path.GetDirectoryName(PresetFile) ?? ".", "body_shape_presets.json");
        EasyPresetData _easy;
        string _easyName = "わたしの体型";

        void DrawEasyPresets()
        {
            if (_easy == null) LoadEasy();
            foreach (var p in _easy.presets.ToList())
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(p.name, EditorStyles.miniButtonLeft))
                    {
                        ApplyEasyPreset(p);
                    }
                    if (GUILayout.Button(new GUIContent("書き出し", "JSON に書き出して、人に渡せます"), EditorStyles.miniButtonMid, GUILayout.Width(56)))
                    {
                        var path = EditorUtility.SaveFilePanel("体型プリセットを書き出す", "", p.name + ".json", "json");
                        if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, JsonUtility.ToJson(p, true));
                    }
                    if (GUILayout.Button("×", EditorStyles.miniButtonRight, GUILayout.Width(22)))
                    {
                        _easy.presets.Remove(p);
                        SaveEasy();
                    }
                }
            using (new EditorGUILayout.HorizontalScope())
            {
                _easyName = EditorGUILayout.TextField(_easyName);
                if (GUILayout.Button("今の体型を保存", EditorStyles.miniButtonLeft, GUILayout.Width(96)))
                    {
                        _easy.presets.RemoveAll(x => x.name == _easyName);
                        _easy.presets.Add(CurrentAsPreset(_easyName));
                        SaveEasy();
                        ShowNotification(new GUIContent("保存しました"));
                    }
                if (GUILayout.Button(new GUIContent("読み込み", "書き出した体型プリセット（JSON）を読み込みます"), EditorStyles.miniButtonRight, GUILayout.Width(60)))
                {
                    var path = EditorUtility.OpenFilePanel("体型プリセットを読み込む", "", "json");
                    if (!string.IsNullOrEmpty(path))
                    {
                        try
                        {
                            var p = JsonUtility.FromJson<EasyPreset>(File.ReadAllText(path));
                            if (p != null && (p.values != null || p.bones != null))
                            {
                                if (p.values == null) p.values = new List<KaihenBodyShape.Value>();
                                if (p.bones == null) p.bones = new List<BoneScale>();
                                if (string.IsNullOrEmpty(p.name)) p.name = Path.GetFileNameWithoutExtension(path);
                                _easy.presets.RemoveAll(x => x.name == p.name);
                                _easy.presets.Add(p);
                                SaveEasy();
                            }
                        }
                        catch (Exception ex)
                        {
                            EditorUtility.DisplayDialog("読み込めません", ex.Message, "OK");
                        }
                    }
                }
            }
        }

        void LoadEasy()
        {
            try { _easy = File.Exists(EasyPresetFile) ? JsonUtility.FromJson<EasyPresetData>(File.ReadAllText(EasyPresetFile)) : null; }
            catch { _easy = null; }
            if (_easy == null) _easy = new EasyPresetData();
            foreach (var p in _easy.presets)
            {
                if (p.values == null) p.values = new List<KaihenBodyShape.Value>();
                if (p.bones == null) p.bones = new List<BoneScale>();
            }

            // 前の版の「ボーンごと」のプリセット（body_presets.json）を、こちらへ引っ越す
            try
            {
                var old = PresetFile;
                if (!File.Exists(old)) return;
                var data = JsonUtility.FromJson<PresetData>(File.ReadAllText(old));
                if (data != null)
                {
                    foreach (var op in data.presets)
                    {
                        if (op == null || string.IsNullOrEmpty(op.name)) continue;
                        string name = _easy.presets.Any(x => x.name == op.name) ? op.name + "（ボーンごと）" : op.name;
                        _easy.presets.Add(new EasyPreset { name = name, bones = op.bones ?? new List<BoneScale>() });
                    }
                    SaveEasy();
                }
                File.Move(old, Path.ChangeExtension(old, ".moved.json"));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[改変キット] 前の体型プリセットを引っ越せませんでした: " + ex.Message);
            }
        }

        /// <summary>今の体型（スライダーの値＋手で変えた Scale Adjuster）</summary>
        EasyPreset CurrentAsPreset(string name)
        {
            var p = new EasyPreset { name = string.IsNullOrEmpty(name) ? "体型" : name };
            var s = Shape(false);
            if (s != null) p.values = s.values.Select(v => new KaihenBodyShape.Value { id = v.id, v = v.v }).ToList();
            var seen = new HashSet<Transform>();
            if (s != null)
                foreach (var o in s.adjusters.Where(o => o.t != null))
                {
                    // かんたん体型の骨は、かんたん体型をかける前の大きさ（手で変えた分を含む）
                    seen.Add(o.t);
                    if ((o.scale - Vector3.one).sqrMagnitude > 1e-8f)
                        p.bones.Add(new BoneScale { path = KitUtil.RelativePath(o.t, _avatar.transform), scale = o.scale });
                }
            foreach (var a in _avatar.GetComponentsInChildren<ModularAvatarScaleAdjuster>(true))
                if (!seen.Contains(a.transform))
                    p.bones.Add(new BoneScale { path = KitUtil.RelativePath(a.transform, _avatar.transform), scale = a.Scale });
            return p;
        }

        void ApplyEasyPreset(EasyPreset p)
        {
            BeginShapeUndo("体型プリセット");
            var sh = Shape(true);
            Undo.RecordObject(sh, "体型プリセット");
            sh.values = (p.values ?? new List<KaihenBodyShape.Value>()).Select(v => new KaihenBodyShape.Value { id = v.id, v = v.v }).ToList();
            int missing = 0;
            if (p.bones != null && p.bones.Count > 0)
            {
                var map = new Dictionary<Transform, Vector3>();
                foreach (var b in p.bones)
                {
                    var t = _avatar.transform.Find(b.path);
                    if (t == null) missing++;
                    else map[t] = b.scale;
                }
                // かんたん体型の骨は「かける前の大きさ」を、それ以外は Scale Adjuster をそのまま
                foreach (var o in sh.adjusters.Where(o => o.t != null))
                {
                    o.scale = map.TryGetValue(o.t, out var v) ? v : Vector3.one;
                    if ((o.scale - Vector3.one).sqrMagnitude > 1e-8f) o.existed = true;
                }
                foreach (var a in _avatar.GetComponentsInChildren<ModularAvatarScaleAdjuster>(true))
                    if (!map.ContainsKey(a.transform) && !EasyManages(a.transform)) SetScale(a.transform, Vector3.one);
                foreach (var kv in map)
                    if (!EasyManages(kv.Key)) SetScale(kv.Key, kv.Value);
            }
            _showOriginal = false;
            ApplyShape();
            EndShapeUndo();
            if (missing > 0) ShowNotification(new GUIContent("見つからないボーンが " + missing + " 個ありました"));
        }

        void SaveEasy()
        {
            try { File.WriteAllText(EasyPresetFile, JsonUtility.ToJson(_easy, true)); }
            catch (Exception ex) { Debug.LogWarning("[改変キット] 体型プリセットを保存できません: " + ex.Message); }
        }

        // ───────────── シーンのハンドル ─────────────
        void HookScene()
        {
            if (_shapeHooked) return;
            SceneView.duringSceneGui += OnSceneShape;
            _shapeHooked = true;
        }

        // "元の体型と比べる" puts the original bones back in the scene: show the shape again before a save, Play or upload
        void OnEnable() => KitPreview.EndAll += EndCompare;

        void OnDisable()
        {
            KitPreview.EndAll -= EndCompare;
            EndCompare();
        }

        void EndCompare()
        {
            if (!_showOriginal) return;
            _showOriginal = false;
            if (_avatar != null) ApplyShape();
            Repaint();
        }

        void OnDestroy()
        {
            if (_shapeHooked) SceneView.duringSceneGui -= OnSceneShape;
            _shapeHooked = false;
        }

        void OnSceneShape(SceneView sv)
        {
            if (this == null || _tab != 0 || !_sceneHandles || _avatar == null || _anim == null || !_anim.isHuman) return;
            if (GUIUtility.hotControl == 0) _dragGroup = -1;
            var s = Shape(false);
            var style = new GUIStyle(EditorStyles.miniBoldLabel) { normal = { textColor = Color.white }, alignment = TextAnchor.MiddleCenter };
            var bg = new GUIStyle(EditorStyles.helpBox);
            foreach (var c in Ctls.Where(c => c.cat == Cats[_cat]))
            {
                var targets = TargetsOf(c);
                if (targets.Count == 0) continue;
                // 左右がある物は、アバターの左側（画面の右）に1つだけ出す
                var t = targets[0];
                var pos = t.position;
                if (c.kind == Kind.Length)
                {
                    var next = NextJoint(t);
                    if (next != null) pos = (t.position + next.position) * 0.5f;
                }
                float size = HandleUtility.GetHandleSize(pos) * 0.12f;
                float v = Get(s, c);
                Handles.color = c.kind == Kind.Length ? new Color(0.3f, 0.8f, 1f) : c.kind == Kind.BoneScale ? new Color(1f, 0.8f, 0.3f) : new Color(0.4f, 1f, 0.5f);
                EditorGUI.BeginChangeCheck();
                float nv;
                if (c.cm)
                {
                    var dir = c.kind == Kind.Raise ? _avatar.transform.up : _avatar.transform.right * Mathf.Sign(Vector3.Dot(t.position - _avatar.transform.position, _avatar.transform.right));
                    var p0 = pos - dir * v * 0.01f;
                    var p1 = Handles.Slider(pos, dir, size, Handles.SphereHandleCap, 0.001f);
                    nv = Vector3.Dot(p1 - p0, dir) * 100f;
                }
                else nv = Handles.ScaleValueHandle(v, pos, Quaternion.LookRotation(sv.camera.transform.forward, sv.camera.transform.up), size * 8f, Handles.SphereHandleCap, 0.01f);
                if (EditorGUI.EndChangeCheck()) SetAndApply(c, Mathf.Clamp(nv, c.min, c.max));
                string txt = c.label.Split('（')[0] + " " + (c.cm ? nv.ToString("+0.0;-0.0;0") + "cm" : Mathf.RoundToInt(v * 100) + "%");
                Handles.Label(pos + sv.camera.transform.up * size * 2.2f, txt, bg);
            }
        }
    }
}
#endif
