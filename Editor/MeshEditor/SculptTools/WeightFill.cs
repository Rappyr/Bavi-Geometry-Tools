using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// THE GRADIENT AND LINE FILLS' WRITE: what both do once they know each vertex's value (from where it is drawn on
    /// screen): put the groups back as they were at the press (the fills preview live, so every mouse move writes again),
    /// write the values with the live mirror planes, and normalize. One place, so the two fills mirror alike and a test
    /// can feed it values without a Scene view (WeightFillMirrorTests).
    /// </summary>
    internal static class WeightFill
    {
        /// <summary>The groups a fill may write, as they were at its press.</summary>
        internal sealed class Snapshot
        {
            internal VertexGroup Active;
            internal float[] ActiveWeights;
            internal readonly Dictionary<VertexGroup, float[]> Others = new Dictionary<VertexGroup, float[]>();

            /// <summary><paramref name="group"/>'s weights at the press, or null when it was not kept.</summary>
            internal float[] Of(VertexGroup group)
            {
                if (group == null) return null;
                if (group == Active) return ActiveWeights;
                return Others.TryGetValue(group, out float[] weights) ? weights : null;
            }

            /// <summary>Every kept group back as it was at the press.</summary>
            internal void Restore()
            {
                if (ActiveWeights != null) System.Array.Copy(ActiveWeights, Active.Weights, ActiveWeights.Length);
                foreach (KeyValuePair<VertexGroup, float[]> kept in Others)
                    System.Array.Copy(kept.Value, kept.Key.Weights, kept.Value.Length);
            }
        }

        /// <summary>
        /// The press: the painted group and its X partner (when it has an unlocked one), and, when the painted group is a
        /// bone and Auto-normalize is on, every unlocked bone group, since normalizing writes them all and the next
        /// preview must start from the press again.
        /// </summary>
        internal static Snapshot Take(MeshEditorSession session, VertexGroup active)
        {
            var snapshot = new Snapshot { Active = active, ActiveWeights = (float[])active.Weights.Clone() };
            if (session.VertexGroups != null)
            {
                int counterIdx = session.VertexGroups.FindCounterpartGroup(session.VertexGroups.ActiveIndex);
                if (counterIdx >= 0)
                {
                    VertexGroup counterpart = session.VertexGroups.Groups[counterIdx];
                    if (!counterpart.IsLocked) snapshot.Others[counterpart] = (float[])counterpart.Weights.Clone();
                }
                if (active.Type == VertexGroupType.Bone && session.AutoNormalize)
                    foreach (VertexGroup g in session.VertexGroups.Groups)
                        if (g != active && g.Type == VertexGroupType.Bone && !g.IsLocked && !snapshot.Others.ContainsKey(g))
                            snapshot.Others[g] = (float[])g.Weights.Clone();
            }
            return snapshot;
        }

        /// <summary>
        /// Writes <paramref name="values"/> (each vertex's fill value; <paramref name="included"/> the vertices the fill
        /// reaches) into <paramref name="group"/>, with every live mirror plane. <paramref name="sourceSigns"/> names, per
        /// axis, the side the fill is read from; the other side takes its mirror image. With
        /// <paramref name="allowZeroValues"/> off a value of 0 writes nothing (Line), on it writes 0 (Gradient).
        /// <paramref name="valueAt"/> is the fill's value at any point where the mesh is drawn (world space), the rule
        /// <paramref name="values"/> was measured with: a far-side vertex with no exact twin takes it at its own mirror
        /// image (Unpaired Points ▸ Follow Their Mirror Image).
        /// </summary>
        internal static void Apply(MeshEditorSession session, EditableMeshData data, VertexGroup group, float[] values,
            bool[] included, System.Func<Vector3, float> valueAt, bool allowZeroValues, float[] sourceSigns, Snapshot snapshot,
            WeightBlendMode mode, float opacity)
        {
            snapshot?.Restore();
            float[] groupSnapshot = snapshot?.Of(group);
            var writes = new WeightPaintSymmetryUtility.Writes();
            VertexGroup xMirrorGroup = group;
            List<WeightPaintSymmetrySpec> specs = WeightPaintSymmetryUtility.BuildSpecs(session, sourceSigns);
            if (specs.Count == 0)
            {
                for (int w = 0; w < values.Length; w++)
                {
                    if (!included[w]) continue;
                    float baseWeight = groupSnapshot != null ? groupSnapshot[w] : group.Weights[w];
                    group.SetWeight(w, WeightPaintBlendUtility.ComposeBrush(baseWeight, values[w], opacity, mode));
                    writes.Own.Add(w);
                }
            }
            else
            {
                xMirrorGroup = WeightPaintSymmetryUtility.HasAxis(specs, 0)
                    ? WeightPaintSymmetryUtility.ResolveXAxisMirrorGroup(session, group)
                    : group;
                float[] xMirrorSnapshot = xMirrorGroup == group ? groupSnapshot : snapshot?.Of(xMirrorGroup);
                // Unpaired points follow their mirror image here as in a stroke, or stay still (Unpaired Points, 2.0.85).
                if (MeshEditorSession.UseSpatialFillFallback)
                {
                    WeightPaintSymmetryUtility.ValueAtImage atImage = null;
                    if (valueAt != null)
                    {
                        var place = new ImagePictures(session, data, specs);
                        atImage = (w, image, crossed) => valueAt(place.Of(w, image, crossed));
                    }
                    WeightPaintSymmetryUtility.ApplyMirrorImageValues(values, included, allowZeroValues, data, atImage,
                        group, groupSnapshot, xMirrorGroup, xMirrorSnapshot, specs, mode, opacity, writes);
                }
                else
                    WeightPaintSymmetryUtility.ApplySymmetricDirectValues(values, included, allowZeroValues,
                        group, groupSnapshot, xMirrorGroup, xMirrorSnapshot, specs, mode, opacity, writes);
            }

            // Auto-normalize, as its tooltip promises for "painting, filling, or assigning" (2026-11-28: Gradient and Line
            // never normalized, so a filled UpperLeg.L of 1 over Hips 1 left both at 1 and the skin got half of each).
            if (session.AutoNormalize && group.Type == VertexGroupType.Bone)
                NormalizeBySide(session, group, xMirrorGroup, writes);
        }

        /// <summary>
        /// WHERE A FILL MEASURES A MIRROR IMAGE (2026-11-29): the place, in the picture the fill measures every vertex in,
        /// of a far-side vertex's bind position reflected across the planes it lies across. Unposed, the fill measures the
        /// bind pose through the edit frame, so this is the edit frame applied to the reflection: the image exactly. Posed,
        /// the image is drawn as the brushes draw it (Core/ImagePlacement.cs): through the frame of its anchor across that
        /// plane (MirrorImages), or through its own frame when it has no anchor within the reach or lies across more than
        /// one plane. The anchor only places the point; the value is the fill's own there, never the anchor's.
        /// </summary>
        sealed class ImagePictures
        {
            readonly MeshEditorSession _session;
            readonly EditableMeshData _data;
            readonly bool _posed;
            readonly MirrorImages[] _links = new MirrorImages[3];
            bool _reported;   // an unusable frame is reported once per fill write (SkinFrameGuard)

            internal ImagePictures(MeshEditorSession session, EditableMeshData data, List<WeightPaintSymmetrySpec> specs)
            {
                _session = session;
                _data = data;
                // As the fills measure every vertex (GradientFillTool / LineFillTool.GetProjectionWorldPosition).
                _posed = session.UseDisplayPositions && data.HasDisplayPositions && data.DisplayWeldedPositions != null;
                if (_posed)
                    foreach (WeightPaintSymmetrySpec spec in specs) _links[spec.Axis] = session.MirrorImagesFor(spec.Axis);
            }

            /// <summary>Where vertex <paramref name="w"/>'s mirror image <paramref name="image"/> (bind space) is measured; <paramref name="crossed"/> the planes it was reflected across, one bit per axis.</summary>
            internal Vector3 Of(int w, Vector3 image, int crossed)
            {
                if (!_posed) return _data.LocalToWorld.MultiplyPoint3x4(image);
                int anchor = w;
                int axis = crossed == 1 ? 0 : crossed == 2 ? 1 : crossed == 4 ? 2 : -1;
                MirrorImages links = axis >= 0 ? _links[axis] : null;
                if (links != null && (uint)w < (uint)links.LinkOf.Length && links.LinkOf[w] >= 0)
                {
                    int a = links.Anchors[links.LinkOf[w]];
                    if ((uint)a < (uint)_data.WeldedPositions.Length && (image - _data.WeldedPositions[a]).magnitude <= links.Reach)
                        anchor = a;
                }
                Matrix4x4 frame = _session.UsableEditToWorldOfSplit(_data.Weld.WeldedToOriginal[anchor][0], ref _reported, "Mirror image");
                return _data.DisplayWeldedPositions[anchor] + frame.MultiplyVector(image - _data.WeldedPositions[anchor]);
            }
        }

        // A fill does not report lone weights it kept (the brush and Flood Fill do): nothing is noted for it.
        static readonly HashSet<int> NothingLowered = new HashSet<int>();

        /// <summary>
        /// Normalizes what a mirrored fill wrote: a vertex written into the painted bone keeps that bone's value, one written
        /// into the partner keeps the partner's, one written into both (on the line) keeps both side by side
        /// (<see cref="WeightPaintBrushTool.NormalizeBoneWeightsTogether"/>). Shared by Gradient, Line and Flood Fill.
        /// </summary>
        internal static void NormalizeBySide(MeshEditorSession session, VertexGroup group, VertexGroup partner,
            WeightPaintSymmetryUtility.Writes writes, HashSet<int> lowered = null)
        {
            lowered = lowered ?? NothingLowered;
            bool pairBone = partner != null && partner != group && partner != WeightPaintSymmetryUtility.NoMirror
                && partner.Type == VertexGroupType.Bone;
            if (!pairBone)
            {
                if (writes.Own.Count > 0) WeightPaintBrushTool.NormalizeBoneWeights(session, writes.Own, group, lowered);
                return;
            }
            var both = new HashSet<int>(writes.Own);
            both.IntersectWith(writes.Partner);
            var ownOnly = new HashSet<int>(writes.Own);
            ownOnly.ExceptWith(both);
            var partnerOnly = new HashSet<int>(writes.Partner);
            partnerOnly.ExceptWith(both);
            if (ownOnly.Count > 0) WeightPaintBrushTool.NormalizeBoneWeights(session, ownOnly, group, lowered);
            if (partnerOnly.Count > 0) WeightPaintBrushTool.NormalizeBoneWeights(session, partnerOnly, partner, lowered);
            if (both.Count > 0) WeightPaintBrushTool.NormalizeBoneWeightsTogether(session, both, group, partner, lowered);
        }
    }
}
