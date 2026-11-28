using System;

namespace BaviGeometry.Common
{
    /// <summary>
    /// BLENDER'S MESH AS ITS FBX IMPORTER MAKES IT, built from the file's points and polygons
    /// (Docs/25, "Walking like Blender"). The loop walks (<see cref="EdgeLoopWalk"/>,
    /// <see cref="BoundaryWalk"/>, <see cref="EdgeRingWalk"/>, <see cref="FaceLoopWalk"/>) read
    /// only this, so they see the mesh Blender sees when it imports the same file.
    ///
    /// A POINT is a file point (an FBX control point). Blender makes one vertex of each, so a point
    /// here is Blender's vertex. A CORNER is one polygon's use of one point, numbered as in
    /// <see cref="PolygonData.PolygonPoints"/>. The SIDE of corner c runs from its point to the
    /// point of the next corner of the same polygon.
    ///
    /// | Member | Holds |
    /// |---|---|
    /// | <see cref="CornerPoint"/>, <see cref="CornerPolygon"/> | The point and the polygon of each corner, in the file's corner order |
    /// | <see cref="CornerEdge"/> | The edge of each corner's side, or -1 for a removed polygon's corner |
    /// | <see cref="EdgeA"/>, <see cref="EdgeB"/> | The two ends of each edge, A &lt; B |
    /// | <see cref="EdgePolygonCount"/>, <see cref="EdgeCorner"/> | The corners whose sides lie on each edge, in Blender's order (below) |
    /// | <see cref="PointEdgeCount"/>, <see cref="PointEdge"/> | The edges at each point |
    /// | <see cref="PointPolygonCount"/> | The polygons at each point (Blender's "faces at a vertex") |
    ///
    /// REMOVED POLYGONS. Blender 4.3's FBX importer runs the mesh validation on what it read
    /// (<c>mesh.validate</c> in <c>import_fbx.py</c>, <c>blen_read_geom</c>). That removes a polygon
    /// with fewer than 3 corners, one naming a point out of range, one using a point twice, and one
    /// whose point set equals another polygon's. <see cref="Build"/> removes the same ones (the
    /// reasons are <see cref="PolygonRemoval"/>). A removed polygon keeps its id, is not
    /// <see cref="IsAlive"/>, and has no edges. Of polygons with one point set, the lowest id is
    /// kept. Blender keeps the first one after sorting all polygons by their sorted point lists.
    /// Its sort (TBB's, which hands fewer than 500 items to the C++ library's) is not stable. Below
    /// the C++ library's insertion-sort size (16 or 32 items, by compiler) equal polygons keep
    /// their order, so Blender keeps the lowest id too; on a larger mesh the choice depends on the
    /// sort's partitioning, which no rule pins. The project's FBX files have no such pairs
    /// (critique F6).
    ///
    /// EDGES are the different point pairs among the live polygons' sides. Edge ids are ordered by
    /// (A, B), so the same polygons always give the same ids. Every edge has at least one polygon:
    /// Blender's wire edges (edges with no face) do not exist here.
    ///
    /// | An edge with | Is called |
    /// |---|---|
    /// | 1 polygon | open (Blender: boundary) |
    /// | 2 polygons | inner (manifold) |
    /// | 3 or more | non-manifold |
    ///
    /// BLENDER'S ORDER (Docs/25, rules RO1 and RO2). Blender makes faces in the file's polygon
    /// order, and an edge's face list starts at the face made last. So <see cref="EdgeCorner"/>
    /// lists the newest polygon (the highest id) first, then the rest from the oldest up. Corners
    /// keep the file's order, never Unity's reversed order. Three answers depend on this order: a
    /// hub tie, the face loop from an edge with no quad beside it, and an inner loop through a
    /// point whose polygons do not form one fan.
    ///
    /// Immutable once built. The two input arrays are not copied, so the caller must not change
    /// them afterwards.
    /// </summary>
    public sealed class PolygonMesh
    {
        readonly int[] _polygonStart;
        readonly int[] _polygonPoints;
        readonly PolygonRemoval[] _removal;
        readonly int[] _cornerPolygon;
        readonly int[] _cornerEdge;
        readonly int[] _edgeA;
        readonly int[] _edgeB;
        readonly int[] _edgeCornerStart;
        readonly int[] _edgeCorners;
        readonly int[] _pointEdgeStart;
        readonly int[] _pointEdges;
        readonly int[] _pointPolygonCount;

        public int PointCount { get; }
        public int PolygonCount => _removal.Length;
        public int CornerCount => _polygonPoints.Length;
        public int EdgeCount => _edgeA.Length;

        /// <summary>Polygons the import clean-up removed (<see cref="PolygonRemoval"/>).</summary>
        public int DeadPolygonCount { get; }

        PolygonMesh(int pointCount, int[] polygonStart, int[] polygonPoints, PolygonRemoval[] removal, int deadCount,
            int[] cornerPolygon, int[] cornerEdge, int[] edgeA, int[] edgeB, int[] edgeCornerStart, int[] edgeCorners,
            int[] pointEdgeStart, int[] pointEdges, int[] pointPolygonCount)
        {
            PointCount = pointCount;
            _polygonStart = polygonStart;
            _polygonPoints = polygonPoints;
            _removal = removal;
            DeadPolygonCount = deadCount;
            _cornerPolygon = cornerPolygon;
            _cornerEdge = cornerEdge;
            _edgeA = edgeA;
            _edgeB = edgeB;
            _edgeCornerStart = edgeCornerStart;
            _edgeCorners = edgeCorners;
            _pointEdgeStart = pointEdgeStart;
            _pointEdges = pointEdges;
            _pointPolygonCount = pointPolygonCount;
        }

        // ---------------------------------------------------------------- polygons and corners

        /// <summary>False when the import clean-up removed the polygon; it then has no edges.</summary>
        public bool IsAlive(int polygon) => _removal[polygon] == PolygonRemoval.None;

        public PolygonRemoval Removal(int polygon) => _removal[polygon];

        public int PolygonSize(int polygon) => _polygonStart[polygon + 1] - _polygonStart[polygon];

        /// <summary>The polygon's first corner; its corners are this one up to <see cref="PolygonSize"/> - 1 further.</summary>
        public int FirstCorner(int polygon) => _polygonStart[polygon];

        /// <summary>The edge of the polygon's side <paramref name="side"/> (from its corner <paramref name="side"/> to the next), or -1 when the polygon was removed.</summary>
        public int PolygonEdge(int polygon, int side) => _cornerEdge[_polygonStart[polygon] + side];

        public int CornerPoint(int corner) => _polygonPoints[corner];
        public int CornerPolygon(int corner) => _cornerPolygon[corner];

        /// <summary>The edge of the corner's side (from its point to the next corner's), or -1 when its polygon was removed.</summary>
        public int CornerEdge(int corner) => _cornerEdge[corner];

        /// <summary>The next corner of the same polygon, in the file's corner order.</summary>
        public int NextCorner(int corner)
        {
            int polygon = _cornerPolygon[corner];
            return corner + 1 == _polygonStart[polygon + 1] ? _polygonStart[polygon] : corner + 1;
        }

        /// <summary>The previous corner of the same polygon, in the file's corner order.</summary>
        public int PreviousCorner(int corner)
        {
            int polygon = _cornerPolygon[corner];
            return corner == _polygonStart[polygon] ? _polygonStart[polygon + 1] - 1 : corner - 1;
        }

        // ---------------------------------------------------------------- edges

        public int EdgeA(int edge) => _edgeA[edge];
        public int EdgeB(int edge) => _edgeB[edge];

        /// <summary>The edge's other end from <paramref name="point"/>.</summary>
        public int OtherEnd(int edge, int point) => _edgeA[edge] == point ? _edgeB[edge] : _edgeA[edge];

        /// <summary>How many live polygons have a side on the edge: 1 open, 2 inner, 3 or more non-manifold. Never 0.</summary>
        public int EdgePolygonCount(int edge) => _edgeCornerStart[edge + 1] - _edgeCornerStart[edge];

        /// <summary>
        /// The <paramref name="i"/>-th corner whose side lies on the edge, in Blender's order: the
        /// newest polygon first, then the rest from the oldest up.
        /// </summary>
        public int EdgeCorner(int edge, int i) => _edgeCorners[_edgeCornerStart[edge] + i];

        /// <summary>The polygon of <see cref="EdgeCorner"/>.</summary>
        public int EdgePolygon(int edge, int i) => _cornerPolygon[_edgeCorners[_edgeCornerStart[edge] + i]];

        public bool IsOpenEdge(int edge) => EdgePolygonCount(edge) == 1;
        public bool IsInnerEdge(int edge) => EdgePolygonCount(edge) == 2;

        /// <summary>The edge between points <paramref name="a"/> and <paramref name="b"/> in either order, or -1 when no live polygon has that side (a triangulation's diagonal, for example).</summary>
        public int FindEdge(int a, int b)
        {
            if (a == b || (uint)a >= (uint)PointCount || (uint)b >= (uint)PointCount) return -1;
            for (int i = _pointEdgeStart[a]; i < _pointEdgeStart[a + 1]; i++)
            {
                int edge = _pointEdges[i];
                if (_edgeA[edge] == b || _edgeB[edge] == b) return edge;
            }
            return -1;
        }

        // ---------------------------------------------------------------- points

        /// <summary>The edges at the point. All of them have a polygon, so this is Blender's count of non-wire edges.</summary>
        public int PointEdgeCount(int point) => _pointEdgeStart[point + 1] - _pointEdgeStart[point];

        public int PointEdge(int point, int i) => _pointEdges[_pointEdgeStart[point] + i];

        /// <summary>The live polygons that have a corner at the point.</summary>
        public int PointPolygonCount(int point) => _pointPolygonCount[point];

        // ---------------------------------------------------------------- steps the walks share

        /// <summary>
        /// The polygon's other side at <paramref name="point"/>: <paramref name="corner"/>'s side has
        /// <paramref name="point"/> at one end, and a polygon has two sides at each of its points.
        /// Returns the corner of that other side.
        /// </summary>
        internal int OtherCornerAt(int corner, int point) =>
            _polygonPoints[corner] == point ? PreviousCorner(corner) : NextCorner(corner);

        /// <summary>For an inner edge, the other polygon's corner on the same edge; -1 when the edge is open or non-manifold.</summary>
        internal int CornerAcross(int corner)
        {
            int edge = _cornerEdge[corner];
            if (edge < 0 || EdgePolygonCount(edge) != 2) return -1;
            int first = _edgeCorners[_edgeCornerStart[edge]];
            return first == corner ? _edgeCorners[_edgeCornerStart[edge] + 1] : first;
        }

        /// <summary>The corner of <paramref name="polygon"/> whose side lies on the edge, or -1 when the polygon has no side there.</summary>
        internal int CornerIn(int edge, int polygon)
        {
            for (int i = _edgeCornerStart[edge]; i < _edgeCornerStart[edge + 1]; i++)
                if (_cornerPolygon[_edgeCorners[i]] == polygon) return _edgeCorners[i];
            return -1;
        }

        internal void CheckEdge(int edge, string parameterName)
        {
            if ((uint)edge >= (uint)EdgeCount)
                throw new ArgumentOutOfRangeException(parameterName, edge, $"The mesh has {EdgeCount} edges.");
        }

        // ---------------------------------------------------------------- build

        /// <summary>
        /// Build the walk mesh from a file's points and polygons, removing what Blender's import
        /// removes (see the class summary).
        /// </summary>
        /// <param name="pointCount">The number of file points (Blender's vertices).</param>
        /// <param name="polygonStart">P + 1 entries: polygon p's corners are polygonPoints[polygonStart[p]] up to polygonPoints[polygonStart[p + 1]]. As <see cref="PolygonData.PolygonStart"/>.</param>
        /// <param name="polygonPoints">The point of each corner, in the file's corner order. As <see cref="PolygonData.PolygonPoints"/>.</param>
        public static PolygonMesh Build(int pointCount, int[] polygonStart, int[] polygonPoints)
        {
            if (polygonStart == null) throw new ArgumentNullException(nameof(polygonStart));
            if (polygonPoints == null) throw new ArgumentNullException(nameof(polygonPoints));
            if (pointCount < 0) throw new ArgumentOutOfRangeException(nameof(pointCount), pointCount, "A point count cannot be negative.");
            if (polygonStart.Length < 1 || polygonStart[0] != 0 || polygonStart[polygonStart.Length - 1] != polygonPoints.Length)
                throw new ArgumentException("The polygon starts must begin at 0 and end at the corner count.", nameof(polygonStart));

            int polygons = polygonStart.Length - 1, corners = polygonPoints.Length;
            for (int p = 0; p < polygons; p++)
                if (polygonStart[p + 1] < polygonStart[p])
                    throw new ArgumentException($"Polygon {p} ends before it starts.", nameof(polygonStart));

            var cornerPolygon = new int[corners];
            var removal = new PolygonRemoval[polygons];
            RemoveInvalidPolygons(pointCount, polygonStart, polygonPoints, cornerPolygon, removal);
            RemoveRepeatedPointSets(pointCount, polygonStart, polygonPoints, removal);
            int dead = 0;
            for (int p = 0; p < polygons; p++) if (removal[p] != PolygonRemoval.None) dead++;

            var cornerEdge = new int[corners];
            BuildEdges(pointCount, polygonStart, polygonPoints, removal, cornerEdge,
                out int[] edgeA, out int[] edgeB, out int[] edgeCornerStart, out int[] edgeCorners);

            // Edges and polygons at each point.
            int edges = edgeA.Length;
            var pointEdgeStart = new int[pointCount + 1];
            for (int e = 0; e < edges; e++) { pointEdgeStart[edgeA[e] + 1]++; pointEdgeStart[edgeB[e] + 1]++; }
            for (int v = 0; v < pointCount; v++) pointEdgeStart[v + 1] += pointEdgeStart[v];
            var pointEdges = new int[2 * edges];
            var cursor = (int[])pointEdgeStart.Clone();
            for (int e = 0; e < edges; e++) { pointEdges[cursor[edgeA[e]]++] = e; pointEdges[cursor[edgeB[e]]++] = e; }

            var pointPolygonCount = new int[pointCount];
            for (int p = 0; p < polygons; p++)
            {
                if (removal[p] != PolygonRemoval.None) continue;
                for (int c = polygonStart[p]; c < polygonStart[p + 1]; c++) pointPolygonCount[polygonPoints[c]]++;
            }

            return new PolygonMesh(pointCount, polygonStart, polygonPoints, removal, dead, cornerPolygon, cornerEdge,
                edgeA, edgeB, edgeCornerStart, edgeCorners, pointEdgeStart, pointEdges, pointPolygonCount);
        }

        /// <summary>Blender's first validation pass: fewer than 3 corners, a point out of range, a point used twice.</summary>
        static void RemoveInvalidPolygons(int pointCount, int[] polygonStart, int[] polygonPoints, int[] cornerPolygon,
            PolygonRemoval[] removal)
        {
            // seen[point] == p + 1 while polygon p is checked: one pass finds a repeated point.
            var seen = new int[pointCount];
            for (int p = 0; p < removal.Length; p++)
            {
                int start = polygonStart[p], end = polygonStart[p + 1];
                for (int c = start; c < end; c++) cornerPolygon[c] = p;
                if (end - start < 3) { removal[p] = PolygonRemoval.TooFewCorners; continue; }
                for (int c = start; c < end; c++)
                {
                    int point = polygonPoints[c];
                    if ((uint)point >= (uint)pointCount) { removal[p] = PolygonRemoval.PointOutOfRange; break; }
                    if (seen[point] == p + 1) { removal[p] = PolygonRemoval.RepeatedPoint; break; }
                    seen[point] = p + 1;
                }
            }
        }

        /// <summary>
        /// Blender's second pass: of live polygons with one point set (in any corner order), only
        /// one stays. Candidates share their lowest point, so polygons are grouped by it; within a
        /// group a size and an order-free hash rule most pairs out before the exact test.
        /// </summary>
        static void RemoveRepeatedPointSets(int pointCount, int[] polygonStart, int[] polygonPoints, PolygonRemoval[] removal)
        {
            int polygons = removal.Length;
            var lowest = new int[polygons];
            var hash = new ulong[polygons];
            var groupStart = new int[pointCount + 1];
            for (int p = 0; p < polygons; p++)
            {
                if (removal[p] != PolygonRemoval.None) { lowest[p] = -1; continue; }
                int low = int.MaxValue;
                ulong h = 0;
                for (int c = polygonStart[p]; c < polygonStart[p + 1]; c++)
                {
                    int point = polygonPoints[c];
                    if (point < low) low = point;
                    h += Mix((ulong)point);
                }
                lowest[p] = low;
                hash[p] = h;
                groupStart[low + 1]++;
            }
            for (int v = 0; v < pointCount; v++) groupStart[v + 1] += groupStart[v];
            var grouped = new int[groupStart[pointCount]];
            var cursor = (int[])groupStart.Clone();
            for (int p = 0; p < polygons; p++) if (lowest[p] >= 0) grouped[cursor[lowest[p]]++] = p;

            // Within a group polygons are in id order, so the kept one of a set is its lowest id.
            var mark = new int[pointCount];
            int stamp = 0;
            for (int v = 0; v < pointCount; v++)
            {
                for (int i = groupStart[v] + 1; i < groupStart[v + 1]; i++)
                {
                    int p = grouped[i];
                    int size = polygonStart[p + 1] - polygonStart[p];
                    for (int j = groupStart[v]; j < i; j++)
                    {
                        int q = grouped[j];
                        if (removal[q] != PolygonRemoval.None || hash[q] != hash[p] || polygonStart[q + 1] - polygonStart[q] != size) continue;
                        stamp++;
                        for (int c = polygonStart[q]; c < polygonStart[q + 1]; c++) mark[polygonPoints[c]] = stamp;
                        bool same = true;
                        for (int c = polygonStart[p]; c < polygonStart[p + 1] && same; c++) same = mark[polygonPoints[c]] == stamp;
                        if (same) { removal[p] = PolygonRemoval.SamePointsAsAnother; break; }
                    }
                }
            }
        }

        /// <summary>A 64-bit mixer (splitmix64's finaliser); summed over a polygon's points it does not depend on their order.</summary>
        static ulong Mix(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }

        /// <summary>
        /// Number the edges and list each edge's corners in Blender's order. Every live side is
        /// keyed by its lower end and grouped by it; a group is sorted by (higher end, corner).
        /// Equal higher ends are one edge, and its corners come out in id order, because a live
        /// polygon has at most one side on an edge (it cannot use a point twice).
        /// </summary>
        static void BuildEdges(int pointCount, int[] polygonStart, int[] polygonPoints, PolygonRemoval[] removal, int[] cornerEdge,
            out int[] edgeA, out int[] edgeB, out int[] edgeCornerStart, out int[] edgeCorners)
        {
            int polygons = removal.Length;
            var groupStart = new int[pointCount + 1];
            for (int p = 0; p < polygons; p++)
            {
                int start = polygonStart[p], end = polygonStart[p + 1];
                if (removal[p] != PolygonRemoval.None)
                {
                    for (int c = start; c < end; c++) cornerEdge[c] = -1;
                    continue;
                }
                for (int c = start; c < end; c++)
                {
                    int a = polygonPoints[c], b = polygonPoints[c + 1 == end ? start : c + 1];
                    groupStart[(a < b ? a : b) + 1]++;
                }
            }
            for (int v = 0; v < pointCount; v++) groupStart[v + 1] += groupStart[v];
            int sides = groupStart[pointCount];

            // Key: higher end in the top half, corner in the bottom half.
            var keys = new long[sides];
            var cursor = (int[])groupStart.Clone();
            for (int p = 0; p < polygons; p++)
            {
                if (removal[p] != PolygonRemoval.None) continue;
                int start = polygonStart[p], end = polygonStart[p + 1];
                for (int c = start; c < end; c++)
                {
                    int a = polygonPoints[c], b = polygonPoints[c + 1 == end ? start : c + 1];
                    int low = a < b ? a : b, high = a < b ? b : a;
                    keys[cursor[low]++] = ((long)high << 32) | (uint)c;
                }
            }

            var a0 = new int[sides];
            var b0 = new int[sides];
            edgeCornerStart = new int[sides + 1];
            edgeCorners = new int[sides];
            int edges = 0, written = 0;
            for (int v = 0; v < pointCount; v++)
            {
                int start = groupStart[v], end = groupStart[v + 1];
                if (end - start > 24) Array.Sort(keys, start, end - start);
                else
                    for (int i = start + 1; i < end; i++)
                    {
                        long key = keys[i];
                        int j = i - 1;
                        while (j >= start && keys[j] > key) { keys[j + 1] = keys[j]; j--; }
                        keys[j + 1] = key;
                    }

                for (int i = start; i < end;)
                {
                    int high = (int)(keys[i] >> 32);
                    int j = i + 1;
                    while (j < end && (int)(keys[j] >> 32) == high) j++;
                    int edge = edges++;
                    a0[edge] = v;
                    b0[edge] = high;
                    edgeCornerStart[edge] = written;
                    // Blender's order: the newest polygon (the last corner) first, then from the oldest up.
                    edgeCorners[written++] = (int)(keys[j - 1] & 0xFFFFFFFFL);
                    for (int k = i; k < j - 1; k++) edgeCorners[written++] = (int)(keys[k] & 0xFFFFFFFFL);
                    for (int k = i; k < j; k++) cornerEdge[(int)(keys[k] & 0xFFFFFFFFL)] = edge;
                    i = j;
                }
            }
            edgeCornerStart[edges] = written;

            Array.Resize(ref a0, edges);
            Array.Resize(ref b0, edges);
            Array.Resize(ref edgeCornerStart, edges + 1);
            edgeA = a0;
            edgeB = b0;
        }
    }
}
