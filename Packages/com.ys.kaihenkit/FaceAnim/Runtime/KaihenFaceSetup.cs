using System;
using System.Collections.Generic;
using UnityEngine;

namespace KaihenKit.FaceAnim
{
    /// <summary>表情メニュー作成の設定（あとから開いて直せるように保存しておく）。アップロードには含まれない。</summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("改変キット/表情メニュー作成の設定")]
    public class KaihenFaceSetup : MonoBehaviour, VRC.SDKBase.IEditorOnly
    {
        [Serializable]
        public class Combo
        {
            public int left = 1;
            public int right = 1;
            public AnimationClip clip;
        }

        [Serializable]
        public class Pattern
        {
            public string name = "通常";
            public AnimationClip idle;
            // 1:Fist 2:Open 3:Point 4:Peace 5:RockNRoll 6:Gun 7:ThumbsUp（0 は使わない）
            public AnimationClip[] left = new AnimationClip[8];
            public AnimationClip[] right = new AnimationClip[8];
            public List<Combo> combos = new List<Combo>();
            public Texture2D icon;
        }

        /// <summary>この表情のときの、まばたきの閉じ具合の上限（0〜1。1 = いつもどおり閉じる）</summary>
        [Serializable]
        public class BlinkLimit
        {
            public AnimationClip clip;
            [Range(0, 1)] public float max = 1f;
            public bool off;              // この表情ではまばたきしない
            public bool useKey;           // the blink key's value with the eyes closed is set directly (key), not from max
            [Range(0, 100)] public float key = 100f;
        }

        /// <summary>The blink key's value (0-100) with the eyes closed in this expression, when it was set directly with the bar</summary>
        public bool BlinkKey(AnimationClip clip, out float key)
        {
            key = 100f;
            if (clip == null || blinkLimits == null) return false;
            foreach (var b in blinkLimits)
                if (b != null && b.clip == clip)
                {
                    if (!b.useKey) return false;
                    key = Mathf.Clamp(b.key, 0f, 100f);
                    return true;
                }
            return false;
        }

        public float BlinkMax(AnimationClip clip)
        {
            if (clip == null || blinkLimits == null) return 1f;
            foreach (var b in blinkLimits)
                if (b != null && b.clip == clip) return b.off ? 0f : Mathf.Clamp01(b.max);
            return 1f;
        }

        /// <summary>この表情でまばたきするか（チェックボックス）</summary>
        public bool BlinkOn(AnimationClip clip)
        {
            if (clip == null || blinkLimits == null) return true;
            foreach (var b in blinkLimits)
                if (b != null && b.clip == clip) return !b.off;
            return true;
        }

        /// <summary>スライダーの値（まばたきしない設定でも、上限の値は残しておく）</summary>
        public float BlinkSlider(AnimationClip clip)
        {
            if (clip == null || blinkLimits == null) return 1f;
            foreach (var b in blinkLimits)
                if (b != null && b.clip == clip) return Mathf.Clamp01(b.max);
            return 1f;
        }

        /// <summary>Per-expression lip sync choice (overrides the automatic one)</summary>
        [Serializable]
        public class LipSetting
        {
            public AnimationClip clip;
            public bool stop;             // true: この表情のあいだは口パクしない
        }

        /// <summary>The per-expression choice, or null when it is automatic</summary>
        public bool? LipStop(AnimationClip clip)
        {
            if (clip == null || lipSettings == null) return null;
            foreach (var l in lipSettings)
                if (l != null && l.clip == clip) return l.stop;
            return null;
        }

        /// <summary>Whether lip sync stops during this expression (automatic: only expressions that move the mouth)</summary>
        public bool StopsMouth(AnimationClip clip, bool movesMouth) => LipStop(clip) ?? (stopMouth && movesMouth);

        /// <summary>Some expression may stop lip sync (then the others must turn it back on)</summary>
        public bool AnyLipStop()
        {
            if (stopMouth) return true;
            if (lipSettings == null) return false;
            foreach (var l in lipSettings)
                if (l != null && l.clip != null && l.stop) return true;
            return false;
        }

        [Serializable]
        public class MenuFace
        {
            public string name = "表情";
            public AnimationClip clip;
            public Texture2D icon;
        }

        public List<Pattern> patterns = new List<Pattern> { new Pattern() };
        public bool separateHands;
        public List<MenuFace> menuFaces = new List<MenuFace>();

        public float transition = 0.1f;
        public int handPriority;          // 0: 右手優先 1: 左手優先
        public bool priorityMenu;         // ゲーム内のメニューでも優先する手を切り替えられる
        public bool fistWeight = true;    // Fist は握り具合で強さが変わる
        public bool stopBlink = true;     // （前の版の設定。今は blinkMode を使う）
        public int blinkMode = 2;         // 0: VRChat のまま 1: 目を動かす表情では止める 2: 表情ごとに上限を決める
        public string blinkShape = "";    // まばたきのシェイプキー（空なら自動）
        public bool mmdOff = true;        // MMD ワールドでは、表情とまばたきのレイヤーを止める（ダンスの表情を優先）
        public List<BlinkLimit> blinkLimits = new List<BlinkLimit>();
        public bool blinkCutOpen = true;  // keys that open the eyes wider (eye enlarge...) go to 0 while a blink closes the eyes
        public List<string> blinkCutAdd = new List<string>();   // such keys picked by hand
        public List<string> blinkCutSkip = new List<string>();  // found ones the user turned off
        public bool stopMouth = true;     // 口を動かす表情では、口パク（リップシンク）を止める
        public List<LipSetting> lipSettings = new List<LipSetting>(); // 表情ごとに口パクする / しないを決めた物
        public int writeDefaults;         // 0: 自動 1: ON 2: OFF
        public bool includeFxFaceKeys = true; // 元の FX の表情で動くシェイプキーも上書きする
        public string menuName = "表情";
        public bool menuIcons = true;

        public RuntimeAnimatorController generated;
        public bool generatedBlink;       // 作った物にまばたきのレイヤーがある（アップロード時に VRChat のまばたきを切る）
    }
}
