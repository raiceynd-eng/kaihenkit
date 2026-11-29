#if KAIHEN_NDMF
using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

[assembly: ExportsPlugin(typeof(KaihenKit.MenuTools.MenuHiderPlugin))]

namespace KaihenKit.MenuTools
{
    /// <summary>
    /// アップロード（と Play）時に、KaihenMenuHider の設定を複製したアバターにだけ適用する。
    /// シーンのオブジェクトやメニューのアセットは変更しない。
    /// </summary>
    public class MenuHiderPlugin : Plugin<MenuHiderPlugin>
    {
        public override string QualifiedName => "com.ys.kaihenkit.menu-hider";
        public override string DisplayName => "改変キット: メニュー非表示";

        /// <summary>プレビュー用のビルド中は何もしない（隠した物も一覧に出すため）</summary>
        internal static bool PreviewMode;

        protected override void Configure()
        {
            // ギミックごと外す：MA が読み込む前に消せば、メニューもパラメータも作られない
            InPhase(BuildPhase.Resolving)
                .BeforePlugin("nadena.dev.modular-avatar")
                .Run("Remove disabled gimmicks", ctx =>
                {
                    if (PreviewMode) return;
                    var h = ctx.AvatarRootObject.GetComponent<KaihenMenuHider>();
                    if (h == null || h.removedObjects == null) return;
                    foreach (var go in h.removedObjects.Where(g => g != null).ToList())
                    {
                        if (go == ctx.AvatarRootObject) continue;
                        if (!go.transform.IsChildOf(ctx.AvatarRootTransform)) continue;
                        Object.DestroyImmediate(go);
                    }
                });

            // メニューから隠す：MA がメニューを組み立て終わった後に、複製を作って項目を抜く
            InPhase(BuildPhase.Optimizing)
                .AfterPlugin("nadena.dev.modular-avatar")
                .BeforePlugin("com.anatawa12.avatar-optimizer")
                .Run("Hide menu items", ctx =>
                {
                    var h = ctx.AvatarRootObject.GetComponent<KaihenMenuHider>();
                    if (h == null) return;
                    if (!PreviewMode && h.hiddenPaths != null && h.hiddenPaths.Count > 0)
                    {
                        var desc = ctx.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
                        if (desc != null && desc.expressionsMenu != null)
                        {
                            var created = new List<VRCExpressionsMenu>();
                            var hidden = new HashSet<string>(h.hiddenPaths.Where(p => !string.IsNullOrEmpty(p)));
                            desc.expressionsMenu = MenuLogic.CloneFiltered(desc.expressionsMenu, hidden, created, out _);
                            foreach (var m in created) ctx.AssetSaver.SaveAsset(m);
                        }
                    }
                    Object.DestroyImmediate(h);
                });
        }
    }
}
#endif
