using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// THE SOURCE'S HELD SHAPES (2.1.0, the owner: "doesn't support selecting which blendshapes are active during the
    /// transfer on the body… there might be others that don't [work] if the shape of it is fixed in a position like in a
    /// heeled position"). The transfer measured the clothing against the source with every shape at 0. Clothing made to
    /// fit the body with a shape set (heels, a chest size) then sat away from, or inside, the surface it was measured
    /// against. A request (<see cref="TransferRequest.SourceShapesHeld"/>, a group's <c>heldShapes</c>) now holds
    /// source shapes at a weight; the transfer reads the source as its mesh plus them, everywhere it reads the source:
    ///
    /// | Where | Reads |
    /// |---|---|
    /// | Matching the targets to the source | The source's positions with the held shapes |
    /// | Correct penetration (the surface pushed out of, and Smart's "clipped already") | The same |
    /// | The viewer's body (the window) | The same, so what it shows is what the transfer measures |
    ///
    /// Set in the box "Active shapes" (<see cref="ActiveShapesBox"/>; "Source shapes held" before, the owner's pick of the mockup): the component's
    /// group card, the window's Meshes card, and Weight Transfer's Meshes card, each right under the source.
    ///
    /// The shapes moved onto the clothing are the source's own offsets, as before; they add to the held ones, as
    /// blendshapes add on the avatar. A held shape is not transferred (it would move the clothing a second time).
    /// </summary>
    internal static class HeldShapes
    {
        /// <summary>A group's held shapes as the request takes them; null when it has none.</summary>
        public static List<BlendShapeActivation> FromGroup(TransferGroup group)
        {
            if (group == null || group.heldShapes == null || group.heldShapes.Length == 0) return null;
            var list = new List<BlendShapeActivation>();
            foreach (HeldShape h in group.heldShapes)
                if (h != null && !string.IsNullOrEmpty(h.name)) list.Add(new BlendShapeActivation(h.name, h.weight));
            return list.Count > 0 ? list : null;
        }

        /// <summary>A group's target active shapes as the request takes them (2.1.0, Active shapes); null when it has none.</summary>
        public static List<TargetShapeActivation> TargetsFromGroup(TransferGroup group)
        {
            if (group == null || group.targetActiveShapes == null || group.targetActiveShapes.Length == 0) return null;
            var list = new List<TargetShapeActivation>();
            foreach (TargetActiveShape t in group.targetActiveShapes)
                if (t != null && t.renderer != null && !string.IsNullOrEmpty(t.name)) list.Add(new TargetShapeActivation(t.renderer, t.name, t.weight));
            return list.Count > 0 ? list : null;
        }

        /// <summary>
        /// The held shapes that change the source: on <paramref name="mesh"/>, weight not 0, each name once (the last
        /// weight wins). Null when none does. <paramref name="missing"/> receives the names the mesh does not have.
        /// </summary>
        /// <remarks>Weights are clamped to 0..100; a name listed twice counts once (the last weight).</remarks>
        public static List<BlendShapeActivation> Active(Mesh mesh, IReadOnlyList<BlendShapeActivation> held, List<string> missing = null)
            => ActiveShapes.Source(mesh, held, missing);   // shared with Weight Transfer (Common); shrink keys never on
    }
}
