using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE MIRROR OF A FOOTPRINT, CARRIED (Docs/21-two-spaces.md). A mirrored stroke used to
    /// measure a second ball around the mirrored centre. Measured in the picture, that would be a
    /// view mirror: on an asymmetric pose a vertex and its partner would get different weights and
    /// the saved shape would stop being mirrored. So the mirrored part is not measured at all:
    /// every vertex takes the direct weight of the vertex that drives it across the plane
    /// (<see cref="CarryMap.DriverOf"/>), and that vertex is its source. On a symmetric mesh at
    /// the bind pose this is the geometric mirror; everywhere it keeps the shape mirror exact.
    /// </summary>
    internal static class MirrorCarry
    {
        /// <summary>
        /// Fill <paramref name="into"/> with the mirrored part of <paramref name="direct"/>: each
        /// receiver of each direct entry, with the entry's weight and distance, its
        /// <see cref="Footprint.Source"/> the driver. Order: direct entry order, then ascending
        /// receiver. A centre vertex drives itself, so it appears in both parts with one weight.
        /// With <paramref name="pieces"/> (Connected Only) a receiver on another piece than its driver's
        /// takes the weight only when its piece is the driver's mirror image (<see cref="MirrorPieces"/>).
        /// </summary>
        internal static void Carry(Footprint direct, CarryMap map, Footprint into, MirrorPieces pieces = null)
        {
            into.Clear();
            if (map == null) return;
            int[] offsets = map.Offsets;
            int[] receivers = map.Receivers;
            int n = offsets.Length - 1;
            for (int i = 0; i < direct.Count; i++)
            {
                int d = direct.Welded[i];
                if ((uint)d >= (uint)n) continue;
                float weight = direct.Weight[i];
                float distance = direct.DistanceWorld[i];
                for (int k = offsets[d]; k < offsets[d + 1]; k++)
                {
                    if (pieces != null && !pieces.MirrorsVertex(d, receivers[k])) continue;
                    into.Add(receivers[k], distance, weight, d);
                }
            }
        }
    }
}
