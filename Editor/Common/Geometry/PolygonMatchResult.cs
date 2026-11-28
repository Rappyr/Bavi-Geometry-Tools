using System.Globalization;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHAT <see cref="PolygonMatcher.Match"/> FOUND: the polygon record and the counts the run log
    /// shows (Docs/25, step L1). Nothing in it is guessed; a triangle no polygon takes stands alone.
    ///
    /// | Count | Means |
    /// |---|---|
    /// | <see cref="TriangleCount"/> | The mesh's triangles |
    /// | <see cref="MatchedTriangleCount"/> | Triangles given a polygon and three corner slots |
    /// | <see cref="StandaloneTriangleCount"/> | Triangles no polygon took (-1 in the record) |
    /// | <see cref="PolygonCount"/> | The file's polygons |
    /// | <see cref="CompletePolygonCount"/> | Polygons that own all their n - 2 triangles |
    /// | <see cref="ShortPolygonCount"/> | Polygons that own some, but fewer than n - 2: Unity dropped the rest (two corners at one spot) |
    /// | <see cref="PolygonsWithoutTriangleCount"/> | Polygons that own none: Unity dropped them whole, or the mesh lacks them |
    /// | <see cref="PointsWithoutVertexCount"/> | File points used by a polygon that land on no mesh vertex; points no polygon uses are not counted, because Optimize Mesh removes them |
    /// | <see cref="ChoiceCount"/> | Triangles that fitted more than one polygon or slot order equally well by everything Unity's output tells (orientation, the polygon's other triangles, exact UVs), so a convention placed them: the first corner of a run at one spot, then the lowest polygon id and slots. It happens for identical polygons, and for two corners of one polygon that are one mesh vertex |
    /// | <see cref="NearestUvCornerCount"/> | Polygon corners whose UV equals no mesh vertex's UV at their position, so the nearest UV was taken |
    /// | <see cref="Milliseconds"/> | The time Match took |
    ///
    /// <see cref="Complete"/> is true when every triangle matched. <see cref="Summary"/> is one
    /// plain line for the run log.
    /// </summary>
    public sealed class PolygonMatchResult
    {
        /// <summary>The record: each triangle's polygon and corner slots. It always passes <see cref="PolygonData.Validate"/>.</summary>
        public PolygonData Data { get; }

        public int TriangleCount { get; }
        public int MatchedTriangleCount { get; }
        public int StandaloneTriangleCount { get; }
        public int PolygonCount { get; }
        public int CompletePolygonCount { get; }
        public int ShortPolygonCount { get; }
        public int PolygonsWithoutTriangleCount { get; }
        public int PointsWithoutVertexCount { get; }
        public int ChoiceCount { get; }
        public int NearestUvCornerCount { get; }
        public double Milliseconds { get; }

        /// <summary>Every triangle matched a polygon.</summary>
        public bool Complete => StandaloneTriangleCount == 0;

        /// <summary>One plain line for the run log.</summary>
        public string Summary { get; }

        internal PolygonMatchResult(PolygonData data, int matched, int complete, int shortPolygons, int withoutTriangle,
            int pointsWithoutVertex, int choices, int nearestUvCorners, double milliseconds)
        {
            Data = data;
            TriangleCount = data.TriangleCount;
            MatchedTriangleCount = matched;
            StandaloneTriangleCount = data.TriangleCount - matched;
            PolygonCount = data.PolygonCount;
            CompletePolygonCount = complete;
            ShortPolygonCount = shortPolygons;
            PolygonsWithoutTriangleCount = withoutTriangle;
            PointsWithoutVertexCount = pointsWithoutVertex;
            ChoiceCount = choices;
            NearestUvCornerCount = nearestUvCorners;
            Milliseconds = milliseconds;
            Summary = string.Format(CultureInfo.InvariantCulture,
                "{0:N0} of {1:N0} triangles matched to the file's polygons, {2:N0} stand alone. " +
                "{3:N0} polygons: {4:N0} complete, {5:N0} short, {6:N0} with no triangle. " +
                "{7:N0} file points without a mesh vertex, {8:N0} choices between equal candidates. {9:F0} ms.",
                matched, TriangleCount, StandaloneTriangleCount,
                PolygonCount, complete, shortPolygons, withoutTriangle,
                pointsWithoutVertex, choices, milliseconds);
        }
    }
}
