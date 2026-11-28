using System;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// WHO TAKES WHOSE WEIGHT ACROSS ONE MIRROR PLANE: for every welded vertex, the vertex whose
    /// direct weight it receives when a footprint is mirrored — its <see cref="DriverOf"/> — and
    /// the inverse, so a carry costs the size of the footprint rather than the size of the mesh.
    ///
    /// It is a mesh question, built once from bind positions when the pairing is built, and it
    /// never reads the picture: the mirror of a footprint is carried, not measured again
    /// (Docs/21-two-spaces.md, Part 2). A pose therefore cannot change who mirrors whom.
    ///
    /// A paired vertex is driven by its partner and a centre vertex by itself; those follow the
    /// pairing, which the session rebuilds when edits break it. An unpaired vertex has no driver
    /// here: under Mirror Match Spatial it takes the weight of its mirror image instead
    /// (<see cref="MirrorImages"/>). Until 2.0.76 it could be driven by the nearest vertex at its
    /// mirror image (Mirror Match Nearest, removed).
    /// </summary>
    internal sealed class CarryMap
    {
        /// <summary>The vertex whose direct weight each vertex receives, or -1: it takes none.</summary>
        internal readonly int[] DriverOf;

        /// <summary>Receivers of driver d are <see cref="Receivers"/>[<see cref="Offsets"/>[d] .. <see cref="Offsets"/>[d + 1]).</summary>
        internal readonly int[] Offsets;

        internal readonly int[] Receivers;

        /// <summary>The mirrored axis (0 X, 1 Y, 2 Z), or -1 when the map does not say.</summary>
        internal readonly int Axis;

        /// <summary>The map's carry reach, in bind units (SymmetryMap.CarryReach).</summary>
        internal readonly float Reach;

        internal CarryMap(int[] driverOf) : this(driverOf, -1, 0f) { }

        internal CarryMap(int[] driverOf, int axis, float reach)
        {
            DriverOf = driverOf ?? Array.Empty<int>();
            Axis = axis;
            Reach = reach;
            int n = DriverOf.Length;
            Offsets = new int[n + 1];
            for (int v = 0; v < n; v++)
            {
                int d = DriverOf[v];
                if ((uint)d < (uint)n) Offsets[d + 1]++;
            }
            for (int i = 0; i < n; i++) Offsets[i + 1] += Offsets[i];
            Receivers = new int[Offsets[n]];
            var fill = new int[n];
            Array.Copy(Offsets, fill, n);
            // Ascending receiver index within each driver, so a carry's order is fixed.
            for (int v = 0; v < n; v++)
            {
                int d = DriverOf[v];
                if ((uint)d < (uint)n) Receivers[fill[d]++] = v;
            }
        }
    }
}
