// アップロード（と Play）時の MMD 対応（複製したアバターだけ。元のファイルは変えない）
// MMD ワールドで表情が動かない原因を直す：
// ・顔を動かす FX レイヤー（表情・まばたきなど）が、ワールドの表情を上書きしている
//   → Modular Avatar の MMD 切り替え（MMD ワールドの中だけ止める）に、そのレイヤーも加える。MA が入れたレイヤーも対象
// ・口パクやまばたきが MMD のキー（あ・まばたき など）そのものを使っていて、ワールドの値を上書きしている
//   → そのキーのコピーを作って、口パク・まばたきはコピーの方を使う
// ・MMD ワールドが動かすのはアバター直下の「Body」なので、顔メッシュをそこへ置く（アニメーションの参照は NDMF が付け替える）
// ・（任意）無い MMD のキーを、似たキーから作る
#if KAIHEN_NDMF
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;

[assembly: ExportsPlugin(typeof(KaihenKit.FaceAnim.MmdPlugin))]

namespace KaihenKit.FaceAnim
{
    public class MmdPlugin : Plugin<MmdPlugin>
    {
        public override string QualifiedName => "com.ys.kaihenkit.mmd";
        public override string DisplayName => "改変キット: MMD 対応";

        // Names Modular Avatar gives its MMD layers (MMDRelayPass)
        const string MaControlLayer = "Modular Avatar: MMD Control";
        const string MaDummyLayer = "Modular Avatar: MMD Dummy";

        class State
        {
            public List<KaihenMmdSetup.Morph> morphs;
            public bool addMissing, faceAsBody, stopFaceLayers, splitTracking;
        }

        protected override void Configure()
        {
            InPhase(BuildPhase.Resolving)
                .Run("Read KaihenKit MMD settings", ctx =>
                {
                    var s = ctx.AvatarRootObject.GetComponentInChildren<KaihenMmdSetup>(true);
                    if (s == null) return;
                    for (var t = s.transform; t != null; t = t.parent)
                        if (t.CompareTag("EditorOnly")) return;
                    var st = ctx.GetState<State>();
                    st.morphs = s.morphs.Select(m => new KaihenMmdSetup.Morph { mmd = m.mmd, source = m.source, weight = m.weight }).ToList();
                    st.addMissing = s.addMissing;
                    st.faceAsBody = s.faceAsBody;
                    st.stopFaceLayers = s.stopFaceLayers;
                    st.splitTracking = s.splitTracking;
                });

            // After Modular Avatar: every face layer is in FX by now, and MA has set up its MMD switch
            InPhase(BuildPhase.Transforming)
                .AfterPlugin("nadena.dev.modular-avatar")
                .WithRequiredExtension(typeof(AnimatorServicesContext), seq =>
                {
                    seq.Run("MMD: keep face layers out of MMD worlds", ctx =>
                    {
                        var st = ctx.GetState<State>();
                        if (st.morphs == null || !st.stopFaceLayers) return;
                        StopFaceLayers(ctx);
                    });
                    seq.Run("MMD: shape keys and face mesh", ctx =>
                    {
                        var st = ctx.GetState<State>();
                        if (st.morphs == null) return;
                        var root = ctx.AvatarRootObject;
                        var face = KitUtil.FindFaceMesh(root);
                        if (face == null || face.sharedMesh == null) return;
                        var copies = new Dictionary<SkinnedMeshRenderer, Mesh>();
                        Mesh CopyOf(SkinnedMeshRenderer r)
                        {
                            if (copies.TryGetValue(r, out var c)) return c;
                            c = Object.Instantiate(r.sharedMesh);
                            c.name = r.sharedMesh.name + " (MMD)";
                            copies[r] = c;
                            return c;
                        }

                        if (st.addMissing)
                        {
                            var todo = Todo(face.sharedMesh, st.morphs);
                            if (todo.Count > 0) AddMorphs(face.sharedMesh, CopyOf(face), todo);
                        }
                        if (st.splitTracking) SplitTracking(root, CopyOf);

                        foreach (var kv in copies)
                        {
                            ctx.AssetSaver.SaveAsset(kv.Value);
                            kv.Key.sharedMesh = kv.Value;
                        }

                        // MMD worlds drive the first "Body" under the root: the face must be the only one
                        bool others = root.transform.Cast<Transform>().Any(t => t != face.transform && t.name == "Body");
                        if (st.faceAsBody && (face.transform.parent != root.transform || face.name != "Body" || others))
                        {
                            var rm = ctx.Extension<AnimatorServicesContext>().ObjectPathRemapper;
                            foreach (var other in root.transform.Cast<Transform>().Where(t => t != face.transform && t.name == "Body").ToList())
                                other.name = UniqueName(root.transform, "Body_KaihenKit");
                            face.transform.SetParent(root.transform, true);
                            face.name = "Body";
                            rm.ClearCache();
                        }
                    });
                });
        }

        /// <summary>
        /// Adds every FX layer that moves the face to Modular Avatar's MMD switch, so it is off in MMD worlds and on elsewhere.
        /// Returns the names of the layers added (for tests)
        /// </summary>
        public static List<string> StopFaceLayers(BuildContext ctx)
        {
            var added = new List<string>();
            var asc = ctx.Extension<AnimatorServicesContext>();
            if (!asc.ControllerContext.Controllers.TryGetValue(VRCAvatarDescriptor.AnimLayerType.FX, out var fx) || fx == null) return added;
            var control = fx.Layers.FirstOrDefault(l => l.Name == MaControlLayer);
            if (control?.StateMachine == null) return added; // MA's MMD world support is off
            var states = control.StateMachine.AllStates().ToList();
            var mmd = states.FirstOrDefault(s => s.Name == "MMD");
            var notMmd = states.FirstOrDefault(s => s.Name == "NotMMD");
            if (mmd == null || notMmd == null) return added;
            var already = new HashSet<int>(Items(mmd, "Behaviours").OfType<VRCAnimatorLayerControl>()
                .Where(b => b.playable == VRC_AnimatorLayerControl.BlendableLayer.FX).Select(b => b.layer));

            var face = KitUtil.FindFaceMesh(ctx.AvatarRootObject);
            string facePath = face != null ? asc.ObjectPathRemapper.GetVirtualPathForObject(face.gameObject) : null;
            foreach (var layer in fx.Layers.ToList())
            {
                if (layer == control || layer.Name == MaDummyLayer || layer.StateMachine == null) continue;
                if (already.Contains(layer.VirtualLayerIndex)) continue;
                if (!layer.StateMachine.AllStates().Any(s => s.Motion != null && MovesFace(s.Motion, facePath))) continue;
                AddItem(mmd, "Behaviours", LayerControl(layer.VirtualLayerIndex, 0f));
                AddItem(notMmd, "Behaviours", LayerControl(layer.VirtualLayerIndex, 1f));
                added.Add(layer.Name);
            }
            return added;
        }

        static VRCAnimatorLayerControl LayerControl(int layer, float weight)
        {
            var b = ScriptableObject.CreateInstance<VRCAnimatorLayerControl>();
            b.layer = layer;
            b.playable = VRC_AnimatorLayerControl.BlendableLayer.FX;
            b.goalWeight = weight;
            b.blendDuration = 0f;
            return b;
        }

        /// <summary>
        /// Lip sync and blink that use an MMD key itself write it every frame and hide what the world sets.
        /// They get a copy of the key instead, so the MMD key is left to the world
        /// </summary>
        static void SplitTracking(GameObject root, System.Func<SkinnedMeshRenderer, Mesh> copyOf)
        {
            var d = root.GetComponent<VRCAvatarDescriptor>();
            if (d == null) return;
            if (d.lipSync == VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShape && d.VisemeSkinnedMesh != null && d.VisemeSkinnedMesh.sharedMesh != null && d.VisemeBlendShapes != null)
            {
                var smr = d.VisemeSkinnedMesh;
                var vis = (string[])d.VisemeBlendShapes.Clone();
                for (int i = 0; i < vis.Length; i++)
                {
                    if (string.IsNullOrEmpty(vis[i]) || !MmdCheck.Names.Contains(vis[i]) || smr.sharedMesh.GetBlendShapeIndex(vis[i]) < 0) continue;
                    vis[i] = Duplicate(copyOf(smr), vis[i], "_lipsync");
                }
                d.VisemeBlendShapes = vis;
            }
            var el = d.customEyeLookSettings;
            if (el.eyelidType == VRCAvatarDescriptor.EyelidType.Blendshapes && el.eyelidsSkinnedMesh != null && el.eyelidsSkinnedMesh.sharedMesh != null && el.eyelidsBlendshapes != null)
            {
                var smr = el.eyelidsSkinnedMesh;
                var arr = (int[])el.eyelidsBlendshapes.Clone();
                bool changed = false;
                for (int i = 0; i < arr.Length; i++)
                {
                    var src = smr.sharedMesh;
                    if (arr[i] < 0 || arr[i] >= src.blendShapeCount) continue;
                    string n = src.GetBlendShapeName(arr[i]);
                    if (!MmdCheck.Names.Contains(n)) continue;
                    var m = copyOf(smr);
                    arr[i] = m.GetBlendShapeIndex(Duplicate(m, n, "_eyelid"));
                    changed = true;
                }
                if (changed)
                {
                    el.eyelidsBlendshapes = arr;
                    d.customEyeLookSettings = el;
                }
            }
        }

        /// <summary>Adds a copy of a shape key under a new name (once) and returns that name</summary>
        static string Duplicate(Mesh m, string name, string suffix)
        {
            string dup = name + suffix;
            if (m.GetBlendShapeIndex(dup) >= 0) return dup;
            int si = m.GetBlendShapeIndex(name);
            int n = m.vertexCount;
            int frames = m.GetBlendShapeFrameCount(si);
            for (int f = 0; f < frames; f++)
            {
                var dv = new Vector3[n]; var dn = new Vector3[n]; var dt = new Vector3[n];
                m.GetBlendShapeFrameVertices(si, f, dv, dn, dt);
                m.AddBlendShapeFrame(dup, m.GetBlendShapeFrameWeight(si, f), dv, dn, dt);
            }
            return dup;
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
                return c.GetFloatCurveBindings().Any(b => MmdCheck.IsFaceBinding(b, facePath));
            if (m is VirtualBlendTree bt)
                return Items(bt, "Children").OfType<VirtualBlendTree.VirtualChildMotion>().Any(ch => ch.Motion != null && MovesFace(ch.Motion, facePath));
            return false;
        }

        static List<KaihenMmdSetup.Morph> Todo(Mesh src, IEnumerable<KaihenMmdSetup.Morph> morphs) =>
            morphs.Where(m => m != null && !string.IsNullOrEmpty(m.mmd) && !string.IsNullOrEmpty(m.source) && m.weight > 0f &&
                              src.GetBlendShapeIndex(m.mmd) < 0 && src.GetBlendShapeIndex(m.source) >= 0)
                .GroupBy(m => m.mmd).Select(g => g.First()).ToList();

        /// <summary>Adds the missing MMD keys to dst (a copy of src), from the chosen avatar keys scaled by the strength</summary>
        static void AddMorphs(Mesh src, Mesh dst, List<KaihenMmdSetup.Morph> todo)
        {
            int n = src.vertexCount;
            var dv = new Vector3[n];
            var dn = new Vector3[n];
            var dt = new Vector3[n];
            foreach (var m in todo)
            {
                int si = src.GetBlendShapeIndex(m.source);
                src.GetBlendShapeFrameVertices(si, src.GetBlendShapeFrameCount(si) - 1, dv, dn, dt);
                float k = m.weight;
                dst.AddBlendShapeFrame(m.mmd, 100f, dv.Select(x => x * k).ToArray(), dn.Select(x => x * k).ToArray(), dt.Select(x => x * k).ToArray());
            }
        }
    }
}
#endif
