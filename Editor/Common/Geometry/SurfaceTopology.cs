using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE SURFACE AS EDGES AND FACES over welded vertices: a corner table (Docs/23, rule 2). It
    /// is the one owner of edge ids. The wireframe draws its edges, edge selection stores them,
    /// Delete and Separate act on its triangles; nothing else numbers edges.
    ///
    /// A corner is one triangle's use of one vertex: corner <c>c = 3t + k</c>. The half-edge of
    /// corner c runs from its vertex to the vertex of the next corner of the same triangle.
    ///
    /// | Array | Size | Holds |
    /// |---|---|---|
    /// | <see cref="CornerVertex"/> | 3T | The welded vertex of each corner |
    /// | <see cref="Twin"/> | 3T | The corner whose half-edge runs the other way along the same edge (the same way for a flipped pair), or -1 on a boundary |
    /// | <see cref="CornerEdge"/> | 3T | The edge of each corner's half-edge, or -1 where the side collapsed (both ends weld to one vertex) |
    /// | <see cref="EdgeV0"/>, <see cref="EdgeV1"/> | E | The two welded ends, V0 &lt; V1 |
    /// | <see cref="EdgeCorner"/> | E | One corner of the edge |
    /// | <see cref="EdgeFlags"/> | E | <see cref="EdgeBoundary"/>, <see cref="EdgeNonManifold"/>, <see cref="EdgeFlippedPair"/>, <see cref="EdgeDiagonal"/> |
    /// | <see cref="PartEdgeOffsets"/> | parts + 1 | Part p's edges are the ids from PartEdgeOffsets[p] up to PartEdgeOffsets[p + 1] |
    ///
    /// IDS ARE DETERMINISTIC: edges are numbered by (V0, V1), so the same mesh always gets the same
    /// ids whatever its triangle order. A PART is one mesh of a multi-mesh session. Parts are built
    /// independently and in parallel; an edge never joins two parts, because the aggregate never
    /// welds across meshes (EditableMeshData.CreateAggregate).
    ///
    /// DOUBLED SHELLS. A double-sided cloth made of two shells with opposite winding at the same
    /// positions welds into one set of vertices, so each of its edges has four triangles. Such an
    /// edge is split into one edge per shell: half-edges running opposite ways are paired by how
    /// well their triangles' normals agree, so front pairs with front and back with back, and each
    /// shell stays a surface of its own. Those edges carry <see cref="EdgeNonManifold"/>.
    ///
    /// Built once per session from the triangles at entry. Its ids never move during a session:
    /// Delete and Separate mark triangles instead of removing them (Docs/24, rule 2).
    /// </summary>
    public sealed class SurfaceTopology
    {
        /// <summary>The edge has one triangle: a hem, a cuff, an opening.</summary>
        public const ushort EdgeBoundary = 1;
        /// <summary>The welded pair has more than two triangles; this edge is one shell's share of it.</summary>
        public const ushort EdgeNonManifold = 2;
        /// <summary>The edge's two triangles run the same way along it (one of them is wound the other way).</summary>
        public const ushort EdgeFlippedPair = 4;
        /// <summary>
        /// The edge lies inside one polygon of the source file: the triangulation made it, Blender has
        /// no such edge (Docs/25). Set by the session's faces after the build; ids do not move.
        /// </summary>
        public const ushort EdgeDiagonal = 8;

        public bool IsDiagonal(int edge) => (EdgeFlags[edge] & EdgeDiagonal) != 0;

        internal void SetDiagonal(int edge, bool on)
        {
            if (on) EdgeFlags[edge] |= EdgeDiagonal;
            else EdgeFlags[edge] = (ushort)(EdgeFlags[edge] & ~EdgeDiagonal);
        }

        public int TriangleCount { get; private set; }
        public int WeldedCount { get; private set; }
        public int EdgeCount { get; private set; }

        public int[] CornerVertex { get; private set; }
        public int[] Twin { get; private set; }
        public int[] CornerEdge { get; private set; }
        public int[] EdgeV0 { get; private set; }
        public int[] EdgeV1 { get; private set; }
        public int[] EdgeCorner { get; private set; }
        public ushort[] EdgeFlags { get; private set; }
        public int[] PartEdgeOffsets { get; private set; }

        /// <summary>Triangles whose three corners weld to fewer than three vertices.</summary>
        public int DegenerateTriangleCount { get; private set; }

        /// <summary>Welded pairs with more than two triangles (doubled shells, fins).</summary>
        public int NonManifoldPairCount { get; private set; }

        public static int Next(int corner) => corner % 3 == 2 ? corner - 2 : corner + 1;
        public static int Prev(int corner) => corner % 3 == 0 ? corner + 2 : corner - 1;

        /// <summary>
        /// Build from split triangles and the weld. With <paramref name="partTriangleOffsets"/>
        /// and <paramref name="partWeldedOffsets"/> (EditableMeshData's owner offsets) each part is
        /// built on its own; a triangle that reaches a vertex outside its part's range is an error.
        /// Without them the whole input is one part.
        /// </summary>
        /// <param name="triangles">Split vertex indices, three per triangle.</param>
        /// <param name="splitToWelded">The weld: split vertex to welded vertex.</param>
        /// <param name="weldedCount">The number of welded vertices.</param>
        /// <param name="weldedPositions">Welded positions; read only to pair the half-edges of a doubled shell.</param>
        public static SurfaceTopology Build(int[] triangles, int[] splitToWelded, int weldedCount, Vector3[] weldedPositions,
            int[] partTriangleOffsets = null, int[] partWeldedOffsets = null)
        {
            if (triangles == null) throw new ArgumentNullException(nameof(triangles));
            if (splitToWelded == null) throw new ArgumentNullException(nameof(splitToWelded));
            if (triangles.Length % 3 != 0) throw new ArgumentException("The triangle list is not a multiple of three.", nameof(triangles));
            if ((partTriangleOffsets == null) != (partWeldedOffsets == null) ||
                (partTriangleOffsets != null && partTriangleOffsets.Length != partWeldedOffsets.Length))
                throw new ArgumentException("Part offsets come in matching pairs.");

            int triangleCount = triangles.Length / 3;
            int[] tOff = partTriangleOffsets ?? new[] { 0, triangleCount };
            int[] wOff = partWeldedOffsets ?? new[] { 0, weldedCount };
            int parts = tOff.Length - 1;
            if (tOff[parts] != triangleCount || wOff[parts] != weldedCount)
                throw new ArgumentException("The part offsets do not cover the triangles and vertices.");

            var topology = new SurfaceTopology
            {
                TriangleCount = triangleCount,
                WeldedCount = weldedCount,
                CornerVertex = new int[triangles.Length],
                Twin = new int[triangles.Length],
                CornerEdge = new int[triangles.Length],
            };
            var built = new PartEdges[parts];
            if (parts == 1) built[0] = BuildPart(topology, triangles, splitToWelded, weldedPositions, tOff[0], tOff[1], wOff[0], wOff[1]);
            else
            {
                try
                {
                    Parallel.For(0, parts, p =>
                        built[p] = BuildPart(topology, triangles, splitToWelded, weldedPositions, tOff[p], tOff[p + 1], wOff[p], wOff[p + 1]));
                }
                catch (AggregateException e) when (e.InnerExceptions.Count > 0)
                {
                    // The caller sees the part's own error, as with one part.
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
                }
            }

            // Concatenate: part p's local edge e becomes PartEdgeOffsets[p] + e.
            topology.PartEdgeOffsets = new int[parts + 1];
            for (int p = 0; p < parts; p++) topology.PartEdgeOffsets[p + 1] = topology.PartEdgeOffsets[p] + built[p].Count;
            int edgeCount = topology.PartEdgeOffsets[parts];
            topology.EdgeCount = edgeCount;
            topology.EdgeV0 = new int[edgeCount];
            topology.EdgeV1 = new int[edgeCount];
            topology.EdgeCorner = new int[edgeCount];
            topology.EdgeFlags = new ushort[edgeCount];
            for (int p = 0; p < parts; p++)
            {
                PartEdges part = built[p];
                int offset = topology.PartEdgeOffsets[p];
                Array.Copy(part.V0, 0, topology.EdgeV0, offset, part.Count);
                Array.Copy(part.V1, 0, topology.EdgeV1, offset, part.Count);
                Array.Copy(part.Corner, 0, topology.EdgeCorner, offset, part.Count);
                Array.Copy(part.Flags, 0, topology.EdgeFlags, offset, part.Count);
                if (offset != 0)
                    for (int c = tOff[p] * 3, end = tOff[p + 1] * 3; c < end; c++)
                        if (topology.CornerEdge[c] >= 0) topology.CornerEdge[c] += offset;
                topology.DegenerateTriangleCount += part.Degenerate;
                topology.NonManifoldPairCount += part.NonManifoldPairs;
            }
            return topology;
        }

        sealed class PartEdges
        {
            public int Count;
            public int[] V0, V1, Corner;
            public ushort[] Flags;
            public int Degenerate, NonManifoldPairs;

            public PartEdges(int capacity)
            {
                V0 = new int[capacity];
                V1 = new int[capacity];
                Corner = new int[capacity];
                Flags = new ushort[capacity];
            }

            public int Add(int v0, int v1, int corner, ushort flags)
            {
                V0[Count] = v0; V1[Count] = v1; Corner[Count] = corner; Flags[Count] = flags;
                return Count++;
            }
        }

        /// <summary>
        /// One part, without hashing: count the half-edges under their lower end, prefix-sum,
        /// scatter, then group each bucket by its upper end. Writes the part's corners into the
        /// shared corner arrays (parts never share a corner) with part-local edge ids.
        /// </summary>
        static PartEdges BuildPart(SurfaceTopology topology, int[] triangles, int[] splitToWelded, Vector3[] weldedPositions,
            int t0, int t1, int w0, int w1)
        {
            int c0 = t0 * 3, c1 = t1 * 3, vertices = w1 - w0;
            int[] cornerVertex = topology.CornerVertex, twin = topology.Twin, cornerEdge = topology.CornerEdge;
            var result = new PartEdges(Math.Max(1, c1 - c0));

            for (int c = c0; c < c1; c++)
            {
                int w = splitToWelded[triangles[c]];
                if (w < w0 || w >= w1) throw new ArgumentException($"Triangle {c / 3} reaches welded vertex {w}, outside its part ({w0} to {w1 - 1}).");
                cornerVertex[c] = w;
                twin[c] = -1;
                cornerEdge[c] = -1;
            }

            // Count each half-edge under its lower end.
            var start = new int[vertices + 1];
            for (int t = t0; t < t1; t++)
            {
                int a = cornerVertex[t * 3], b = cornerVertex[t * 3 + 1], d = cornerVertex[t * 3 + 2];
                if (a == b || b == d || d == a) result.Degenerate++;
                if (a != b) start[Math.Min(a, b) - w0 + 1]++;
                if (b != d) start[Math.Min(b, d) - w0 + 1]++;
                if (d != a) start[Math.Min(d, a) - w0 + 1]++;
            }
            for (int v = 0; v < vertices; v++) start[v + 1] += start[v];

            // Scatter (upper end, corner) into the buckets, in corner order.
            int halfEdges = start[vertices];
            var bucketHi = new int[halfEdges];
            var bucketCorner = new int[halfEdges];
            var fill = new int[vertices];
            for (int c = c0; c < c1; c++)
            {
                int a = cornerVertex[c], b = cornerVertex[Next(c)];
                if (a == b) continue;
                int lo = Math.Min(a, b) - w0, slot = start[lo] + fill[lo]++;
                bucketHi[slot] = Math.Max(a, b);
                bucketCorner[slot] = c;
            }

            var group = new List<int>(8);
            for (int lo = 0; lo < vertices; lo++)
            {
                int from = start[lo], to = start[lo + 1];
                if (from == to) continue;
                SortBucket(bucketHi, bucketCorner, from, to);
                for (int i = from; i < to;)
                {
                    int hi = bucketHi[i], j = i;
                    group.Clear();
                    while (j < to && bucketHi[j] == hi) group.Add(bucketCorner[j++]);
                    AddEdges(topology, result, lo + w0, hi, group, weldedPositions);
                    i = j;
                }
            }

            if (result.Count < result.V0.Length)
            {
                Array.Resize(ref result.V0, result.Count);
                Array.Resize(ref result.V1, result.Count);
                Array.Resize(ref result.Corner, result.Count);
                Array.Resize(ref result.Flags, result.Count);
            }
            return result;
        }

        /// <summary>Sort one bucket by (upper end, corner). Buckets hold about six entries; a fan vertex can hold thousands.</summary>
        static void SortBucket(int[] hi, int[] corner, int from, int to)
        {
            int n = to - from;
            if (n > 32)
            {
                var keys = new long[n];
                for (int i = 0; i < n; i++) keys[i] = ((long)hi[from + i] << 32) | (uint)corner[from + i];
                Array.Sort(keys);
                for (int i = 0; i < n; i++) { hi[from + i] = (int)(keys[i] >> 32); corner[from + i] = (int)(keys[i] & 0xFFFFFFFF); }
                return;
            }
            for (int i = from + 1; i < to; i++)
            {
                int h = hi[i], c = corner[i], j = i - 1;
                while (j >= from && (hi[j] > h || (hi[j] == h && corner[j] > c)))
                {
                    hi[j + 1] = hi[j];
                    corner[j + 1] = corner[j];
                    j--;
                }
                hi[j + 1] = h;
                corner[j + 1] = c;
            }
        }

        /// <summary>The half-edges between welded vertices lo and hi, in corner order, become one edge or (a doubled shell) several.</summary>
        static void AddEdges(SurfaceTopology topology, PartEdges result, int lo, int hi, List<int> corners, Vector3[] weldedPositions)
        {
            int[] twin = topology.Twin, cornerEdge = topology.CornerEdge;
            if (corners.Count == 1)
            {
                cornerEdge[corners[0]] = result.Add(lo, hi, corners[0], EdgeBoundary);
                return;
            }
            if (corners.Count == 2)
            {
                int a = corners[0], b = corners[1];
                ushort flags = Forward(topology, a, lo) == Forward(topology, b, lo) ? EdgeFlippedPair : (ushort)0;
                int e = result.Add(lo, hi, a, flags);
                cornerEdge[a] = cornerEdge[b] = e;
                twin[a] = b;
                twin[b] = a;
                return;
            }

            // More than two triangles on one welded pair: pair half-edges that run opposite ways,
            // best-agreeing normals first. Ties go to the lower corners, so the result is fixed.
            result.NonManifoldPairs++;
            var forward = new List<int>();
            var backward = new List<int>();
            foreach (int c in corners) (Forward(topology, c, lo) ? forward : backward).Add(c);
            var candidates = new List<(float score, int f, int b)>(forward.Count * backward.Count);
            foreach (int f in forward)
                foreach (int b in backward)
                    candidates.Add((Vector3.Dot(TriangleNormal(topology, f / 3, weldedPositions), TriangleNormal(topology, b / 3, weldedPositions)), f, b));
            candidates.Sort((x, y) =>
            {
                int byScore = y.score.CompareTo(x.score);
                if (byScore != 0) return byScore;
                int byForward = x.f.CompareTo(y.f);
                return byForward != 0 ? byForward : x.b.CompareTo(y.b);
            });
            var paired = new HashSet<int>();
            foreach (var (_, f, b) in candidates)
            {
                if (paired.Contains(f) || paired.Contains(b)) continue;
                paired.Add(f);
                paired.Add(b);
                int e = result.Add(lo, hi, Math.Min(f, b), EdgeNonManifold);
                cornerEdge[f] = cornerEdge[b] = e;
                twin[f] = b;
                twin[b] = f;
            }
            foreach (int c in corners)
                if (!paired.Contains(c))
                    cornerEdge[c] = result.Add(lo, hi, c, (ushort)(EdgeNonManifold | EdgeBoundary));
        }

        /// <summary>Does corner c's half-edge run from lo to hi?</summary>
        static bool Forward(SurfaceTopology topology, int corner, int lo) => topology.CornerVertex[corner] == lo;

        static Vector3 TriangleNormal(SurfaceTopology topology, int triangle, Vector3[] weldedPositions)
        {
            if (weldedPositions == null) return Vector3.zero;
            int[] v = topology.CornerVertex;
            Vector3 a = weldedPositions[v[triangle * 3]], b = weldedPositions[v[triangle * 3 + 1]], c = weldedPositions[v[triangle * 3 + 2]];
            return Vector3.Cross(b - a, c - a).normalized;
        }

        // Boundary edges at each vertex (CSR), built on the first boundary walk.
        int[] _boundaryOffsets, _boundaryEdges;

        public bool IsBoundary(int edge) => (EdgeFlags[edge] & EdgeBoundary) != 0;

        /// <summary>
        /// THE BOUNDARY LOOP through a boundary edge: the open rim it belongs to (a hem, a cuff, a
        /// neckline, an opening), as Blender's loop select follows a boundary. From each end the walk
        /// steps to the one other boundary edge at that vertex; it stops where a vertex has none (a
        /// dead end) or more than one (two rims touching at a vertex), and when it comes back round.
        /// Edges are returned in walking order. Works on triangles: it needs no quads. Empty for an
        /// edge that is not on a boundary.
        /// </summary>
        public List<int> BoundaryLoop(int edge)
        {
            var loop = new List<int>();
            if ((uint)edge >= (uint)EdgeCount || !IsBoundary(edge)) return loop;
            EnsureBoundaryIndex();
            var seen = new HashSet<int> { edge };
            loop.Add(edge);
            bool closed = Walk(edge, EdgeV1[edge], seen, loop, prepend: false);
            if (!closed) Walk(edge, EdgeV0[edge], seen, loop, prepend: true);
            return loop;
        }

        /// <summary>Walk from <paramref name="start"/> through <paramref name="vertex"/>; true when the walk returned to the start.</summary>
        bool Walk(int start, int vertex, HashSet<int> seen, List<int> loop, bool prepend)
        {
            int current = start;
            while (true)
            {
                int next = -1, count = 0;
                for (int i = _boundaryOffsets[vertex]; i < _boundaryOffsets[vertex + 1]; i++)
                {
                    int e = _boundaryEdges[i];
                    if (e == current) continue;
                    next = e;
                    count++;
                }
                if (count != 1) return false;
                if (next == start) return true;
                if (!seen.Add(next)) return false;
                if (prepend) loop.Insert(0, next); else loop.Add(next);
                vertex = EdgeV0[next] == vertex ? EdgeV1[next] : EdgeV0[next];
                current = next;
            }
        }

        void EnsureBoundaryIndex()
        {
            if (_boundaryOffsets != null) return;
            var offsets = new int[WeldedCount + 1];
            for (int e = 0; e < EdgeCount; e++)
                if (IsBoundary(e)) { offsets[EdgeV0[e] + 1]++; offsets[EdgeV1[e] + 1]++; }
            for (int v = 0; v < WeldedCount; v++) offsets[v + 1] += offsets[v];
            var edges = new int[offsets[WeldedCount]];
            var fill = new int[WeldedCount];
            for (int e = 0; e < EdgeCount; e++)
            {
                if (!IsBoundary(e)) continue;
                edges[offsets[EdgeV0[e]] + fill[EdgeV0[e]]++] = e;
                edges[offsets[EdgeV1[e]] + fill[EdgeV1[e]]++] = e;
            }
            _boundaryEdges = edges;
            _boundaryOffsets = offsets;
        }

        /// <summary>The edge ends as interleaved pairs (V0, V1, V0, V1, ...), the layout the overlay uploads.</summary>
        public void CopyEdgePairs(uint[] destination)
        {
            if (destination == null || destination.Length < EdgeCount * 2) throw new ArgumentException("The destination holds fewer than two entries per edge.", nameof(destination));
            for (int e = 0; e < EdgeCount; e++)
            {
                destination[e * 2] = (uint)EdgeV0[e];
                destination[e * 2 + 1] = (uint)EdgeV1[e];
            }
        }
    }
}
