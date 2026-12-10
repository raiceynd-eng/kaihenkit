// アップロード（と Play）時、かんたん体型で骨の長さ・位置を変えていれば、Humanoid の骨の設計図（Avatar）を今の骨から作り直す
// VRChat は腰の高さや骨の長さを設計図から決めるので、作り直さないと足が床に埋まったり、ビューポイントがずれたりする（複製したアバターだけ）
#if KAIHEN_NDMF
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using nadena.dev.ndmf;
using UnityEngine;

[assembly: ExportsPlugin(typeof(KaihenKit.Body.BodyHumanoidPlugin))]

namespace KaihenKit.Body
{
    public class BodyHumanoidPlugin : Plugin<BodyHumanoidPlugin>
    {
        public override string QualifiedName => "com.ys.kaihenkit.body-humanoid";
        public override string DisplayName => "改変キット: かんたん体型";

        class State
        {
            public bool shaped;
        }

        static readonly FieldInfo ParentName = typeof(SkeletonBone).GetField("parentName", BindingFlags.Instance | BindingFlags.NonPublic);

        protected override void Configure()
        {
            // Look early: the component is editor-only and may be gone later
            InPhase(BuildPhase.Resolving)
                .Run("Find KaihenKit body shape", ctx =>
                {
                    var s = ctx.AvatarRootObject.GetComponentInChildren<KaihenBodyShape>(true);
                    if (s == null || !s.hasBase) return;
                    for (var t = s.transform; t != null; t = t.parent)
                        if (t.CompareTag("EditorOnly")) return;
                    ctx.GetState<State>().shaped = true;
                });

            // After Modular Avatar (Scale Adjuster and Merge Armature are done)
            InPhase(BuildPhase.Transforming)
                .AfterPlugin("nadena.dev.modular-avatar")
                .Run("Rebuild humanoid avatar for the body shape", ctx =>
                {
                    if (!ctx.GetState<State>().shaped) return;
                    var animator = ctx.AvatarRootObject.GetComponent<Animator>();
                    var avatar = RebuildAvatar(ctx.AvatarRootTransform, animator);
                    if (avatar == null) return;
                    ctx.AssetSaver.SaveAsset(avatar);
                    Rebind(animator, avatar);
                });
        }

        /// <summary>
        /// A copy of the humanoid avatar whose rest pose (skeleton positions and scales) is taken from the bones as they are now.
        /// Null if the avatar is not humanoid or the bones cannot be matched
        /// </summary>
        public static Avatar RebuildAvatar(Transform root, Animator animator)
        {
            if (ParentName == null || animator == null || animator.avatar == null || !animator.avatar.isHuman) return null;
            var hd = animator.avatar.humanDescription;
            var skeleton = hd.skeleton;
            if (skeleton == null || skeleton.Length == 0) return null;

            // Skeleton entries point to their parent by name: find the real bone for each (the nearest earlier entry wins)
            var bones = new Transform[skeleton.Length];
            var byName = new Dictionary<string, int>();
            for (int i = 0; i < skeleton.Length; i++)
            {
                if (i == 0) bones[i] = root;
                else
                {
                    var parent = ParentName.GetValue(skeleton[i]) as string;
                    if (!string.IsNullOrEmpty(parent) && byName.TryGetValue(parent, out int pi) && bones[pi] != null)
                        bones[i] = bones[pi].Find(skeleton[i].name);
                }
                byName[skeleton[i].name] = i;
            }

            var humanBones = new HashSet<Transform>();
            foreach (var hb in hd.human)
                if (byName.TryGetValue(hb.boneName, out int bi) && bones[bi] != null) humanBones.Add(bones[bi]);
            if (humanBones.Count == 0) return null;

            int changed = 0;
            for (int i = 1; i < skeleton.Length; i++)
            {
                var t = bones[i];
                if (t == null) continue;
                var sb = skeleton[i];
                if ((sb.position - t.localPosition).sqrMagnitude > 1e-10f || (sb.scale - t.localScale).sqrMagnitude > 1e-10f) changed++;
                sb.position = t.localPosition;
                sb.scale = t.localScale;
                skeleton[i] = sb;
            }
            if (changed == 0) return null;
            hd.skeleton = skeleton;

            // Build from a bare copy of the bones that lead to human bones (other objects with the same names would confuse it)
            var proxy = CloneBones(root, root, new HashSet<Transform>(bones.Where(b => b != null)), humanBones);
            if (proxy == null) return null;
            try
            {
                var avatar = AvatarBuilder.BuildHumanAvatar(proxy, hd);
                if (avatar == null || !avatar.isValid || !avatar.isHuman)
                {
                    Debug.LogWarning("[改変キット] 体型に合わせた Humanoid の作り直しに失敗しました（元のままアップロードします）");
                    return null;
                }
                avatar.name = animator.avatar.name + " (KaihenKit)";
                return avatar;
            }
            finally
            {
                Object.DestroyImmediate(proxy);
            }
        }

        static GameObject CloneBones(Transform original, Transform root, HashSet<Transform> mapped, HashSet<Transform> humanBones)
        {
            if (original != root && (!mapped.Contains(original) || !humanBones.Any(h => h.IsChildOf(original)))) return null;
            var go = new GameObject(original.name);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.transform.SetLocalPositionAndRotation(original.localPosition, original.localRotation);
            go.transform.localScale = original.localScale;
            foreach (Transform child in original)
            {
                var c = CloneBones(child, root, mapped, humanBones);
                if (c != null) c.transform.SetParent(go.transform, false);
            }
            return go;
        }

        /// <summary>Swap the avatar without letting Unity put the bones back to the old rest pose</summary>
        static void Rebind(Animator animator, Avatar avatar)
        {
            var keep = animator.GetComponentsInChildren<Transform>(true)
                .ToDictionary(t => t, t => (t.localPosition, t.localRotation, t.localScale));
            animator.avatar = null;
            animator.avatar = avatar;
            foreach (var kv in keep)
            {
                kv.Key.SetLocalPositionAndRotation(kv.Value.localPosition, kv.Value.localRotation);
                kv.Key.localScale = kv.Value.localScale;
            }
        }
    }
}
#endif
