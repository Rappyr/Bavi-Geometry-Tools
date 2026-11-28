using System;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ONE TEST POSE (2.1.0): a pose, or a short loop, that a viewer puts on a hidden skeleton copy
    /// (<see cref="SkeletonCopy"/>) to see where clothing ends up inside the body. The owner: "Making custom animations
    /// for testing clipping. Rotation tests and maybe even scale tests." The list is <see cref="TestPoses.All"/>.
    ///
    /// | Member | Means |
    /// |---|---|
    /// | <see cref="Name"/> | Plain words for a menu, such as "Arms down" or "Breasts squished" |
    /// | <see cref="Group"/> | <see cref="RotationGroup"/> (bones turned) or <see cref="ScaleGroup"/> (bones scaled, as MarshmallowPB does) |
    /// | <see cref="Seconds"/> | The length of one loop; 0 means a still pose |
    /// | <see cref="Tooltip"/> | What it tests and which bones it touches, in one or two sentences |
    /// | <see cref="IsAvailable"/> | Whether the bones it needs exist on this avatar |
    /// | <see cref="Apply"/> | Changes the copy on top of its current pose, at a time in seconds |
    ///
    /// Apply works on top of the copy's current pose: the caller puts the copy back in the transfer pose before every
    /// call, so nothing builds up. The same time always gives the same pose. Only copies are changed, never the scene.
    /// A loop goes from the transfer pose to the full pose, holds it, and comes back, unless its tooltip says it swings.
    /// Bones of the clothing's own armature (same name as a body bone) follow the body's bone, so the clothing moves
    /// with the body as it would on a merged armature.
    /// </summary>
    public sealed class TestPose
    {
        /// <summary>The group of the poses that turn bones.</summary>
        public const string RotationGroup = "Rotation";

        /// <summary>The group of the poses that scale bones.</summary>
        public const string ScaleGroup = "Scale";


        readonly Func<SkeletonCopy, bool> _isAvailable;
        readonly Action<TestPoses.Rig, float> _apply;

        internal TestPose(string name, string group, float seconds, string tooltip,
            Func<SkeletonCopy, bool> isAvailable, Action<TestPoses.Rig, float> apply)
        {
            Name = name;
            Group = group;
            Seconds = Mathf.Max(0f, seconds);
            Tooltip = tooltip;
            _isAvailable = isAvailable;
            _apply = apply;
        }

        /// <summary>The pose's name in plain words.</summary>
        public string Name { get; }

        /// <summary><see cref="RotationGroup"/> or <see cref="ScaleGroup"/>.</summary>
        public string Group { get; }

        /// <summary>The length of one loop in seconds; 0 means a still pose.</summary>
        public float Seconds { get; }

        /// <summary>What the pose tests and which bones it touches.</summary>
        public string Tooltip { get; }

        /// <summary>Whether the bones this pose needs exist on <paramref name="copy"/>.</summary>
        public bool IsAvailable(SkeletonCopy copy) => copy != null && _isAvailable(copy);

        /// <summary>
        /// Changes <paramref name="copy"/> on top of its current pose, at <paramref name="time"/> seconds into the loop
        /// (it repeats every <see cref="Seconds"/>; a still pose ignores the time). Does nothing when the pose is not
        /// available on this copy.
        /// </summary>
        public void Apply(SkeletonCopy copy, float time)
        {
            if (!IsAvailable(copy)) return;
            // Where in the loop, from 0 to 1. A still pose sits in the middle, where a go-and-back loop holds its full pose.
            float phase = Seconds > 0f ? Mathf.Repeat(time, Seconds) / Seconds : 0.5f;
            // The copy's rig, kept between frames (2.1.0, nineteenth round): its bones are found once, its start taken anew.
            TestPoses.Rig rig = TestPoses.Rig.For(copy);
            _apply(rig, phase);
            rig.FollowTwins();
        }

        public override string ToString() => Group + " / " + Name;
    }
}
