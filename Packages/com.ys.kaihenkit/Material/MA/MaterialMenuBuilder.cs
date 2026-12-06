// マテリアル：ゲーム内で切り替えるメニューを、Modular Avatar の Menu Item と Material Setter で作る
// （Modular Avatar とアバター用の VRChat SDK があるときだけ読み込まれる）
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Ctl = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

namespace KaihenKit.MaterialTool
{
    [InitializeOnLoad]
    static class MaterialMenuBuilder
    {
        static MaterialMenuBuilder()
        {
            MaterialMenuBridge.Build = Build;
        }

        /// <summary>
        /// Submenu with one toggle per option, all on one parameter (value = option index).
        /// Each toggle carries a Material Setter, so MA swaps the materials while that option is chosen.
        /// </summary>
        static GameObject Build(MatMenuSpec spec)
        {
            var root = new GameObject(spec.name);
            Undo.RegisterCreatedObjectUndo(root, "ゲーム内で切替");
            root.transform.SetParent(spec.parent, false);
            Undo.AddComponent<ModularAvatarMenuInstaller>(root);
            var sub = Undo.AddComponent<ModularAvatarMenuItem>(root);
            sub.label = spec.name;
            sub.MenuSource = SubmenuSource.Children;
            sub.Control = new Ctl { name = spec.name, type = Ctl.ControlType.SubMenu };
            EditorUtility.SetDirty(sub);

            for (int i = 0; i < spec.options.Count; i++)
            {
                var opt = spec.options[i];
                var go = new GameObject(opt.name);
                Undo.RegisterCreatedObjectUndo(go, "ゲーム内で切替");
                go.transform.SetParent(root.transform, false);
                var item = Undo.AddComponent<ModularAvatarMenuItem>(go);
                item.label = opt.name;
                item.isSynced = true;
                item.isSaved = spec.saved;
                item.isDefault = opt.isDefault;
                item.Control = new Ctl
                {
                    name = opt.name, type = Ctl.ControlType.Toggle, value = i,
                    parameter = new Ctl.Parameter { name = spec.param },
                };
                EditorUtility.SetDirty(item);
                if (opt.sets.Count == 0) continue;
                var setter = Undo.AddComponent<ModularAvatarMaterialSetter>(go);
                setter.Objects = opt.sets.Where(s => s.renderer != null).Select(s =>
                {
                    var r = new AvatarObjectReference();
                    r.Set(s.renderer.gameObject);
                    return new MaterialSwitchObject { Object = r, Material = s.material, MaterialIndex = s.index };
                }).ToList();
                EditorUtility.SetDirty(setter);
            }
            return root;
        }
    }
}
#endif
