using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// LEGS SPREAD FOR ADVANCED SHAPE TRANSFER (2.1.0; the owner: "the spread leg option ... from weight transfer", for
    /// legwear that overlaps on the centre axis, Off by default). Weight Transfer's pose, on the same hidden copy of the
    /// skeletons (<see cref="SkeletonCopy"/>: the body's bones where it was bound, the outfit's by the body's bone names, the
    /// upper legs turned outward), so the scene never moves.
    ///
    /// What a vertex gets is only how far the spread moves it: its bake with the legs spread less its bake in the default
    /// pose, on the same copy. Added to where the transfer measures it today (Bind Pose), it gives its place with the legs
    /// apart. A vertex the legs do not move (above the hips, the arms, the head) gets exactly nothing, so it is matched and
    /// smoothed as before; a frame that differs from the copy's by a move does not change the difference.
    ///
    /// | Step of the transfer | Uses |
    /// |---|---|
    /// | The match (which body triangle each vertex follows), its anchor distance, visibility filtering, the solve's fill-in | The places with the legs spread |
    /// | Every step that works by place: spatial smoothing, Smooth far from the source and its distances, Fade far from the source, the centre plane, Limit to, Correct penetration's push spreading | The places with the legs spread: in the real pose an inner thigh's neighbours include the other leg, and smoothing there would average the two legs |
    /// | The offsets themselves | The body's shape as it is (the shape's deltas are not posed) |
    /// | The clipping test (Smart's rest check, Correct penetration's test) | The real positions: clipping is judged where the meshes really are |
    ///
    /// Bind Pose only (the default), as Weight Transfer's pose needs Baked Pose: the other modes measure in another frame.
    /// </summary>
    internal sealed class LegSpreadPlaces : IDisposable
    {
        readonly SkeletonCopy _copy;
        readonly SkinnedMeshRenderer _reference;
        readonly float _degrees;

        LegSpreadPlaces(SkeletonCopy copy, SkinnedMeshRenderer reference, float degrees)
        {
            _copy = copy;
            _reference = reference;
            _degrees = degrees;
        }

        /// <summary>
        /// The skeleton copy for <paramref name="source"/> and <paramref name="targets"/>, or null with <paramref name="problem"/>
        /// when the legs cannot be found (no humanoid Animator and no upper-leg bones by name) or the angle is 0.
        /// </summary>
        public static LegSpreadPlaces Of(SkinnedMeshRenderer source, IEnumerable<SkinnedMeshRenderer> targets, float degrees, out string problem)
        {
            problem = null;
            if (source == null) { problem = "no source"; return null; }
            if (!(Mathf.Abs(degrees) > 0.01f)) { problem = "the spread angle is 0"; return null; }
            var all = new List<SkinnedMeshRenderer> { source };
            if (targets != null) foreach (SkinnedMeshRenderer t in targets) if (t != null && !all.Contains(t)) all.Add(t);
            SkeletonCopy copy = SkeletonCopy.Of(all);
            copy.SetDefaultPose(source);
            if (copy.Human(HumanBodyBones.LeftUpperLeg) == null || copy.Human(HumanBodyBones.RightUpperLeg) == null)
            {
                copy.Dispose();
                problem = "no upper leg bones were found (no humanoid Animator, and no bones named as upper legs)";
                return null;
            }
            return new LegSpreadPlaces(copy, source, degrees);
        }

        /// <summary>
        /// How far the spread moves each vertex of <paramref name="mesh"/> on <paramref name="renderer"/>, in world space, or
        /// null when it cannot be baked (a mesh with another vertex count).
        /// </summary>
        public Vector3[] Offsets(SkinnedMeshRenderer renderer, Mesh mesh)
        {
            if (renderer == null || mesh == null) return null;
            _copy.SetDefaultPose(_reference);
            Vector3[] still = _copy.Bake(renderer, mesh);
            _copy.SpreadLegs(_degrees);
            Vector3[] spread = _copy.Bake(renderer, mesh);
            _copy.SetDefaultPose(_reference);
            if (still == null || spread == null || still.Length != mesh.vertexCount || spread.Length != still.Length) return null;
            for (int i = 0; i < spread.Length; i++) spread[i] -= still[i];
            return spread;
        }

        /// <summary><paramref name="positions"/> with <paramref name="offsets"/> added (a new array), or the positions when there are none.</summary>
        public static Vector3[] Apply(Vector3[] positions, Vector3[] offsets)
        {
            if (positions == null || offsets == null || offsets.Length != positions.Length) return positions;
            var placed = new Vector3[positions.Length];
            for (int i = 0; i < positions.Length; i++) placed[i] = positions[i] + offsets[i];
            return placed;
        }

        public void Dispose() => _copy?.Dispose();
    }
}
