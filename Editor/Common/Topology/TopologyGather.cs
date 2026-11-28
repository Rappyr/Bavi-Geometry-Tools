using System;
using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHAT RIDES WITH A MESH THROUGH A TOPOLOGY OPERATION, gathered through its plan (Docs/24,
    /// "What is carried" and "What every operation does to each kind of data"). Pure: arrays in,
    /// arrays out, so each gather is tested alone.
    ///
    /// | Gather | Rule |
    /// |---|---|
    /// | <see cref="Vertices{T}(T[], TopologyPlan)"/> | Any per-split-vertex array: each output vertex takes its source vertex's value; a Split Faces copy takes its original's |
    /// | <see cref="Triangles{T}(T[], TopologyPlan)"/> | Any per-triangle array: each output triangle takes its source triangle's value |
    /// | <see cref="Weld(int[], TopologyPlan)"/> | The weld restricted to the kept vertices; Split Faces divides each rim welded vertex: the rest keeps it, the piece gets a new one at the same point |
    /// | <see cref="Welded{T}(T[], TopologyWeld)"/> | Any per-welded-vertex array (vertex groups, the selection), through the gathered weld; a divided vertex's piece side takes the same value |
    /// | <see cref="Polygons(PolygonData, TopologyPlan)"/> | Kept polygons renumbered in file order, unused file points dropped; Split Faces gives the piece's corners on the rim new file points, so the walk sees an opening there, as Blender does |
    ///
    /// Over several source meshes (Join) the generic gathers are the <c>...FromEach</c> forms, named
    /// apart so an array of arrays can never be taken for one source's array.
    ///
    /// Every gather refuses a source array whose length is not the plan's source count: a remap
    /// mistake stops with a message, it never pads or truncates (Docs/24, "the six silent drops").
    /// Nothing is reordered: a gather is <c>out[i] = in[map[i]]</c>, with the plan's ascending maps.
    /// </summary>
    public static class TopologyGather
    {
        // ---------------------------------------------------------------- per vertex, per triangle

        /// <summary>Per output split vertex: the value of its source vertex in <paramref name="source"/> (one source mesh).</summary>
        public static T[] Vertices<T>(T[] source, TopologyPlan plan) => VerticesFromEach(new[] { source }, plan);

        /// <summary>Per output split vertex: the value of its source vertex, from that vertex's source mesh's array.</summary>
        public static T[] VerticesFromEach<T>(IReadOnlyList<T[]> sources, TopologyPlan plan)
        {
            CheckSources(sources, plan, plan.SourceVertexCounts, "vertex");
            var result = new T[plan.VertexCount];
            int[] map = plan.VertexSource;
            for (int i = 0; i < result.Length; i++) result[i] = sources[plan.SourceMeshOfVertex(i)][map[i]];
            return result;
        }

        /// <summary>Per output triangle: the value of its source triangle in <paramref name="source"/> (one source mesh).</summary>
        public static T[] Triangles<T>(T[] source, TopologyPlan plan) => TrianglesFromEach(new[] { source }, plan);

        /// <summary>Per output triangle: the value of its source triangle, from that triangle's source mesh's array.</summary>
        public static T[] TrianglesFromEach<T>(IReadOnlyList<T[]> sources, TopologyPlan plan)
        {
            CheckSources(sources, plan, plan.SourceTriangleCounts, "triangle");
            var result = new T[plan.TriangleCount];
            int[] map = plan.TriangleSource;
            for (int t = 0; t < result.Length; t++) result[t] = sources[plan.SourceMeshOfTriangle(t)][map[t]];
            return result;
        }

        /// <summary>Per output welded vertex: the value of its source welded vertex in <paramref name="sourceWelded"/> (one source mesh).</summary>
        public static T[] Welded<T>(T[] sourceWelded, TopologyWeld weld) => WeldedFromEach(new[] { sourceWelded }, weld);

        /// <summary>Per output welded vertex: the value of its source welded vertex, from that vertex's source mesh's array.</summary>
        public static T[] WeldedFromEach<T>(IReadOnlyList<T[]> sourcesWelded, TopologyWeld weld)
        {
            if (weld == null) throw new ArgumentNullException(nameof(weld));
            if (sourcesWelded == null) throw new ArgumentNullException(nameof(sourcesWelded));
            if (sourcesWelded.Count != weld.SourceWeldedCounts.Length) throw new ArgumentException($"{sourcesWelded.Count} arrays for {weld.SourceWeldedCounts.Length} source meshes.", nameof(sourcesWelded));
            for (int m = 0; m < sourcesWelded.Count; m++)
            {
                if (sourcesWelded[m] == null) throw new ArgumentNullException(nameof(sourcesWelded), $"The array of source {m} is missing.");
                if (sourcesWelded[m].Length != weld.SourceWeldedCounts[m])
                    throw new ArgumentException($"Source {m} has {weld.SourceWeldedCounts[m]} welded vertices; its array has {sourcesWelded[m].Length} entries.", nameof(sourcesWelded));
            }
            var result = new T[weld.WeldedCount];
            for (int w = 0; w < result.Length; w++) result[w] = sourcesWelded[weld.SourceMeshOfWelded(w)][weld.WeldedSource[w]];
            return result;
        }

        static void CheckSources<T>(IReadOnlyList<T[]> sources, TopologyPlan plan, int[] counts, string what)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            if (sources.Count != plan.SourceCount) throw new ArgumentException($"{sources.Count} arrays for a plan over {plan.SourceCount} meshes.", nameof(sources));
            for (int m = 0; m < sources.Count; m++)
            {
                if (sources[m] == null) throw new ArgumentNullException(nameof(sources), $"The array of source {m} is missing.");
                if (sources[m].Length != counts[m])
                    throw new ArgumentException($"Source {m} has {counts[m]} {what}s; its array has {sources[m].Length} entries.", nameof(sources));
            }
        }

        // ---------------------------------------------------------------- the weld

        /// <summary>The output's weld, from the source's split-to-welded map (one source mesh).</summary>
        public static TopologyWeld Weld(int[] sourceSplitToWelded, TopologyPlan plan) => Weld(new[] { sourceSplitToWelded }, plan);

        /// <summary>
        /// The output's weld. Two output split vertices share a welded vertex when they come from one
        /// source mesh and one source welded vertex, and, under Split Faces, from the same side of the
        /// rim. Kept welded vertices are numbered in ascending source order (source mesh by source
        /// mesh, so Join parts never weld); the piece's new ones follow, also ascending.
        /// </summary>
        public static TopologyWeld Weld(IReadOnlyList<int[]> sourceSplitToWelded, TopologyPlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            CheckSources(sourceSplitToWelded, plan, plan.SourceVertexCounts, "vertex");
            int sources = plan.SourceCount, vertices = plan.VertexCount;
            var weldedCounts = new int[sources];
            for (int m = 0; m < sources; m++)
                foreach (int w in sourceSplitToWelded[m])
                {
                    if (w < 0) throw new ArgumentException($"Source {m} has a split vertex without a welded vertex.", nameof(sourceSplitToWelded));
                    if (w >= weldedCounts[m]) weldedCounts[m] = w + 1;
                }

            // Which output vertices go to the piece's side of a divided welded vertex.
            var onPiece = new bool[vertices];
            if (plan.SplitPiece != null)
            {
                var usedBy = new byte[vertices];               // 1: the rest uses it; 2: the piece does
                for (int t = 0; t < plan.TriangleCount; t++)
                {
                    byte side = plan.SplitPiece[t] ? (byte)2 : (byte)1;
                    for (int k = 0; k < 3; k++) usedBy[plan.Triangles[3 * t + k]] |= side;
                }
                var rim = new byte[sources][];
                for (int m = 0; m < sources; m++) rim[m] = new byte[weldedCounts[m]];
                for (int i = 0; i < vertices; i++)
                {
                    if (usedBy[i] == 3) throw new InvalidOperationException($"Output vertex {i} is used by the split piece and by the rest; Split Faces copies every such vertex.");
                    rim[plan.SourceMeshOfVertex(i)][sourceSplitToWelded[plan.SourceMeshOfVertex(i)][plan.VertexSource[i]]] |= usedBy[i];
                }
                for (int i = 0; i < vertices; i++)
                {
                    int m = plan.SourceMeshOfVertex(i);
                    onPiece[i] = usedBy[i] == 2 && rim[m][sourceSplitToWelded[m][plan.VertexSource[i]]] == 3;
                }
            }

            var keptId = new int[sources][];
            var pieceId = new int[sources][];
            for (int m = 0; m < sources; m++)
            {
                keptId[m] = new int[weldedCounts[m]];
                pieceId[m] = new int[weldedCounts[m]];
            }
            for (int i = 0; i < vertices; i++)
            {
                int m = plan.SourceMeshOfVertex(i), w = sourceSplitToWelded[m][plan.VertexSource[i]];
                if (onPiece[i]) pieceId[m][w] = 1;
                else keptId[m][w] = 1;
            }
            int next = 0;
            for (int m = 0; m < sources; m++)
                for (int w = 0; w < weldedCounts[m]; w++) keptId[m][w] = keptId[m][w] != 0 ? next++ : -1;
            int kept = next;
            for (int m = 0; m < sources; m++)
                for (int w = 0; w < weldedCounts[m]; w++) pieceId[m][w] = pieceId[m][w] != 0 ? next++ : -1;

            var weldedSource = new int[next];
            int[] weldedSourceMesh = sources > 1 ? new int[next] : null;
            for (int m = 0; m < sources; m++)
                for (int w = 0; w < weldedCounts[m]; w++)
                {
                    if (keptId[m][w] >= 0) { weldedSource[keptId[m][w]] = w; if (weldedSourceMesh != null) weldedSourceMesh[keptId[m][w]] = m; }
                    if (pieceId[m][w] >= 0) { weldedSource[pieceId[m][w]] = w; if (weldedSourceMesh != null) weldedSourceMesh[pieceId[m][w]] = m; }
                }

            var splitToWelded = new int[vertices];
            var copies = new int[next];
            for (int i = 0; i < vertices; i++)
            {
                int m = plan.SourceMeshOfVertex(i), w = sourceSplitToWelded[m][plan.VertexSource[i]];
                int id = onPiece[i] ? pieceId[m][w] : keptId[m][w];
                splitToWelded[i] = id;
                copies[id]++;
            }
            var weldedToSplit = new int[next][];
            for (int w = 0; w < next; w++) weldedToSplit[w] = new int[copies[w]];
            var fill = new int[next];
            for (int i = 0; i < vertices; i++) weldedToSplit[splitToWelded[i]][fill[splitToWelded[i]]++] = i;

            var map = new WeldMap { OriginalToWelded = splitToWelded, WeldedToOriginal = weldedToSplit, WeldedCount = next };
            return new TopologyWeld(map, weldedSource, weldedSourceMesh, next - kept, weldedCounts);
        }

        // ---------------------------------------------------------------- polygons

        /// <summary>The output's polygons, from the source's (one source mesh); null when the source's are not known.</summary>
        public static PolygonData Polygons(PolygonData source, TopologyPlan plan) => Polygons(new[] { source }, plan, out _);

        /// <summary>
        /// The output's polygons. A source polygon is kept when every one of its triangles is in this
        /// output exactly once (and, under Split Faces, all on one side of the rim); it keeps its
        /// corner slots. A polygon only part of which arrived (a safety net: whole faces are the
        /// rule) leaves its triangles standing alone, counted in <paramref name="brokenPolygons"/>.
        /// A polygon Unity dropped every triangle of stays with the output that keeps the loose
        /// elements (<see cref="TopologyPlan.KeepsLooseElements"/>).
        ///
        /// | Numbering | Order |
        /// |---|---|
        /// | Polygons | The kept ones, ascending, source mesh by source mesh |
        /// | File points | The ones a kept polygon uses, ascending, source mesh by source mesh; then the piece's new points on the rim, ascending |
        ///
        /// Null when no source has polygons. A source without them (null) gives standalone triangles.
        /// The result passes <see cref="PolygonData.Validate"/>, or this throws.
        /// </summary>
        public static PolygonData Polygons(IReadOnlyList<PolygonData> sources, TopologyPlan plan, out int brokenPolygons)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            if (sources.Count != plan.SourceCount) throw new ArgumentException($"{sources.Count} polygon sets for a plan over {plan.SourceCount} meshes.", nameof(sources));
            brokenPolygons = 0;
            bool any = false;
            for (int m = 0; m < sources.Count; m++)
            {
                if (sources[m] == null) continue;
                any = true;
                if (sources[m].TriangleCount != plan.SourceTriangleCounts[m])
                    throw new ArgumentException($"Source {m}'s polygons cover {sources[m].TriangleCount} triangles; the plan's source has {plan.SourceTriangleCounts[m]}.", nameof(sources));
            }
            if (!any) return null;
            int count = sources.Count, outTriangles = plan.TriangleCount;

            // How often each source triangle arrives, and on which side.
            var uses = new int[count][];
            for (int m = 0; m < count; m++) uses[m] = sources[m] != null ? new int[sources[m].TriangleCount] : null;
            var side = new sbyte[count][];                          // per polygon: -1 none yet, 0 rest, 1 piece, 2 both
            for (int m = 0; m < count; m++)
                if (sources[m] != null)
                {
                    side[m] = new sbyte[sources[m].PolygonCount];
                    for (int p = 0; p < side[m].Length; p++) side[m][p] = -1;
                }
            for (int t = 0; t < outTriangles; t++)
            {
                int m = plan.SourceMeshOfTriangle(t), s = plan.TriangleSource[t];
                if (sources[m] == null) continue;
                uses[m][s]++;
                int p = sources[m].TrianglePolygon[s];
                if (p < 0) continue;
                sbyte here = plan.SplitPiece != null && plan.SplitPiece[t] ? (sbyte)1 : (sbyte)0;
                if (side[m][p] == -1) side[m][p] = here;
                else if (side[m][p] != here) side[m][p] = 2;
            }

            // Kept polygons: whole and on one side; or owning no triangle, with the loose elements.
            var newPolygon = new int[count][];
            int polygons = 0;
            for (int m = 0; m < count; m++)
            {
                PolygonData data = sources[m];
                if (data == null) continue;
                var owned = new int[data.PolygonCount];
                var whole = new bool[data.PolygonCount];
                var arrived = new bool[data.PolygonCount];
                for (int p = 0; p < whole.Length; p++) whole[p] = true;
                for (int s = 0; s < data.TriangleCount; s++)
                {
                    int p = data.TrianglePolygon[s];
                    if (p < 0) continue;
                    owned[p]++;
                    if (uses[m][s] != 1) whole[p] = false;
                    if (uses[m][s] > 0) arrived[p] = true;
                }
                newPolygon[m] = new int[data.PolygonCount];
                for (int p = 0; p < data.PolygonCount; p++)
                {
                    bool keep = owned[p] == 0 ? plan.KeepsLooseElements : whole[p] && side[m][p] != 2;
                    if (owned[p] == 0) side[m][p] = 0;
                    newPolygon[m][p] = keep ? polygons++ : -1;
                    if (!keep && arrived[p]) brokenPolygons++;
                }
            }

            // File points: 1 the rest's kept polygons use it, 2 the piece's do; 3 is the rim.
            var pointUse = new byte[count][];
            for (int m = 0; m < count; m++)
            {
                PolygonData data = sources[m];
                if (data == null) continue;
                pointUse[m] = new byte[data.PointCount];
                for (int p = 0; p < data.PolygonCount; p++)
                {
                    if (newPolygon[m][p] < 0) continue;
                    byte bit = side[m][p] == 1 ? (byte)2 : (byte)1;
                    for (int c = data.PolygonStart[p]; c < data.PolygonStart[p + 1]; c++) pointUse[m][data.PolygonPoints[c]] |= bit;
                }
            }
            var keptPoint = new int[count][];
            var piecePoint = new int[count][];
            int points = 0;
            for (int m = 0; m < count; m++)
            {
                if (sources[m] == null) continue;
                keptPoint[m] = new int[sources[m].PointCount];
                for (int q = 0; q < keptPoint[m].Length; q++) keptPoint[m][q] = pointUse[m][q] != 0 ? points++ : -1;
            }
            for (int m = 0; m < count; m++)
            {
                if (sources[m] == null) continue;
                piecePoint[m] = new int[sources[m].PointCount];
                for (int q = 0; q < piecePoint[m].Length; q++) piecePoint[m][q] = pointUse[m][q] == 3 ? points++ : -1;
            }

            // The kept polygons' corners, in the new order.
            var polygonStart = new int[polygons + 1];
            var cornerPoints = new List<int>();
            int at = 0;
            for (int m = 0; m < count; m++)
            {
                PolygonData data = sources[m];
                if (data == null) continue;
                for (int p = 0; p < data.PolygonCount; p++)
                {
                    if (newPolygon[m][p] < 0) continue;
                    bool piece = side[m][p] == 1;
                    for (int c = data.PolygonStart[p]; c < data.PolygonStart[p + 1]; c++)
                    {
                        int q = data.PolygonPoints[c];
                        cornerPoints.Add(piece && piecePoint[m][q] >= 0 ? piecePoint[m][q] : keptPoint[m][q]);
                    }
                    polygonStart[++at] = cornerPoints.Count;
                }
            }

            // Each output triangle: its polygon's new id and its corner slots, or standing alone.
            var trianglePolygon = new int[outTriangles];
            var cornerSlot = new int[3 * outTriangles];
            for (int t = 0; t < outTriangles; t++)
            {
                int m = plan.SourceMeshOfTriangle(t), s = plan.TriangleSource[t];
                PolygonData data = sources[m];
                int p = data != null ? data.TrianglePolygon[s] : -1;
                int id = p >= 0 ? newPolygon[m][p] : -1;
                trianglePolygon[t] = id;
                for (int k = 0; k < 3; k++) cornerSlot[3 * t + k] = id >= 0 ? data.CornerSlot[3 * s + k] : -1;
            }

            var result = new PolygonData(points, trianglePolygon, cornerSlot, polygonStart, cornerPoints.ToArray());
            if (!result.Validate(out string problem))
                throw new InvalidOperationException($"The gathered polygons are not consistent: {problem}.");
            return result;
        }
    }
}
