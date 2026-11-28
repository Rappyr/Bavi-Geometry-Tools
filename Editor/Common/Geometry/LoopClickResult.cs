using System;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHAT A LOOP DOUBLE-CLICK ACTS ON (<see cref="LoopClick.Resolve"/>). The caller applies it: a
    /// plain double-click replaces the selection with it, Shift adds it, Ctrl removes it. The
    /// active element is the caller's choice (Docs/25's rules, CK5).
    ///
    /// | Member | Holds |
    /// |---|---|
    /// | <see cref="Kind"/> | Which walk ran (<see cref="LoopWalkKind"/>) |
    /// | <see cref="Edges"/> | <see cref="PolygonMesh"/> edge ids in edge and vertex mode, in walk order; empty in face mode. Vertex mode selects their ends. |
    /// | <see cref="Polygons"/> | Polygon ids in face mode, in walk order; empty in edge and vertex mode |
    /// | <see cref="Cycled"/> | True when a click again on an open edge acts on the whole boundary instead of the loop (CK3) |
    /// </summary>
    public sealed class LoopClickResult
    {
        public LoopWalkKind Kind { get; }
        public int[] Edges { get; }
        public int[] Polygons { get; }
        public bool Cycled { get; }

        /// <summary>True when the click acts on nothing (Blender's face loop from an edge with 3 or more polygons).</summary>
        public bool IsEmpty => Edges.Length == 0 && Polygons.Length == 0;

        public LoopClickResult(LoopWalkKind kind, int[] edges, int[] polygons, bool cycled)
        {
            Kind = kind;
            Edges = edges ?? Array.Empty<int>();
            Polygons = polygons ?? Array.Empty<int>();
            Cycled = cycled;
        }
    }
}
