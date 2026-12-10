// アップロード（と Play）時の MMD 対応（複製したアバターだけ。元のファイルは変えない）
// ・顔メッシュのコピーに、MMD 用のシェイプキー（あ・まばたき …）を、アバターのキーから作って足す
// ・MMD ワールドが動かすのはアバター直下の「Body」なので、顔メッシュをそこへ置く（アニメーションの参照は NDMF が付け替える）
// ・顔を動かす FX レイヤーを、MMD ワールドでは止める（MA MMD Layer Control）
#if KAIHEN_NDMF
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

[assembly: ExportsPlugin(typeof(KaihenKit.FaceAnim.MmdPlugin))]

namespace KaihenKit.FaceAnim
{
    public class MmdPlugin : Plugin<MmdPlugin>
    {
        public override string QualifiedName => "com.ys.kaihenkit.mmd";
        public override string DisplayName => "改変キット: MMD 対応";

        class State
        {
            public KaihenMmdSetup setup;
            public List<KaihenMmdSetup.Morph> morphs;
            public bool faceAsBody, stopFaceLayers;
        }

        protected override void Configure()
        {
            // Read the settings early (the component is editor-only)
            InPhase(BuildPhase.Resolving)
                .Run("Read KaihenKit MMD settings", ctx =>
                {
                    var s = ctx.AvatarRootObject.GetComponentInChildren<KaihenMmdSetup>(true);
                    if (s == null) return;
                    for (var t = s.transform; t != null; t = t.parent)
                        if (t.CompareTag("EditorOnly")) return;
                    var st = ctx.GetState<State>();
                    st.setup = s;
                    st.morphs = s.morphs.Select(m => new KaihenMmdSetup.Morph { mmd = m.mmd, source = m.source, weight = m.weight }).ToList();
                    st.faceAsBody = s.faceAsBody;
                    st.stopFaceLayers = s.stopFaceLayers;
                });

            // The avatar's own face layers: before Modular Avatar sets up its MMD relay
            InPhase(BuildPhase.Transforming)
                .BeforePlugin("nadena.dev.modular-avatar")
                .WithRequiredExtension(typeof(AnimatorServicesContext), seq =>
                {
                    seq.Run("Stop face layers in MMD worlds", ctx =>
                    {
                        var st = ctx.GetState<State>();
                        if (st.morphs == null || !st.stopFaceLayers) return;
                        var face = KitUtil.FindFaceMesh(ctx.AvatarRootObject);
                        if (face == null) return;
                        var asc = ctx.Extension<AnimatorServicesContext>();
                        string facePath = asc.ObjectPathRemapper.GetVirtualPathForObject(face.gameObject);
                        if (!asc.ControllerContext.Controllers.TryGetValue(VRCAvatarDescriptor.AnimLayerType.FX, out var fx) || fx == null) return;
                        foreach (var layer in fx.Layers)
                        {
                            var sm = layer.StateMachine;
                            if (sm == null || Items(sm, "Behaviours").Any(b => b is ModularAvatarMMDLayerControl)) continue;
                            if (!sm.AllStates().Any(st2 => st2.Motion != null && MovesFace(st2.Motion, facePath))) continue;
                            var ctl = ScriptableObject.CreateInstance<ModularAvatarMMDLayerControl>();
                            ctl.DisableInMMDMode = true;
                            AddItem(sm, "Behaviours", ctl);
                        }
                    });
                });

            // After Modular Avatar: add the MMD keys and put the face at "Body"
            InPhase(BuildPhase.Transforming)
                .AfterPlugin("nadena.dev.modular-avatar")
                .WithRequiredExtension(typeof(AnimatorServicesContext), seq =>
                {
                    seq.Run("Add MMD shape keys", ctx =>
                    {
                        var st = ctx.GetState<State>();
                        if (st.morphs == null) return;
                        var root = ctx.AvatarRootObject;
                        var face = KitUtil.FindFaceMesh(root);
                        if (face == null || face.sharedMesh == null) return;

                        var mesh = AddMorphs(face.sharedMesh, st.morphs);
                        if (mesh != null)
                        {
                            ctx.AssetSaver.SaveAsset(mesh);
                            face.sharedMesh = mesh;
                        }

                        if (st.faceAsBody && (face.transform.parent != root.transform || face.name != "Body"))
                        {
                            var rm = ctx.Extension<AnimatorServicesContext>().ObjectPathRemapper;
                            var other = root.transform.Find("Body");
                            if (other != null && other != face.transform) other.name = UniqueName(root.transform, "Body_KaihenKit");
                            face.transform.SetParent(root.transform, true);
                            face.name = "Body";
                            rm.ClearCache();
                        }
                    });
                });
        }

        static string UniqueName(Transform parent, string name)
        {
            string n = name;
            for (int i = 2; parent.Find(n) != null; i++) n = name + "_" + i;
            return n;
        }

        // NDMF keeps these lists as ImmutableList; read and extend them by reflection so this assembly
        // does not need its own reference to System.Collections.Immutable
        static IEnumerable<object> Items(object owner, string prop)
        {
            var v = owner.GetType().GetProperty(prop)?.GetValue(owner) as System.Collections.IEnumerable;
            return v != null ? v.Cast<object>() : Enumerable.Empty<object>();
        }

        static void AddItem(object owner, string prop, object item)
        {
            var p = owner.GetType().GetProperty(prop);
            var list = p.GetValue(owner);
            var added = list.GetType().GetMethod("Add").Invoke(list, new[] { item });
            p.SetValue(owner, added);
        }

        static bool MovesFace(VirtualMotion m, string facePath)
        {
            if (m is VirtualClip c)
                return c.GetFloatCurveBindings().Any(b => b.path == facePath && b.type == typeof(SkinnedMeshRenderer) && b.propertyName.StartsWith("blendShape."));
            if (m is VirtualBlendTree bt)
                return Items(bt, "Children").OfType<VirtualBlendTree.VirtualChildMotion>().Any(ch => ch.Motion != null && MovesFace(ch.Motion, facePath));
            return false;
        }

        /// <summary>
        /// A copy of the mesh with the MMD keys added (from the chosen avatar keys, scaled by the strength).
        /// Keys the mesh already has are left as they are. Null if nothing was added
        /// </summary>
        public static Mesh AddMorphs(Mesh src, IEnumerable<KaihenMmdSetup.Morph> morphs)
        {
            var todo = morphs.Where(m => m != null && !string.IsNullOrEmpty(m.mmd) && !string.IsNullOrEmpty(m.source) && m.weight > 0f &&
                                         src.GetBlendShapeIndex(m.mmd) < 0 && src.GetBlendShapeIndex(m.source) >= 0)
                .GroupBy(m => m.mmd).Select(g => g.First()).ToList();
            if (todo.Count == 0) return null;
            var mesh = Object.Instantiate(src);
            mesh.name = src.name + " (MMD)";
            int n = src.vertexCount;
            var dv = new Vector3[n];
            var dn = new Vector3[n];
            var dt = new Vector3[n];
            foreach (var m in todo)
            {
                int si = src.GetBlendShapeIndex(m.source);
                int last = src.GetBlendShapeFrameCount(si) - 1;
                src.GetBlendShapeFrameVertices(si, last, dv, dn, dt);
                float k = m.weight;
                // Frames weighted other than 100 still map to 100 here (MMD worlds drive 0–100)
                var v = dv.Select(x => x * k).ToArray();
                var nn = dn.Select(x => x * k).ToArray();
                var tt = dt.Select(x => x * k).ToArray();
                mesh.AddBlendShapeFrame(m.mmd, 100f, v, nn, tt);
            }
            return mesh;
        }
    }
}
#endif
