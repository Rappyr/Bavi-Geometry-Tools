using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// WHAT A MOVE, ROTATE OR SCALE WRITES, AND HOW STRONGLY: the parts of a transform, from the
    /// proportional field (Core/ProportionalField.cs) or the bare selection. One function, read by
    /// the drag (DragCache) and by the tint that shows the proportional weights
    /// (Rendering/ProportionalTint.cs), so the tint is what moves.
    ///
    /// THE MASK is the RECEIVING vertex's, applied to a direct and a carried part by the same
    /// expression (as the brushes do, SculptTools/GrabStroke.cs). A masked-out vertex stays still
    /// whoever drives it, and a masked-out vertex still drives its partner.
    ///
    /// TWO WAYS TO COMBINE, as before:
    ///
    /// | Path | When | Parts |
    /// |---|---|---|
    /// | Averaged | Proportional on, a mirror plane live, mode not Legacy | Every direct part, and every carried part of each live plane; DragCache averages a vertex's parts by weight |
    /// | Partitioned | Otherwise | The direct parts on the selection's side, and on each live plane the partner of each at the same field weight; a vertex is written once |
    /// </summary>
    internal static class TransformReach
    {
        /// <summary>One write of a transform.</summary>
        internal struct Part
        {
            /// <summary>The welded vertex written.</summary>
            public int Receiver;
            /// <summary>The vertex whose delta the write is (itself for a direct part), mirrored across <see cref="Axis"/>.</summary>
            public int Driver;
            /// <summary>-1 for a direct part, else the mirror axis 0 X, 1 Y, 2 Z.</summary>
            public int Axis;
            /// <summary>The field weight times the receiver's mask: what the write uses.</summary>
            public float Weight;
            /// <summary>The field weight alone, before any mask.</summary>
            public float FieldWeight;
            /// <summary>
            /// MirrorMatch.Spatial (Docs/34): the weight came from the receiver's mirror image, not
            /// from a vertex. <see cref="Driver"/> is the image's anchor, whose frame the write takes;
            /// the delta is the image's own (its lever arm about a pivot is the image's), mirrored.
            /// </summary>
            public bool Image;
        }

        internal const float MinWeight = 1e-6f;

        /// <summary>
        /// The parts of a transform now. <paramref name="field"/> is the proportional field, or
        /// null when proportional editing is off (the selection at weight 1). Returns true when
        /// the parts are to be averaged.
        /// </summary>
        internal static bool Collect(MeshEditorSession session, ProportionalField field, List<Part> into, HashSet<int> scratch)
        {
            into.Clear();
            EditableMeshData data = session.EditData;
            float[] mask = session.GetToolMaskWeights();
            bool proportional = field != null && session.Proportional.Enabled;
            bool[] live = { session.IsMirrorAxisActive(0), session.IsMirrorAxisActive(1), session.IsMirrorAxisActive(2) };
            bool averaged = proportional && session.ProportionalSymmetryMode != ProportionalSymmetryMode.Legacy
                && (live[0] || live[1] || live[2]);

            if (averaged)
            {
                // Side Lock X keeps the drag on the selection's side, as it always has. A
                // selected vertex across the plane still moves, and so does what it drives on the
                // other planes, as on the partitioned path. An unselected vertex's carried part
                // is kept only when the vertex and its receiver are both on the selection's side:
                // a vertex the lock holds still drives nothing, so a mirrored pair on the Y or Z
                // plane moves together or not at all.
                SymmetryHelper.SideFilter[] filters = session.SideLockX ? SymmetryHelper.BuildSideFilters(session) : null;
                VertexSelection selection = session.Selection;
                AddDirect(field.Direct, data, mask, filters, selection, into);
                bool spatial = MeshEditorSession.MirrorMatch == MirrorMatch.Spatial;
                for (int axis = 0; axis < 3; axis++)
                {
                    Footprint carried = live[axis] ? field.Carried(axis) : null;
                    if (carried == null) continue;
                    // A receiver the image links reach takes its image's weight under Spatial: an
                    // unpaired vertex, or a centre-band vertex off the plane (MirrorImages).
                    int[] linkOf = spatial ? session.MirrorImagesFor(axis)?.LinkOf : null;
                    for (int i = 0; i < carried.Count; i++)
                    {
                        int r = carried.Welded[i];
                        float w = carried.Weight[i] * MaskOf(mask, r);
                        if (w < MinWeight) continue;
                        int d = carried.Source[i];
                        if (filters != null && !selection.IsSelected(d)
                            && !(OnLockedXSide(d, data, filters) && OnLockedXSide(r, data, filters))) continue;
                        bool image = linkOf != null && (uint)r < (uint)linkOf.Length && linkOf[r] >= 0;
                        into.Add(new Part { Receiver = r, Driver = d, Axis = axis, Weight = w, FieldWeight = carried.Weight[i], Image = image });
                    }
                }
                return true;
            }

            // Partitioned: the drivers are the field (or the selection) on the selection's side
            // of each live plane; each writes itself if its own mask lets it, and on each live
            // plane its partner takes its field weight under the partner's own mask.
            scratch.Clear();
            SymmetryHelper.SideFilter[] sides = SymmetryHelper.BuildSideFilters(session);
            _drivers.Clear();
            if (proportional)
            {
                Footprint direct = field.Direct;
                for (int i = 0; i < direct.Count; i++)
                {
                    int v = direct.Welded[i];
                    if (!session.Selection.IsSelected(v) && !SymmetryHelper.IsOnOriginalSide(v, data, sides)) continue;
                    if (!scratch.Add(v)) continue;
                    _drivers.Add(new Part { Receiver = v, Driver = v, Axis = -1, FieldWeight = direct.Weight[i] });
                }
            }
            else
            {
                foreach (int v in session.Selection.Selected)
                    if (scratch.Add(v)) _drivers.Add(new Part { Receiver = v, Driver = v, Axis = -1, FieldWeight = 1f });
            }

            for (int i = 0; i < _drivers.Count; i++)
            {
                Part d = _drivers[i];
                d.Weight = d.FieldWeight * MaskOf(mask, d.Receiver);
                if (d.Weight >= MinWeight) into.Add(d);
            }
            for (int axis = 0; axis < 3; axis++)
            {
                if (!live[axis]) continue;
                SymmetryMap map = axis == 0 ? session.SymmetryX : axis == 1 ? session.SymmetryY : session.SymmetryZ;
                if (map == null) continue;
                for (int i = 0; i < _drivers.Count; i++)
                {
                    Part d = _drivers[i];
                    int partner = map.GetMirror(d.Receiver);
                    if (partner < 0 || partner == d.Receiver || scratch.Contains(partner)) continue;
                    scratch.Add(partner);
                    float w = d.FieldWeight * MaskOf(mask, partner);
                    if (w < MinWeight) continue;
                    into.Add(new Part { Receiver = partner, Driver = d.Receiver, Axis = axis, Weight = w, FieldWeight = d.FieldWeight });
                }
            }
            return false;
        }

        // Pooled across transforms, sized by the largest field so far; given back at the session's
        // end (DropPool).
        static readonly List<Part> _drivers = new List<Part>();

        /// <summary>
        /// The session's end: the pool's array goes. Main thread, between transforms, like every
        /// caller. MeshEditorSceneViewHandler.DropToolsAfterSession calls it.
        /// </summary>
        internal static void DropPool()
        {
            _drivers.Clear();
            _drivers.Capacity = 0;
        }

        static void AddDirect(Footprint direct, EditableMeshData data, float[] mask, SymmetryHelper.SideFilter[] lockX,
            VertexSelection selection, List<Part> into)
        {
            for (int i = 0; i < direct.Count; i++)
            {
                int v = direct.Welded[i];
                float w = direct.Weight[i] * MaskOf(mask, v);
                if (w < MinWeight) continue;
                if (lockX != null && !selection.IsSelected(v) && !OnLockedXSide(v, data, lockX)) continue;
                into.Add(new Part { Receiver = v, Driver = v, Axis = -1, Weight = w, FieldWeight = direct.Weight[i] });
            }
        }

        static float MaskOf(float[] mask, int v) => mask != null && (uint)v < (uint)mask.Length ? mask[v] : 1f;

        static bool OnLockedXSide(int v, EditableMeshData data, SymmetryHelper.SideFilter[] filters)
        {
            if (filters == null || filters.Length == 0 || !filters[0].Active) return true;
            SymmetryHelper.SideFilter filter = filters[0];
            if (filter.Map != null && filter.Map.SideLabels != null && v < filter.Map.SideLabels.Length)
            {
                VertexSide side = filter.Map.SideLabels[v];
                if (side == VertexSide.Center) return true;
                return (side == VertexSide.Positive) == (filter.SelSideSign > 0f);
            }
            return SymmetryHelper.IsOnOriginalSide(v, data, filter.SelSideSign, filter.AxisIdx);
        }
    }
}
