using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// The avatar a skinned mesh belongs to: the topmost ancestor (or the renderer's own object) with an Animator. With
    /// none, the nearest ancestor that holds both the renderer and every bone it is skinned to, not the top of the
    /// hierarchy: avatars with no Animator often sit together under one grouping object, and the others must not be
    /// touched. Shared by the pose items (PoseRig) and the bone pairs (<see cref="BonePairs"/>).
    /// </summary>
    internal static class BoneAvatarRoot
    {
        public static Transform Of(SkinnedMeshRenderer smr, out Animator animator)
        {
            animator = null;
            Transform t = smr.transform, found = null;
            for (Transform p = t; p != null; p = p.parent)
                if (p.TryGetComponent(out Animator a)) { found = p; animator = a; }
            if (found != null) return found;
            Transform common = t;
            void Hold(Transform bone)
            {
                if (bone == null) return;
                while (common != null && !bone.IsChildOf(common)) common = common.parent;
            }
            Transform[] bones = smr.bones;
            if (bones != null) foreach (Transform bone in bones) Hold(bone);
            Hold(smr.rootBone);
            return common != null ? common : t.root;
        }
    }
}
