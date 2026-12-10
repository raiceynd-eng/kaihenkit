// MMD ワールドで表情が動かない原因を調べる（ウィンドウの表示用。直すのはアップロード時の MmdPlugin）
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace KaihenKit.FaceAnim
{
    public static class MmdCheck
    {
        /// <summary>Shape key names MMD worlds commonly drive</summary>
        public static readonly HashSet<string> Names = new HashSet<string>(MmdMorphs.All.Select(d => d.name).Concat(new[]
        {
            "ウィンク２", "ｳｨﾝｸ２右", "ウィンク２右", "はちゅ目", "星目", "はぁと", "瞳大", "目尻広", "恐ろしい子！", "ハイライト消", "映り込み消", "喜び", "わぉ?!", "なぬ！",
            "あ２", "い２", "う２", "え２", "お２", "▲", "∧", "□", "ワ", "ぺろっ", "てへぺろ", "口角上げ", "口角下げ", "口横広げ", "にっこり", "にこり", "前", "涙", "青ざめ", "がーん",
        }));

        public class Report
        {
            public SkinnedMeshRenderer face;
            public string facePath;
            public int mmdKeys;               // MMD key names on the face mesh
            public List<string> faceLayers = new List<string>();    // FX layers that move the face (controller › layer)
            public List<string> tracking = new List<string>();      // lip sync / blink using MMD keys themselves
            public ModularAvatarVRChatSettings maOff;               // MA "MMD world support" turned off
            public Component aaoOff;                                // AAO Trace and Optimize without MMD compatibility
        }

        public static Report Run(GameObject avatar)
        {
            var r = new Report();
            if (avatar == null) return r;
            r.face = KitUtil.FindFaceMesh(avatar);
            if (r.face != null)
            {
                r.facePath = AnimationUtility.CalculateTransformPath(r.face.transform, avatar.transform);
                var m = r.face.sharedMesh;
                if (m != null) r.mmdKeys = Enumerable.Range(0, m.blendShapeCount).Count(i => Names.Contains(m.GetBlendShapeName(i)));
            }

            // FX controllers: the avatar's own and those Modular Avatar merges into FX
            var ctrls = new List<(RuntimeAnimatorController c, Transform at)>();
            var d = avatar.GetComponent<VRCAvatarDescriptor>();
            if (d != null && d.baseAnimationLayers != null)
                foreach (var l in d.baseAnimationLayers)
                    if (l.type == VRCAvatarDescriptor.AnimLayerType.FX && !l.isDefault && l.animatorController != null) ctrls.Add((l.animatorController, avatar.transform));
            foreach (var ma in avatar.GetComponentsInChildren<ModularAvatarMergeAnimator>(true))
                if (ma.layerType == VRCAvatarDescriptor.AnimLayerType.FX && ma.animator != null && !UnderEditorOnly(ma.transform))
                    ctrls.Add((ma.animator, ma.pathMode == MergeAnimatorPathMode.Relative ? (ma.relativePathRoot.Get(ma)?.transform ?? ma.transform) : avatar.transform));
            foreach (var (c, at) in ctrls)
            {
                var ac = c as AnimatorController;
                if (ac == null && c is AnimatorOverrideController oc) ac = oc.runtimeAnimatorController as AnimatorController;
                if (ac == null) continue;
                string prefix = r.face != null ? AnimationUtility.CalculateTransformPath(r.face.transform, at) : null;
                foreach (var layer in ac.layers)
                    if (layer.stateMachine != null && LayerMovesFace(layer.stateMachine, prefix))
                        r.faceLayers.Add(c.name + " › " + layer.name);
            }

            if (d != null)
            {
                if (d.lipSync == VRC.SDKBase.VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShape && d.VisemeBlendShapes != null)
                    foreach (var v in d.VisemeBlendShapes.Distinct())
                        if (!string.IsNullOrEmpty(v) && Names.Contains(v)) r.tracking.Add("口パク：" + v);
                var el = d.customEyeLookSettings;
                if (el.eyelidType == VRCAvatarDescriptor.EyelidType.Blendshapes && el.eyelidsSkinnedMesh != null && el.eyelidsSkinnedMesh.sharedMesh != null && el.eyelidsBlendshapes != null)
                {
                    var em = el.eyelidsSkinnedMesh.sharedMesh;
                    foreach (var i in el.eyelidsBlendshapes)
                        if (i >= 0 && i < em.blendShapeCount && Names.Contains(em.GetBlendShapeName(i))) r.tracking.Add("まぶた：" + em.GetBlendShapeName(i));
                }
            }

            r.maOff = avatar.GetComponentsInChildren<ModularAvatarVRChatSettings>(true).FirstOrDefault(s => !s.MMDWorldSupport);
            foreach (var c in avatar.GetComponentsInChildren<Component>(true))
            {
                if (c == null || c.GetType().Name != "TraceAndOptimize") continue;
                var p = new SerializedObject(c).FindProperty("mmdWorldCompatibility");
                if (p != null && !p.boolValue) r.aaoOff = c;
            }
            return r;
        }

        static bool UnderEditorOnly(Transform t)
        {
            for (; t != null; t = t.parent) if (t.CompareTag("EditorOnly")) return true;
            return false;
        }

        static bool LayerMovesFace(AnimatorStateMachine sm, string facePath)
        {
            foreach (var cs in sm.states)
                if (cs.state != null && MotionMovesFace(cs.state.motion, facePath)) return true;
            foreach (var csm in sm.stateMachines)
                if (csm.stateMachine != null && LayerMovesFace(csm.stateMachine, facePath)) return true;
            return false;
        }

        static bool MotionMovesFace(Motion m, string facePath)
        {
            if (m is AnimationClip c)
                return AnimationUtility.GetCurveBindings(c).Any(b => IsFaceBinding(b, facePath));
            if (m is BlendTree bt)
                return bt.children.Any(ch => MotionMovesFace(ch.motion, facePath));
            return false;
        }

        /// <summary>A shape key curve on the face mesh, or on an MMD key of any mesh</summary>
        public static bool IsFaceBinding(EditorCurveBinding b, string facePath)
        {
            if (b.type != typeof(SkinnedMeshRenderer) || !b.propertyName.StartsWith("blendShape.", System.StringComparison.Ordinal)) return false;
            return (facePath != null && b.path == facePath) || Names.Contains(b.propertyName.Substring(11));
        }
    }
}
#endif
