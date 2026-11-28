using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// Helper for determining which side of symmetry planes vertices belong to,
    /// preventing cross-influence when proportional editing is combined with symmetry.
    /// </summary>
    public static class SymmetryHelper
    {
        public struct SideFilter
        {
            public bool Active;
            public float SelSideSign;
            public int AxisIdx;
            public SymmetryMap Map; // base-shape side labels for stable classification
        }

        /// <summary>
        /// Build filters for all active symmetry axes. Each filter records which side
        /// of the symmetry plane the selection is on.
        /// </summary>
        public static SideFilter[] BuildSideFilters(MeshEditorSession session)
        {
            var filters = new SideFilter[3];
            // SideLockX always creates a side filter on X, even without symmetry enabled
            if (session.SideLockX && session.Proportional.Enabled)
            {
                filters[0].Active = true;
                filters[0].AxisIdx = (int)Core.SymmetryAxis.X;
                filters[0].Map = session.SymmetryX;
                // Compute side sign directly — SymmetryX map may be null when symmetry is off
                float sum = 0;
                foreach (int sel in session.Selection.Selected)
                    sum += session.EditData.WeldedPositions[sel][0];
                filters[0].SelSideSign = sum >= 0 ? 1f : -1f;
            }
            else if (session.SymmetryXEnabled && session.Proportional.Enabled)
            {
                filters[0].Active = true;
                filters[0].AxisIdx = (int)Core.SymmetryAxis.X;
                filters[0].Map = session.SymmetryX;
                filters[0].SelSideSign = GetSelectionSideSign(
                    session.EditData, session.Selection, session.SymmetryX);
            }
            if (session.SymmetryYEnabled && session.Proportional.Enabled)
            {
                filters[1].Active = true;
                filters[1].AxisIdx = (int)Core.SymmetryAxis.Y;
                filters[1].Map = session.SymmetryY;
                filters[1].SelSideSign = GetSelectionSideSign(
                    session.EditData, session.Selection, session.SymmetryY);
            }
            if (session.SymmetryZEnabled && session.Proportional.Enabled)
            {
                filters[2].Active = true;
                filters[2].AxisIdx = (int)Core.SymmetryAxis.Z;
                filters[2].Map = session.SymmetryZ;
                filters[2].SelSideSign = GetSelectionSideSign(
                    session.EditData, session.Selection, session.SymmetryZ);
            }
            return filters;
        }

        /// <summary>
        /// The sign of the selection's centre on <paramref name="map"/>'s axis: +1 on the positive
        /// side, -1 on the negative. A mesh question, so bind (effective) positions.
        /// </summary>
        public static float GetSelectionSideSign(EditableMeshData data, VertexSelection selection, SymmetryMap map)
        {
            int axisIdx = (int)map.Axis;
            float sum = 0;
            foreach (int sel in selection.Selected)
                sum += data.EffectiveWeldedPositions[sel][axisIdx];
            return sum >= 0 ? 1f : -1f;
        }

        /// <summary>
        /// Is <paramref name="w"/> on the selection's side of the plane on <paramref name="axisIdx"/>?
        /// Vertices on or very near the plane are on both sides.
        /// </summary>
        public static bool IsOnOriginalSide(int w, EditableMeshData data, float selSideSign, int axisIdx)
        {
            float axisPos = data.EffectiveWeldedPositions[w][axisIdx];
            if (Mathf.Abs(axisPos) < 0.0001f) return true;
            return axisPos * selSideSign >= 0;
        }

        /// <summary>
        /// Check if a vertex is on the original (selection) side of ALL active symmetry planes.
        /// Uses base-shape SideLabels when available for stable classification that doesn't
        /// change when vertices are deformed past the center plane.
        /// </summary>
        public static bool IsOnOriginalSide(int w, EditableMeshData data, SideFilter[] filters)
        {
            for (int i = 0; i < filters.Length; i++)
            {
                if (!filters[i].Active) continue;

                // Use base-shape SideLabels when available
                if (filters[i].Map != null && filters[i].Map.SideLabels != null && w < filters[i].Map.SideLabels.Length)
                {
                    var side = filters[i].Map.SideLabels[w];
                    if (side == VertexSide.Center)
                    {
                        // Self-mirroring center vertex (no distinct counterpart) → on both sides
                        int mirror = filters[i].Map.GetMirror(w);
                        if (mirror < 0 || mirror == w)
                            continue;
                        // Center-labeled but has a distinct mirror → use position to pick side
                        float pos = data.WeldedPositions[w][filters[i].AxisIdx];
                        if (pos * filters[i].SelSideSign < 0)
                            return false; // actually on mirror side
                        continue;
                    }
                    // Positive side has selSideSign > 0, Negative has selSideSign < 0
                    bool onPositive = side == VertexSide.Positive;
                    if (onPositive != (filters[i].SelSideSign > 0))
                        return false;
                }
                else
                {
                    // Fallback to position-based check
                    if (!IsOnOriginalSide(
                        w, data, filters[i].SelSideSign, filters[i].AxisIdx))
                        return false;
                }
            }
            return true;
        }
    }
}
