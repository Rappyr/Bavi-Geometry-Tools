namespace BaviGeometry.Common
{
    /// <summary>
    /// WHICH WALK A LOOP DOUBLE-CLICK RAN (<see cref="LoopClick"/>, rule CK6 of Docs/25's rules).
    ///
    /// | Value | Mode and clicked edge | Gives |
    /// |---|---|---|
    /// | <see cref="None"/> | Face mode, an edge with 3 or more polygons | Nothing (Blender selects nothing; a plain click still clears) |
    /// | <see cref="EdgeLoop"/> | Edge or vertex mode, an inner edge | Edges: <see cref="EdgeLoopWalk"/>, straight through 4-edge points or round an n-gon hub |
    /// | <see cref="OpenEdgeLoop"/> | Edge or vertex mode, an open edge | Edges: the open-edge walk of <see cref="EdgeLoopWalk"/>, stopping at outer corners |
    /// | <see cref="WholeBoundary"/> | The same, clicked again on a loop already wholly in the click's state | Edges: <see cref="BoundaryWalk"/> |
    /// | <see cref="NonManifoldLoop"/> | Edge or vertex mode, an edge with 3 or more polygons | Edges: the non-manifold walk of <see cref="EdgeLoopWalk"/> |
    /// | <see cref="EdgeRing"/> | Edge or vertex mode with the ring key | Edges: <see cref="EdgeRingWalk"/> |
    /// | <see cref="FaceLoop"/> | Face mode, an inner edge (the ring key too) | Polygons: <see cref="FaceLoopWalk"/> |
    /// | <see cref="OpenEdgeLoopPolygons"/> | Face mode, an open edge. OUR ADDITION (decision D1): Blender selects nothing here | Polygons: the one polygon beside each edge of the open-edge loop |
    /// | <see cref="WholeBoundaryPolygons"/> | The same, clicked again (our addition, D1) | Polygons: the one polygon beside each edge of the whole boundary |
    /// </summary>
    public enum LoopWalkKind
    {
        None = 0,
        EdgeLoop,
        OpenEdgeLoop,
        WholeBoundary,
        NonManifoldLoop,
        EdgeRing,
        FaceLoop,
        OpenEdgeLoopPolygons,
        WholeBoundaryPolygons,
    }
}
