using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.TransformTools;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// Shared axis-lock helpers for sculpt brushes.
    /// When SideLockX is active, vertices on the opposite side of the hit point
    /// are excluded from the brush, just like TransformTools filters by side.
    /// One side test (<see cref="IsOnBrushSide"/>), asked per vertex or over a whole
    /// footprint (<see cref="KeepOnBrushSide"/>).
    /// </summary>
    static class SculptAxisLock
    {
        /// <summary>
        /// Returns true if vertex w is on the same side of the given axis as the hit point.
        /// Uses SymmetryMap.SideLabels when available (topology-aware), otherwise positional fallback.
        /// Center-classified vertices always pass (they belong to both sides).
        /// </summary>
        public static bool IsOnBrushSide(int w, float hitAxisSign, int axisIdx,
            EditableMeshData data, SymmetryMap map)
        {
            if (map != null && map.SideLabels != null && w < map.SideLabels.Length)
            {
                var side = map.SideLabels[w];
                if (side == VertexSide.Center) return true;
                bool vertexPositive = side == VertexSide.Positive;
                return vertexPositive == (hitAxisSign > 0);
            }
            // Positional fallback
            float pos = data.WeldedPositions[w][axisIdx];
            if (Mathf.Abs(pos) < 0.001f) return true; // near center → pass
            return (pos > 0) == (hitAxisSign > 0);
        }

        /// <summary>
        /// Keep only the entries of <paramref name="part"/> that <see cref="IsOnBrushSide"/>
        /// passes, with the same arguments, compacting the footprint in place and keeping the
        /// order of what stays (a tool that sums in entry order must not see it change).
        ///
        /// Erase and Spatial Smooth ask <see cref="IsOnBrushSide"/> where they write. The weight
        /// brushes filter each part (the direct one and each carried one) once, before it is cut
        /// per mesh (FootprintSlices), because the side is a session question — the session's
        /// labels, in the session's indices — and inside a mesh view only that mesh's are at hand.
        /// </summary>
        internal static void KeepOnBrushSide(Footprint part, float hitAxisSign, int axisIdx,
            EditableMeshData data, SymmetryMap map)
        {
            int kept = 0;
            for (int i = 0; i < part.Count; i++)
            {
                if (!IsOnBrushSide(part.Welded[i], hitAxisSign, axisIdx, data, map)) continue;
                if (kept != i)
                {
                    part.Welded[kept] = part.Welded[i];
                    part.DistanceWorld[kept] = part.DistanceWorld[i];
                    part.Weight[kept] = part.Weight[i];
                    part.Source[kept] = part.Source[i];
                }
                kept++;
            }
            part.Count = kept;
        }
    }
}
