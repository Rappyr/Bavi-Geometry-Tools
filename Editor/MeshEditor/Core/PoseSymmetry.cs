using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE POSE MADE MIRROR-SYMMETRIC (Symmetry ▸ Pose, 2.0.84; the owner's idea of 2026-10-16). With
    /// symmetry on, every edit is mirrored in the rest pose; on a pose that is not mirrored, the other
    /// side shows that mirror turned by the pose difference, and a brush near the centre can reach the
    /// other leg where it is drawn near and push the clicked leg back. Mirroring the pose itself ends it.
    ///
    /// The maths, from the meshes' own bind poses only. For a mesh m and a bone x, <c>B_x</c> is x's
    /// bind pose in m (mesh space to x's space at bind), and x's skin frame now is
    /// <c>S_x = x.localToWorldMatrix * B_x</c>: where x draws the mesh's rest space. <c>R</c> is the
    /// mirror of mesh space across its x = 0 plane, diag(-1, 1, 1), the mirror the Mesh Editor edits with.
    ///
    /// | Step | Formula | Why |
    /// |---|---|---|
    /// | The mirror in the Scene | <c>W = S_c R S_c^-1</c>, c the centre bone of the pair | The plane through the centre the pair hangs from (hips for legs, chest for arms), so a leaning or turned hips mirrors right |
    /// | Mirror a onto b | <c>T_b = W S_a R B_b^-1</c> | Then <c>S_b = W S_a R</c>: every vertex skinned to b is drawn at the mirror of its partner skinned to a (page 20's condition for a mirrored edit to look mirrored) |
    /// | Set b | position from T_b's last column, rotation from its orthonormalised columns, local scale kept | T_b is a turn and a move times b's own bind place, whatever the two bones' local axes are (a right bone rolled half a turn against the left one included) |
    ///
    /// Every target is worked out first, from the source side as it stands; then the bones are set
    /// parents first, each to its own world target, so a bone under another moved bone (an outfit's
    /// bone parented under the body's) ends at its own target, not turned twice.
    /// </summary>
    internal static class PoseSymmetry
    {
        /// <summary>R: the mirror of mesh space across its x = 0 plane.</summary>
        internal static readonly Matrix4x4 MeshMirror = Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));

        /// <summary>Where <paramref name="bone"/> draws the mesh's rest space now: <c>bone.localToWorldMatrix * bind</c>.</summary>
        internal static Matrix4x4 SkinFrame(Transform bone, Matrix4x4 bind) => bone.localToWorldMatrix * bind;

        /// <summary>W: the mesh's mirror carried into the Scene by the centre's frame (a reflection in world).</summary>
        internal static Matrix4x4 WorldMirror(Matrix4x4 centreFrame) => centreFrame * MeshMirror * centreFrame.inverse;

        /// <summary>The world matrix that makes the destination's skin frame the mirror of the source's: <c>W S_src R B_dst^-1</c>.</summary>
        internal static Matrix4x4 MirrorTarget(Matrix4x4 worldMirror, Matrix4x4 sourceFrame, Matrix4x4 destinationBind)
            => worldMirror * sourceFrame * MeshMirror * destinationBind.inverse;

        /// <summary>
        /// The destination bones of <paramref name="pairs"/> and their world targets, from the source side as it
        /// stands. A pair whose source or centre bone is scaled to zero (a part hidden that way) has no turn to
        /// copy: it is left out, and added to <paramref name="flat"/> when given.
        /// </summary>
        internal static Dictionary<Transform, Matrix4x4> MirrorTargets(IEnumerable<PoseRig.Pair> pairs, bool leftToRight, List<PoseRig.Pair> flat = null)
        {
            var targets = new Dictionary<Transform, Matrix4x4>();
            foreach (PoseRig.Pair pair in pairs)
            {
                Transform source = leftToRight ? pair.Left : pair.Right, destination = leftToRight ? pair.Right : pair.Left;
                Matrix4x4 sourceBind = leftToRight ? pair.LeftBind : pair.RightBind, destinationBind = leftToRight ? pair.RightBind : pair.LeftBind;
                Matrix4x4 centre = pair.CentreFrame(), sourceFrame = SkinFrame(source, sourceBind);
                if (Flat(centre) || Flat(sourceFrame))
                {
                    if (flat != null && !flat.Contains(pair)) flat.Add(pair);
                    continue;
                }
                targets[destination] = MirrorTarget(WorldMirror(centre), sourceFrame, destinationBind);
            }
            return targets;
        }

        /// <summary>
        /// True for a frame scaled to zero or flattened (a column of no length, or the three in one plane): its
        /// columns have no turn, and Quaternion.LookRotation would warn and answer "no turn" for them.
        /// </summary>
        internal static bool Flat(Matrix4x4 m)
        {
            Vector3 c0 = m.GetColumn(0), c1 = m.GetColumn(1), c2 = m.GetColumn(2);
            float l0 = c0.magnitude, l1 = c1.magnitude, l2 = c2.magnitude;
            if (l0 < 1e-8f || l1 < 1e-8f || l2 < 1e-8f) return true;
            return Mathf.Abs(Vector3.Dot(Vector3.Cross(c0, c1), c2)) < 1e-6f * l0 * l1 * l2;
        }

        /// <summary>Set each bone to its world target, parents first; local scales are kept.</summary>
        internal static void ApplyParentsFirst(IReadOnlyDictionary<Transform, Matrix4x4> targets)
        {
            foreach (Transform bone in targets.Keys.OrderBy(PoseRig.Depth).ToList())
                SetWorld(bone, targets[bone]);
        }

        /// <summary>Put <paramref name="bone"/> where <paramref name="target"/> says: its last column, and the turn of its columns.</summary>
        internal static void SetWorld(Transform bone, Matrix4x4 target)
            => bone.SetPositionAndRotation(target.GetColumn(3), RotationOf(target));

        /// <summary>The turn of a matrix's columns, orthonormalised (forward = column 2, up = column 1).</summary>
        internal static Quaternion RotationOf(Matrix4x4 m)
        {
            Vector3 forward = m.GetColumn(2), up = m.GetColumn(1);
            return Quaternion.LookRotation(forward.normalized, up.normalized);
        }

        // ── Spread Legs ──

        /// <summary>One leg of a Spread Legs: its rest relative to its centre, turned outward.</summary>
        internal sealed class Leg
        {
            public PoseRig.Pair Pair;
            /// <summary>The left thigh and every bone below it with a bind pose in the pair's mesh, with their world targets.</summary>
            public readonly Dictionary<Transform, Matrix4x4> Targets = new Dictionary<Transform, Matrix4x4>();
            /// <summary>The bone the outward side was judged by (the knee), or null.</summary>
            public Transform Knee;
        }

        /// <summary>
        /// The left side of a Spread Legs by <paramref name="degrees"/>, for each leg pair:
        ///
        /// | Step | What |
        /// |---|---|
        /// | 1 | The left thigh and every bone below it that has a bind pose in the pair's mesh go back to their rest relative to the centre bone c: world = <c>S_c B_x^-1</c> |
        /// | 2 | The left thigh turns by the angle about its own position, on an axis in the centre plane at right angles to the thigh-to-knee line (as rested), the way that moves the knee away from the centre plane |
        ///
        /// The caller sets these and then mirrors the left legs to the right (<see cref="MirrorTargets"/>):
        /// a mirror-exact A pose of the legs, whatever the legs' pose was. The axis comes from the bind
        /// poses alone: for a leg hanging straight down it is the mesh's forward axis, and it stays a
        /// sideways swing on a mesh whose own axes point another way (no axis convention is assumed).
        /// </summary>
        internal static List<Leg> SpreadLeft(PoseRig rig, IReadOnlyList<PoseRig.Pair> legs, float degrees, List<PoseRig.Pair> flat = null)
        {
            var result = new List<Leg>();
            foreach (PoseRig.Pair pair in legs)
            {
                var leg = new Leg { Pair = pair };
                SkinnedMeshRenderer mesh = pair.Mesh;
                Matrix4x4 centre = pair.CentreFrame();
                if (Flat(centre))
                {
                    // A centre scaled to zero: no rest to go back to.
                    if (flat != null && !flat.Contains(pair)) flat.Add(pair);
                    continue;
                }
                Transform thigh = pair.Left;

                // 1. Back to rest relative to the centre.
                leg.Targets[thigh] = centre * pair.LeftBind.inverse;
                foreach (Transform bone in rig.Bones)
                    if (bone != thigh && bone.IsChildOf(thigh) && rig.TryBind(mesh, bone, out Matrix4x4 bind))
                        leg.Targets[bone] = centre * bind.inverse;

                // 2. The turn: its pivot, axis and sign, in the centre's mesh space (thigh and knee as rested).
                Vector3 hip = pair.LeftBind.inverse.GetColumn(3);
                Vector3 knee = KneeAtRest(rig, leg, thigh, centre, hip);
                Vector3 down = knee - hip;
                Vector3 axisMesh = Vector3.Cross(Vector3.right, down);
                if (axisMesh.sqrMagnitude < 1e-12f) axisMesh = Vector3.forward;
                Vector3 axis = centre.MultiplyVector(axisMesh.normalized).normalized;
                Vector3 pivot = leg.Targets[thigh].GetColumn(3);
                float side = Mathf.Abs(hip.x) > 1e-6f ? Mathf.Sign(hip.x) : Mathf.Sign(knee.x);
                Matrix4x4 inverseCentre = centre.inverse;
                Vector3 kneeWorld = centre.MultiplyPoint3x4(knee);
                Quaternion turn = Quaternion.AngleAxis(degrees, axis);
                float moved = inverseCentre.MultiplyPoint3x4(pivot + turn * (kneeWorld - pivot)).x - knee.x;
                if (moved * side < 0f) turn = Quaternion.AngleAxis(-degrees, axis);
                Matrix4x4 about = Matrix4x4.Translate(pivot) * Matrix4x4.Rotate(turn) * Matrix4x4.Translate(-pivot);
                foreach (Transform bone in leg.Targets.Keys.ToList())
                    leg.Targets[bone] = about * leg.Targets[bone];
                result.Add(leg);
            }
            return result;
        }

        /// <summary>
        /// The knee as rested, in the centre's mesh space: the thigh's child with a bind pose in the
        /// pair's mesh, one with a partner first (the shin, not a pouch bone), then the one with the most
        /// bones below it, then the farthest from the hip; else the thigh's first child as it hangs from
        /// the rested thigh; else a point below the thigh.
        /// </summary>
        static Vector3 KneeAtRest(PoseRig rig, Leg leg, Transform thigh, Matrix4x4 centre, Vector3 hip)
        {
            Transform best = null;
            (int paired, int below, float length) bestScore = (-1, -1, -1f);
            foreach (Transform child in thigh)
            {
                if (!rig.TryBind(leg.Pair.Mesh, child, out Matrix4x4 childBind)) continue;
                var score = (rig.IsPaired(child) ? 1 : 0, child.GetComponentsInChildren<Transform>(true).Length,
                             Vector3.Distance(childBind.inverse.GetColumn(3), hip));
                if (best == null || score.CompareTo(bestScore) > 0) { best = child; bestScore = score; }
            }
            if (best != null && rig.TryBind(leg.Pair.Mesh, best, out Matrix4x4 bind))
            {
                leg.Knee = best;
                return bind.inverse.GetColumn(3);
            }
            if (thigh.childCount > 0)
            {
                Transform child = thigh.GetChild(0);
                leg.Knee = child;
                Vector3 world = leg.Targets[thigh].MultiplyPoint3x4(child.localPosition);
                return centre.inverse.MultiplyPoint3x4(world);
            }
            return hip + Vector3.down * 0.1f;
        }
    }
}
