// MMD 用シェイプキーの一覧と、アバターのキーからの自動の当てはめ
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace KaihenKit.FaceAnim
{
    public static class MmdMorphs
    {
        public class Def
        {
            public string name, group, tip;
            public string[] keys;   // lower-case parts of avatar key names, best first
            public int viseme = -1; // VRChat viseme index (aa = 10, e = 11, ih = 12, oh = 13, ou = 14)
            public bool blink;      // the avatar's blink key
            public int side;        // -1 left only, 1 right only
        }

        public static readonly Def[] All =
        {
            new Def { name = "まばたき", group = "目", tip = "両目を閉じる", blink = true, keys = new[] { "まばたき", "blink", "eye_close", "eyeclose", "eyes_close", "close_eye", "目閉じ" } },
            new Def { name = "笑い", group = "目", tip = "笑った目（にっこり閉じる）", keys = new[] { "笑い", "eye_smile", "smile_eye", "eye_joy", "eye_happy", "eye_laugh", "joy" } },
            new Def { name = "ウィンク", group = "目", tip = "左目を閉じる", side = -1, keys = new[] { "ウィンク", "wink_l", "wink.l", "winkl", "eye_close_l", "eye_close.l", "blink_l", "blink.l", "close_l", "wink" } },
            new Def { name = "ウィンク右", group = "目", tip = "右目を閉じる", side = 1, keys = new[] { "ウィンク右", "wink_r", "wink.r", "winkr", "eye_close_r", "eye_close.r", "blink_r", "blink.r", "close_r", "wink" } },
            new Def { name = "なごみ", group = "目", tip = "なごんだ目（＝＝）", keys = new[] { "なごみ", "nagomi", "eye_relax", "eye_calm" } },
            new Def { name = "はぅ", group = "目", tip = "＞＜の目", keys = new[] { "はぅ", "hau", "><", "＞＜", "eye_x", "eye_squeeze" } },
            new Def { name = "びっくり", group = "目", tip = "見開いた目", keys = new[] { "びっくり", "surprise", "eye_wide", "eye_open", "odoroki" } },
            new Def { name = "じと目", group = "目", tip = "半目", keys = new[] { "じと目", "jito", "eye_half", "halfclose", "half_close", "eye_sleepy" } },
            new Def { name = "瞳小", group = "目", tip = "瞳を小さく", keys = new[] { "瞳小", "pupil_small", "iris_small", "hitomi_small", "eye_small" } },
            new Def { name = "あ", group = "口", tip = "口「あ」", viseme = 10, keys = new[] { "あ", "mouth_a", "vrc.v_aa", "v_aa" } },
            new Def { name = "い", group = "口", tip = "口「い」", viseme = 12, keys = new[] { "い", "mouth_i", "vrc.v_ih", "v_ih" } },
            new Def { name = "う", group = "口", tip = "口「う」", viseme = 14, keys = new[] { "う", "mouth_u", "vrc.v_ou", "v_ou" } },
            new Def { name = "え", group = "口", tip = "口「え」", viseme = 11, keys = new[] { "え", "mouth_e", "vrc.v_e", "v_e" } },
            new Def { name = "お", group = "口", tip = "口「お」", viseme = 13, keys = new[] { "お", "mouth_o", "vrc.v_oh", "v_oh" } },
            new Def { name = "にやり", group = "口", tip = "口角を上げる", keys = new[] { "にやり", "mouth_smile", "smile_mouth", "mouth_joy", "niyari", "mouth_happy" } },
            new Def { name = "ω", group = "口", tip = "ω の口", keys = new[] { "ω", "omega", "mouth_cat", "mouth_neko", "cat_mouth" } },
            new Def { name = "ん", group = "口", tip = "口を閉じる「ん」", keys = new[] { "ん", "mouth_n", "mouth_close", "mouth_shut", "mouth_closed" } },
            new Def { name = "真面目", group = "眉", tip = "きりっとした眉", keys = new[] { "真面目", "brow_serious", "eyebrow_serious", "majime", "brow_straight" } },
            new Def { name = "困る", group = "眉", tip = "困り眉", keys = new[] { "困る", "brow_sad", "eyebrow_sad", "brow_trouble", "brow_worried", "komaru" } },
            new Def { name = "怒り", group = "眉", tip = "怒り眉", keys = new[] { "怒り", "brow_angry", "eyebrow_angry", "brow_anger", "ikari" } },
            new Def { name = "上", group = "眉", tip = "眉を上げる", keys = new[] { "brow_up", "eyebrow_up", "brow_raise", "眉上" } },
            new Def { name = "下", group = "眉", tip = "眉を下げる", keys = new[] { "brow_down", "eyebrow_down", "眉下" } },
            new Def { name = "照れ", group = "その他", tip = "頬を赤く", keys = new[] { "照れ", "blush", "tere", "赤面", "頬染", "cheek_red", "cheek_blush" } },
        };

        static bool IsRight(string n) => n.EndsWith("_r") || n.EndsWith(".r") || n.EndsWith("_right") || n.Contains("right") || n.Contains("右");
        static bool IsLeft(string n) => n.EndsWith("_l") || n.EndsWith(".l") || n.EndsWith("_left") || n.Contains("left") || n.Contains("左");

        /// <summary>Best avatar key for an MMD key (empty if none fits). The MMD key itself counts as already there, so it is not chosen</summary>
        public static string Guess(Def d, SkinnedMeshRenderer face, GameObject avatar)
        {
            if (face == null || face.sharedMesh == null) return "";
            var mesh = face.sharedMesh;
            var names = Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName).ToList();
            var desc = avatar != null ? avatar.GetComponent<VRCAvatarDescriptor>() : null;
            if (d.viseme >= 0 && desc != null && desc.VisemeSkinnedMesh == face && desc.VisemeBlendShapes != null && desc.VisemeBlendShapes.Length > d.viseme)
            {
                var v = desc.VisemeBlendShapes[d.viseme];
                if (!string.IsNullOrEmpty(v) && names.Contains(v)) return v;
            }
            if (d.blink && desc != null)
            {
                var el = desc.customEyeLookSettings;
                if (el.eyelidsSkinnedMesh == face && el.eyelidsBlendshapes != null && el.eyelidsBlendshapes.Length > 0 &&
                    el.eyelidsBlendshapes[0] >= 0 && el.eyelidsBlendshapes[0] < names.Count)
                    return names[el.eyelidsBlendshapes[0]];
            }
            foreach (var k in d.keys)
            {
                if (k == d.name) continue;
                foreach (var n in names)
                {
                    if (n == d.name) continue;
                    string l = n.ToLowerInvariant();
                    int at = l.IndexOf(k, StringComparison.Ordinal);
                    if (at < 0) continue;
                    // whole words only for latin keys: "mouth_w" must not take "Mouth_Wide"
                    int end = at + k.Length;
                    if (end < l.Length && l[end] >= 'a' && l[end] <= 'z' && k[k.Length - 1] >= 'a' && k[k.Length - 1] <= 'z') continue;
                    if (d.side < 0 && IsRight(l)) continue;
                    if (d.side > 0 && IsLeft(l)) continue;
                    if (d.side == 0 && (IsLeft(l) || IsRight(l)) && !k.Contains("_l") && !k.Contains("_r")) continue;
                    // one-character keys (あ, い …) only as the whole name
                    if (k.Length == 1 && n != k) continue;
                    return n;
                }
            }
            return "";
        }

        /// <summary>The rows for every MMD key, guessed from the avatar</summary>
        public static List<KaihenMmdSetup.Morph> AutoRows(SkinnedMeshRenderer face, GameObject avatar)
        {
            return All.Select(d => new KaihenMmdSetup.Morph { mmd = d.name, source = Guess(d, face, avatar), weight = 1f }).ToList();
        }

        public static Def Find(string mmd) => All.FirstOrDefault(d => d.name == mmd);
    }
}
#endif
