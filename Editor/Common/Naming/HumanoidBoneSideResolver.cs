using BaviGeometry.Common;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Builds and queries a Transform → <see cref="BoneSide"/> map using Unity's
    /// Humanoid Avatar metadata. Built once per session; not refreshed unless
    /// the avatar binding changes.
    ///
    /// HumanBodyBones whose name starts with "Left" map to <see cref="BoneSide.Left"/>;
    /// those starting with "Right" map to <see cref="BoneSide.Right"/>;
    /// everything else (Hips, Spine, Head, etc.) maps to <see cref="BoneSide.Center"/>.
    /// </summary>
    public class HumanoidBoneSideResolver
    {
        readonly Dictionary<Transform, BoneSide> _byTransform = new Dictionary<Transform, BoneSide>();

        public bool IsHumanoid { get; private set; }
        public int MappedBoneCount => _byTransform.Count;

        /// <summary>
        /// Build the resolver from the given renderer. Walks the parent chain for
        /// an <see cref="Animator"/>, requires an Avatar with <c>isHuman == true</c>.
        /// Returns an empty (non-humanoid) resolver when the rig isn't humanoid.
        /// </summary>
        public static HumanoidBoneSideResolver Build(Renderer renderer)
        {
            var resolver = new HumanoidBoneSideResolver();
            if (renderer == null) return resolver;
            var animator = renderer.GetComponentInParent<Animator>();
            if (animator == null || animator.avatar == null || !animator.avatar.isHuman)
                return resolver;

            resolver.IsHumanoid = true;
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var hbb = (HumanBodyBones)i;
                Transform t;
                try { t = animator.GetBoneTransform(hbb); }
                catch { continue; }
                if (t == null) continue;

                string n = hbb.ToString();
                BoneSide side;
                if (n.StartsWith("Left")) side = BoneSide.Left;
                else if (n.StartsWith("Right")) side = BoneSide.Right;
                else side = BoneSide.Center;

                // First-write wins — humanoid bones can share transforms
                // (rare, but happens with auto-mapped Avatars).
                if (!resolver._byTransform.ContainsKey(t))
                    resolver._byTransform[t] = side;
            }
            return resolver;
        }

        public BoneSide GetSide(Transform t)
        {
            if (t == null) return BoneSide.Unknown;
            return _byTransform.TryGetValue(t, out var side) ? side : BoneSide.Unknown;
        }
    }
}
