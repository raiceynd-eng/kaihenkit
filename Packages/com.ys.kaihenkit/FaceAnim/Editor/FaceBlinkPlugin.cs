// アップロード（と Play）時、表情アニメーターがまばたきを作っていれば、VRChat 標準のまばたきだけを切る（複製したアバターだけ。目線の動きはそのまま）
#if KAIHEN_NDMF
using nadena.dev.ndmf;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

[assembly: ExportsPlugin(typeof(KaihenKit.FaceAnim.FaceBlinkPlugin))]

namespace KaihenKit.FaceAnim
{
    public class FaceBlinkPlugin : Plugin<FaceBlinkPlugin>
    {
        public override string QualifiedName => "com.ys.kaihenkit.face-blink";
        public override string DisplayName => "改変キット: まばたき";

        protected override void Configure()
        {
            InPhase(BuildPhase.Transforming)
                .Run("Use KaihenKit blink", ctx =>
                {
                    var s = ctx.AvatarRootObject.GetComponentInChildren<KaihenFaceSetup>(true);
                    if (s == null || s.blinkMode != 2 || !s.generatedBlink || s.generated == null) return;
                    // EditorOnly にしてある（使っていない）なら何もしない
                    for (var t = s.transform; t != null; t = t.parent)
                        if (t.CompareTag("EditorOnly")) return;
                    var d = ctx.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
                    if (d == null) return;
                    var el = d.customEyeLookSettings;
                    if (el.eyelidType != VRCAvatarDescriptor.EyelidType.Blendshapes || el.eyelidsBlendshapes == null || el.eyelidsBlendshapes.Length == 0) return;
                    var arr = (int[])el.eyelidsBlendshapes.Clone();
                    arr[0] = -1; // まばたき（上を見る・下を見るはそのまま）
                    el.eyelidsBlendshapes = arr;
                    d.customEyeLookSettings = el;
                });
        }
    }
}
#endif
