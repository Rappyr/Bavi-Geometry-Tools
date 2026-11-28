using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// MATCHES A MESH'S TRIANGLES TO THE POLYGONS OF ITS SOURCE FILE (Docs/25, step L1). Unity keeps
    /// only triangles. This finds, for each triangle, the file polygon it was cut from and which
    /// corner of that polygon each of its corners is. The answer is a <see cref="PolygonData"/>.
    ///
    /// THE INPUT.
    ///
    /// | Argument | Holds |
    /// |---|---|
    /// | <c>filePoints</c> | The file's points (an FBX's control points), 3 doubles each, in file coordinates |
    /// | <c>polygonStart</c>, <c>polygonPoints</c> | The file's polygons in file order, as in <see cref="PolygonData"/>; every polygon has 3 or more corners |
    /// | <c>cornerUv</c> | The UV of each polygon corner, 2 floats each, or null |
    /// | <c>fileToMesh</c> | Where Unity put a file point: X negation times the file's scale, or the Bake Axis Conversion matrix (fbx-unity 2.1). The caller computes it from the import settings |
    /// | <c>meshVertices</c>, <c>meshUv0</c>, <c>meshTriangles</c> | The imported mesh as Unity holds it (<c>mesh.vertices</c>, <c>mesh.uv</c>, <c>mesh.triangles</c>); the UVs may be null or empty |
    ///
    /// THE STEPS.
    ///
    /// | Step | What | Why |
    /// |---|---|---|
    /// | Weld | Mesh vertices at exactly one position become one welded vertex | Unity's split copies of one file point are bit-identical (fbx-unity 2.1) |
    /// | Points | Each file point, moved by <c>fileToMesh</c> in double, takes the welded vertex nearest to it within the tolerance: <see cref="PointTolerance"/> of the mesh's bounding-box diagonal, or <see cref="FloatTolerance"/> of the mesh's largest coordinate when that is more | Unity's floats are within about 1.2e-7 of the vertex's largest coordinate (fbx-unity 2.1), so a small part far from the origin needs the second bound. There is no search for another transform: a mirror-symmetric part also fits its mirror image (critique F8), so a mesh that does not fit is refused by the caller |
    /// | Corners | Each polygon corner takes a UV class at its point's welded vertex: the mesh vertices there whose UV0 equals the corner's UV, or the nearest UV when none is equal. Without UVs on either side, the welded vertex alone | Two file points can sit at one position and differ only by UV (179 on Trousers). Welding by position alone gave triangle corners the wrong file point (critique F1) |
    /// | Candidates | A triangle's candidates are the polygons that hold all three of its corners' classes, found through each class's list of polygon corners, with every way to give its corners three different slots | Corner incidence: the cost does not grow with polygon size, so there is no cap on it |
    /// | Assign | First the triangles with one candidate. Then, in up to four rounds, the triangles whose best candidate is clear by the evidence (rules 1 to 3 below). Last, the rest in triangle order, where a convention breaks what the evidence leaves tied (rules 4 and 5) | A triangle with a choice never takes the room of one that has none, and a tie is broken only after everything that can inform it is placed |
    ///
    /// CHOOSING AMONG CANDIDATES. A candidate has room when its polygon owns fewer than n - 2
    /// triangles and no triangle it owns uses the same three slots. Among those:
    ///
    /// | Order | Prefer | Why |
    /// |---|---|---|
    /// | 1 | The triangle that runs backward through the polygon's corners when det(fileToMesh) &lt; 0, forward when &gt; 0 | Unity reverses the corner order when the import mirrors (X negation and Bake Axis Conversion both do), so a polygon's own triangles run backward and the other side of a doubled shell runs forward (fbx-unity 2.2) |
    /// | 2 | The fewest conflicts with the triangles the polygon already owns: a mesh vertex the polygon already gave another slot, or a triangle that crosses one it owns | A mesh vertex is one corner of a polygon (the reverse does not hold: Unity splits a corner whose two triangles get different tangents), and a polygon's triangles never overlap. This places the other triangle of two points at one spot with one UV that Unity kept apart (the class cannot tell those two corners apart), and keeps a polygon listed twice from different starts from mixing two cuts |
    /// | 3 | The fewest corners matched only by the nearest UV | Where Unity merges two corners at one spot, the vertex it keeps carries the kept corner's own UV. Which corner that is depends on more than the polygon: alone, the first of the run (a run that wraps from the last corner to the first starts at the last); two polygons sharing the pair keep the same point (review fixtures, s9\review-matcher) |
    /// | 4 | Convention: the fewest corners that are not the first of a run of consecutive corners at one position | Left only where the two corners are one mesh vertex (one position, one UV), so nothing in Unity's output tells them apart; this is Unity's choice for a lone pair |
    /// | 5 | Convention: the lowest polygon id, then the lowest slots, corner by corner | Two identical polygons fill up in file order |
    ///
    /// A triangle placed by rule 4 or 5 counts in <see cref="PolygonMatchResult.ChoiceCount"/>.
    /// Orientation only chooses. It never rejects a triangle's only candidate, because a triangle
    /// with two corners at one spot has no direction, and a user may have flipped a face. A triangle
    /// with no candidate that has room stands alone (-1). Nothing is guessed.
    ///
    /// COST. Reads the mesh and the file and changes neither. Time and memory grow linearly with
    /// both, with two exceptions inside very large polygons. The check that a slot triple is still
    /// free scans the triangles the polygon already owns, so a polygon of n corners costs about
    /// n² / 2 steps (a 1,000-gon: half a million). A polygon whose corners repeat one position and
    /// UV k times over has up to k³ slot orders per triangle to try. Measured (7950X3D, best of 3):
    ///
    /// | Mesh | Release code | Debug code |
    /// |---|---|---|
    /// | AgentKrash Trousers, 136,428 triangles | 47 ms | 76-84 ms |
    /// | A whole 17-mesh outfit FBX | 120 ms (160 ms the first time) | 195 ms |
    /// | 405,000 synthetic triangles with seams, 5-gons and collapsed quads | 157 ms | 266 ms |
    /// | 250,000 triangles that all tie (every polygon twice) | 136 ms | 285 ms |
    /// </summary>
    public static class PolygonMatcher
    {
        /// <summary>How far a moved file point may lie from its mesh vertex, as a fraction of the mesh's bounding-box diagonal.</summary>
        public const double PointTolerance = 1e-5;

        /// <summary>
        /// The least tolerance, as a fraction of the mesh's largest coordinate: about 16 float steps.
        /// Unity's import moves a coordinate by up to 1.2e-7 of the vertex's largest coordinate at unit
        /// scale 0.01 (fbx-unity 2.1), so a 1 cm part 1.5 m from the origin is off by more than 1e-5 of
        /// its own size.
        /// </summary>
        public const double FloatTolerance = 2e-6;

        /// <summary>Rounds that place only triangles whose best candidate is clear, before the ties are broken.</summary>
        const int ClearRounds = 4;

        /// <summary>
        /// Match every triangle of the mesh to the file polygon it came from. See the class summary
        /// for the rules. Throws <see cref="ArgumentException"/> on malformed input (sizes that do not
        /// agree, a polygon with fewer than 3 corners, an index out of range).
        /// </summary>
        public static PolygonMatchResult Match(double[] filePoints, int[] polygonStart, int[] polygonPoints,
            float[] cornerUv, Matrix4x4 fileToMesh, Vector3[] meshVertices, Vector2[] meshUv0, int[] meshTriangles)
        {
            var clock = Stopwatch.StartNew();
            CheckInput(filePoints, polygonStart, polygonPoints, cornerUv, meshVertices, meshUv0, meshTriangles);

            int pointCount = filePoints.Length / 3;
            int polygonCount = polygonStart.Length - 1;
            int triangleCount = meshTriangles.Length / 3;
            bool useUv = cornerUv != null && meshUv0 != null && meshUv0.Length > 0;

            int[] splitToWelded = Weld(meshVertices, out Vector3[] weldedPositions);
            int[] pointWelded = FindPointVertices(filePoints, polygonPoints, fileToMesh, weldedPositions, out int pointsWithoutVertex);
            int[] splitClass = BuildClasses(splitToWelded, weldedPositions.Length, useUv ? meshUv0 : null,
                out int[] classStart, out Vector2[] classUv);
            int[] cornerClass = ClassifyCorners(polygonPoints, pointWelded, useUv ? cornerUv : null, classStart, classUv,
                out bool[] cornerInexact, out int nearestUvCorners);

            var uses = new ClassUses(cornerClass, polygonStart, classStart[classStart.Length - 1]);
            var candidates = new Candidates(triangleCount);
            for (int t = 0; t < triangleCount; t++)
                candidates.Collect(t, splitClass[meshTriangles[3 * t]], splitClass[meshTriangles[3 * t + 1]],
                    splitClass[meshTriangles[3 * t + 2]], uses);
            candidates.Close();

            double det = Determinant(fileToMesh);
            var owners = new Owners(polygonStart, meshTriangles, cornerInexact, RunStarts(polygonStart, polygonPoints, pointWelded),
                det < 0 ? -1 : det > 0 ? 1 : 0);
            int choices = owners.Assign(candidates);

            int matched = 0;
            for (int t = 0; t < triangleCount; t++)
                if (owners.TrianglePolygon[t] >= 0) matched++;
            int complete = 0, shortPolygons = 0, withoutTriangle = 0;
            for (int p = 0; p < polygonCount; p++)
            {
                int owned = owners.Owned[p], wanted = polygonStart[p + 1] - polygonStart[p] - 2;
                if (owned == 0) withoutTriangle++;
                else if (owned < wanted) shortPolygons++;
                else complete++;
            }

            var data = new PolygonData(pointCount, owners.TrianglePolygon, owners.CornerSlot,
                (int[])polygonStart.Clone(), (int[])polygonPoints.Clone());
            clock.Stop();
            return new PolygonMatchResult(data, matched, complete, shortPolygons, withoutTriangle, pointsWithoutVertex,
                choices, nearestUvCorners, clock.Elapsed.TotalMilliseconds);
        }

        static void CheckInput(double[] filePoints, int[] polygonStart, int[] polygonPoints, float[] cornerUv,
            Vector3[] meshVertices, Vector2[] meshUv0, int[] meshTriangles)
        {
            if (filePoints == null) throw new ArgumentNullException(nameof(filePoints));
            if (polygonStart == null) throw new ArgumentNullException(nameof(polygonStart));
            if (polygonPoints == null) throw new ArgumentNullException(nameof(polygonPoints));
            if (meshVertices == null) throw new ArgumentNullException(nameof(meshVertices));
            if (meshTriangles == null) throw new ArgumentNullException(nameof(meshTriangles));
            if (filePoints.Length % 3 != 0)
                throw new ArgumentException($"{filePoints.Length} point coordinates is not 3 per point.", nameof(filePoints));
            if (polygonStart.Length < 1 || polygonStart[0] != 0 || polygonStart[polygonStart.Length - 1] != polygonPoints.Length)
                throw new ArgumentException("The polygon corner offsets must start at 0 and end at the corner count.", nameof(polygonStart));
            for (int p = 0; p + 1 < polygonStart.Length; p++)
                if (polygonStart[p + 1] - polygonStart[p] < 3)
                    throw new ArgumentException($"Polygon {p} has {polygonStart[p + 1] - polygonStart[p]} corners; leave out polygons with fewer than 3.", nameof(polygonStart));
            int pointCount = filePoints.Length / 3;
            for (int i = 0; i < polygonPoints.Length; i++)
                if ((uint)polygonPoints[i] >= (uint)pointCount)
                    throw new ArgumentException($"Polygon corner {i} uses point {polygonPoints[i]} of {pointCount}.", nameof(polygonPoints));
            if (cornerUv != null && cornerUv.Length != 2 * polygonPoints.Length)
                throw new ArgumentException($"{cornerUv.Length} corner UV values for {polygonPoints.Length} corners; 2 per corner.", nameof(cornerUv));
            if (meshUv0 != null && meshUv0.Length != 0 && meshUv0.Length != meshVertices.Length)
                throw new ArgumentException($"{meshUv0.Length} UVs for {meshVertices.Length} vertices.", nameof(meshUv0));
            if (meshTriangles.Length % 3 != 0)
                throw new ArgumentException($"{meshTriangles.Length} triangle indices is not 3 per triangle.", nameof(meshTriangles));
            for (int i = 0; i < meshTriangles.Length; i++)
                if ((uint)meshTriangles[i] >= (uint)meshVertices.Length)
                    throw new ArgumentException($"Triangle index {i} names vertex {meshTriangles[i]} of {meshVertices.Length}.", nameof(meshTriangles));
        }

        static double Determinant(Matrix4x4 m) =>
            (double)m.m00 * ((double)m.m11 * m.m22 - (double)m.m12 * m.m21)
            - (double)m.m01 * ((double)m.m10 * m.m22 - (double)m.m12 * m.m20)
            + (double)m.m02 * ((double)m.m10 * m.m21 - (double)m.m11 * m.m20);

        // ------------------------------------------------------------------ weld and points

        /// <summary>Split vertex to welded vertex, by exact position (-0 and +0 are one position).</summary>
        static int[] Weld(Vector3[] vertices, out Vector3[] weldedPositions)
        {
            var welded = new Dictionary<PositionKey, int>(vertices.Length);
            var splitToWelded = new int[vertices.Length];
            var positions = new List<Vector3>(vertices.Length);
            for (int v = 0; v < vertices.Length; v++)
            {
                var key = new PositionKey(vertices[v]);
                if (!welded.TryGetValue(key, out int w))
                {
                    w = positions.Count;
                    welded.Add(key, w);
                    positions.Add(vertices[v]);
                }
                splitToWelded[v] = w;
            }
            weldedPositions = positions.ToArray();
            return splitToWelded;
        }

        /// <summary>
        /// The welded vertex of each file point a polygon uses, or -1 when none lies within the
        /// tolerance. A hash grid with cells eight tolerances wide; a point searches only the cells its
        /// tolerance ball touches, which is one cell for most points. Ties go to the lower welded id.
        /// </summary>
        static int[] FindPointVertices(double[] filePoints, int[] polygonPoints, Matrix4x4 m, Vector3[] welded,
            out int pointsWithoutVertex)
        {
            int pointCount = filePoints.Length / 3;
            var pointWelded = new int[pointCount];
            for (int i = 0; i < pointCount; i++) pointWelded[i] = -1;
            var used = new bool[pointCount];
            foreach (int point in polygonPoints) used[point] = true;

            pointsWithoutVertex = 0;
            if (welded.Length == 0)
            {
                foreach (bool u in used) if (u) pointsWithoutVertex++;
                return pointWelded;
            }

            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            foreach (Vector3 p in welded)
            {
                if (p.x < minX) minX = p.x; if (p.x > maxX) maxX = p.x;
                if (p.y < minY) minY = p.y; if (p.y > maxY) maxY = p.y;
                if (p.z < minZ) minZ = p.z; if (p.z > maxZ) maxZ = p.z;
            }
            double ex = maxX - minX, ey = maxY - minY, ez = maxZ - minZ;
            double far = Math.Max(Math.Max(Math.Max(-minX, maxX), Math.Max(-minY, maxY)), Math.Max(-minZ, maxZ));
            double tolerance = Math.Max(PointTolerance * Math.Sqrt(ex * ex + ey * ey + ez * ez), FloatTolerance * far);
            double tolerance2 = tolerance * tolerance;
            double cell = tolerance > 0 ? 8 * tolerance : 1.0;
            // Cells count from one cell below the box, so a point up to one tolerance outside it still has a cell.
            long nx = (long)(ex / cell) + 3, ny = (long)(ey / cell) + 3, nz = (long)(ez / cell) + 3;

            var heads = new Dictionary<long, int>(welded.Length);
            var next = new int[welded.Length];
            for (int w = 0; w < welded.Length; w++)
            {
                long key = CellKey((long)Math.Floor((welded[w].x - minX) / cell) + 1, (long)Math.Floor((welded[w].y - minY) / cell) + 1,
                    (long)Math.Floor((welded[w].z - minZ) / cell) + 1, ny, nz);
                next[w] = heads.TryGetValue(key, out int head) ? head : -1;
                heads[key] = w;
            }

            double m00 = m.m00, m01 = m.m01, m02 = m.m02, m03 = m.m03;
            double m10 = m.m10, m11 = m.m11, m12 = m.m12, m13 = m.m13;
            double m20 = m.m20, m21 = m.m21, m22 = m.m22, m23 = m.m23;
            for (int i = 0; i < pointCount; i++)
            {
                if (!used[i]) continue;
                double x = filePoints[3 * i], y = filePoints[3 * i + 1], z = filePoints[3 * i + 2];
                double qx = m00 * x + m01 * y + m02 * z + m03;
                double qy = m10 * x + m11 * y + m12 * z + m13;
                double qz = m20 * x + m21 * y + m22 * z + m23;
                int best = -1;
                // Written so that NaN fails it too.
                if (qx >= minX - tolerance && qx <= maxX + tolerance && qy >= minY - tolerance && qy <= maxY + tolerance
                    && qz >= minZ - tolerance && qz <= maxZ + tolerance)
                {
                    // The cells the ball of one tolerance around the point touches: a vertex near enough is in one of them.
                    long x0 = Math.Max((long)Math.Floor((qx - tolerance - minX) / cell) + 1, 0), x1 = Math.Min((long)Math.Floor((qx + tolerance - minX) / cell) + 1, nx - 1);
                    long y0 = Math.Max((long)Math.Floor((qy - tolerance - minY) / cell) + 1, 0), y1 = Math.Min((long)Math.Floor((qy + tolerance - minY) / cell) + 1, ny - 1);
                    long z0 = Math.Max((long)Math.Floor((qz - tolerance - minZ) / cell) + 1, 0), z1 = Math.Min((long)Math.Floor((qz + tolerance - minZ) / cell) + 1, nz - 1);
                    double bestD = tolerance2;
                    for (long ix = x0; ix <= x1; ix++)
                    for (long iy = y0; iy <= y1; iy++)
                    for (long iz = z0; iz <= z1; iz++)
                    {
                        if (!heads.TryGetValue(CellKey(ix, iy, iz, ny, nz), out int w)) continue;
                        for (; w >= 0; w = next[w])
                        {
                            double dx = qx - welded[w].x, dy = qy - welded[w].y, dz = qz - welded[w].z;
                            double d = dx * dx + dy * dy + dz * dz;
                            if (d < bestD || (d == bestD && (best < 0 || w < best))) { best = w; bestD = d; }
                        }
                    }
                }
                pointWelded[i] = best;
                if (best < 0) pointsWithoutVertex++;
            }
            return pointWelded;
        }

        static long CellKey(long x, long y, long z, long ny, long nz) => (x * ny + y) * nz + z;

        /// <summary>
        /// For each polygon corner: true when it is the first of a run of consecutive corners at one
        /// welded position, the run read round the polygon (so a run 3-0 of a quad starts at 3). A
        /// polygon whose corners all sit at one position has no first corner: all are true.
        /// </summary>
        static bool[] RunStarts(int[] polygonStart, int[] polygonPoints, int[] pointWelded)
        {
            var runStart = new bool[polygonPoints.Length];
            for (int p = 0; p + 1 < polygonStart.Length; p++)
            {
                int start = polygonStart[p], end = polygonStart[p + 1];
                bool any = false;
                for (int i = start; i < end; i++)
                {
                    int here = pointWelded[polygonPoints[i]], before = pointWelded[polygonPoints[i == start ? end - 1 : i - 1]];
                    runStart[i] = here < 0 || here != before;
                    any |= runStart[i];
                }
                if (!any)
                    for (int i = start; i < end; i++) runStart[i] = true;
            }
            return runStart;
        }

        // ------------------------------------------------------------------ UV classes

        /// <summary>
        /// The UV class of each split vertex: the mesh vertices at one welded position with one exact
        /// UV0. Classes of one welded vertex are numbered together: classStart[w] up to
        /// classStart[w + 1]. Without UVs a class is a welded vertex.
        /// </summary>
        static int[] BuildClasses(int[] splitToWelded, int weldedCount, Vector2[] uv, out int[] classStart, out Vector2[] classUv)
        {
            int vertexCount = splitToWelded.Length;
            classStart = new int[weldedCount + 1];
            if (uv == null)
            {
                for (int w = 0; w <= weldedCount; w++) classStart[w] = w;
                classUv = null;
                return splitToWelded;
            }

            // The split vertices of each welded vertex, in index order.
            var splitStart = new int[weldedCount + 1];
            foreach (int w in splitToWelded) splitStart[w + 1]++;
            for (int w = 0; w < weldedCount; w++) splitStart[w + 1] += splitStart[w];
            var fill = (int[])splitStart.Clone();
            var splits = new int[vertexCount];
            for (int v = 0; v < vertexCount; v++) splits[fill[splitToWelded[v]]++] = v;

            var splitClass = new int[vertexCount];
            var uvs = new List<Vector2>(vertexCount);
            for (int w = 0; w < weldedCount; w++)
            {
                int first = uvs.Count;
                classStart[w] = first;
                for (int i = splitStart[w]; i < splitStart[w + 1]; i++)
                {
                    int v = splits[i];
                    Vector2 value = uv[v];
                    int c = first;
                    while (c < uvs.Count && !(uvs[c].x == value.x && uvs[c].y == value.y)) c++;
                    if (c == uvs.Count) uvs.Add(value);
                    splitClass[v] = c;
                }
            }
            classStart[weldedCount] = uvs.Count;
            classUv = uvs.ToArray();
            return splitClass;
        }

        /// <summary>
        /// The class of each polygon corner: at its point's welded vertex, the class whose UV equals the
        /// corner's UV, else the nearest one (lower class on a tie; <paramref name="inexact"/> marks
        /// it). -1 when the point has no vertex.
        /// </summary>
        static int[] ClassifyCorners(int[] polygonPoints, int[] pointWelded, float[] cornerUv, int[] classStart, Vector2[] classUv,
            out bool[] inexact, out int nearestUvCorners)
        {
            nearestUvCorners = 0;
            var cornerClass = new int[polygonPoints.Length];
            inexact = new bool[polygonPoints.Length];
            for (int i = 0; i < polygonPoints.Length; i++)
            {
                int w = pointWelded[polygonPoints[i]];
                if (w < 0 || cornerUv == null)
                {
                    cornerClass[i] = w;
                    continue;
                }
                float u = cornerUv[2 * i], v = cornerUv[2 * i + 1];
                int best = -1;
                double bestD = double.PositiveInfinity;
                for (int c = classStart[w]; c < classStart[w + 1]; c++)
                {
                    if (classUv[c].x == u && classUv[c].y == v) { best = c; bestD = 0; break; }
                    double du = (double)classUv[c].x - u, dv = (double)classUv[c].y - v;
                    double d = du * du + dv * dv;
                    if (best < 0 || d < bestD) { best = c; bestD = d; }
                }
                if (bestD != 0) { nearestUvCorners++; inexact[i] = true; }
                cornerClass[i] = best;
            }
            return cornerClass;
        }

        // ------------------------------------------------------------------ candidates

        /// <summary>
        /// Each class's polygon corners as (polygon, slot), sorted by polygon and then slot, so a
        /// polygon's corners in a class are found by binary search.
        /// </summary>
        sealed class ClassUses
        {
            public readonly int[] Start;
            public readonly int[] Polygon;
            public readonly int[] Slot;

            public ClassUses(int[] cornerClass, int[] polygonStart, int classCount)
            {
                Start = new int[classCount + 1];
                foreach (int c in cornerClass) if (c >= 0) Start[c + 1]++;
                for (int c = 0; c < classCount; c++) Start[c + 1] += Start[c];
                var fill = (int[])Start.Clone();
                Polygon = new int[Start[classCount]];
                Slot = new int[Start[classCount]];
                for (int p = 0; p + 1 < polygonStart.Length; p++)
                    for (int i = polygonStart[p]; i < polygonStart[p + 1]; i++)
                    {
                        int c = cornerClass[i];
                        if (c < 0) continue;
                        int k = fill[c]++;
                        Polygon[k] = p;
                        Slot[k] = i - polygonStart[p];
                    }
            }

            /// <summary>The first use of class c in polygon p or after it.</summary>
            public int LowerBound(int c, int p)
            {
                int lo = Start[c], hi = Start[c + 1];
                while (lo < hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (Polygon[mid] < p) lo = mid + 1; else hi = mid;
                }
                return lo;
            }
        }

        /// <summary>
        /// Every (polygon, slot, slot, slot) a triangle could be, in a flat list: triangle t's are
        /// From[t] up to From[t + 1]. Listed in order of polygon, then slots, which is the order of
        /// preference when every rule ties.
        /// </summary>
        sealed class Candidates
        {
            public readonly int[] From;
            public int[] Polygon = new int[1024];
            public int[] Slots = new int[3 * 1024];
            int count;

            public Candidates(int triangleCount) { From = new int[triangleCount + 1]; }

            public void Collect(int t, int c0, int c1, int c2, ClassUses uses)
            {
                From[t] = count;
                int length0 = uses.Start[c0 + 1] - uses.Start[c0];
                int length1 = uses.Start[c1 + 1] - uses.Start[c1];
                int length2 = uses.Start[c2 + 1] - uses.Start[c2];
                // Walk the shortest list; look the polygon up in the other two.
                int driver = c0;
                if (length1 < length0 && length1 <= length2) driver = c1;
                else if (length2 < length0 && length2 < length1) driver = c2;

                int[] polygonOf = uses.Polygon, slotOf = uses.Slot;
                int end0 = uses.Start[c0 + 1], end1 = uses.Start[c1 + 1], end2 = uses.Start[c2 + 1];
                for (int i = uses.Start[driver]; i < uses.Start[driver + 1]; i++)
                {
                    int p = polygonOf[i];
                    if (i > uses.Start[driver] && polygonOf[i - 1] == p) continue;
                    int a0 = uses.LowerBound(c0, p);
                    if (a0 == end0 || polygonOf[a0] != p) continue;
                    int a1 = uses.LowerBound(c1, p);
                    if (a1 == end1 || polygonOf[a1] != p) continue;
                    int a2 = uses.LowerBound(c2, p);
                    if (a2 == end2 || polygonOf[a2] != p) continue;
                    for (int i0 = a0; i0 < end0 && polygonOf[i0] == p; i0++)
                    for (int i1 = a1; i1 < end1 && polygonOf[i1] == p; i1++)
                    {
                        int s0 = slotOf[i0], s1 = slotOf[i1];
                        if (s0 == s1) continue;
                        for (int i2 = a2; i2 < end2 && polygonOf[i2] == p; i2++)
                        {
                            int s2 = slotOf[i2];
                            if (s2 == s0 || s2 == s1) continue;
                            Add(p, s0, s1, s2);
                        }
                    }
                }
            }

            public void Close() => From[From.Length - 1] = count;

            void Add(int polygon, int s0, int s1, int s2)
            {
                if (count == Polygon.Length)
                {
                    Array.Resize(ref Polygon, count * 2);
                    Array.Resize(ref Slots, count * 6);
                }
                Polygon[count] = polygon;
                Slots[3 * count] = s0;
                Slots[3 * count + 1] = s1;
                Slots[3 * count + 2] = s2;
                count++;
            }
        }

        // ------------------------------------------------------------------ assignment

        /// <summary>Which polygon owns each triangle, and the room left in each polygon.</summary>
        sealed class Owners
        {
            public readonly int[] TrianglePolygon;
            public readonly int[] CornerSlot;
            public readonly int[] Owned;
            readonly int[] polygonStart;
            readonly int[] meshTriangles;
            readonly bool[] cornerInexact;
            readonly bool[] runStart;
            readonly int[] ownedHead;
            readonly int[] ownedNext;
            readonly int preferred; // -1 backward, 1 forward, 0 either

            public Owners(int[] polygonStart, int[] meshTriangles, bool[] cornerInexact, bool[] runStart, int preferred)
            {
                this.polygonStart = polygonStart;
                this.meshTriangles = meshTriangles;
                this.cornerInexact = cornerInexact;
                this.runStart = runStart;
                this.preferred = preferred;
                int polygonCount = polygonStart.Length - 1;
                int triangleCount = meshTriangles.Length / 3;
                TrianglePolygon = new int[triangleCount];
                CornerSlot = new int[3 * triangleCount];
                for (int t = 0; t < triangleCount; t++) TrianglePolygon[t] = -1;
                for (int i = 0; i < CornerSlot.Length; i++) CornerSlot[i] = -1;
                Owned = new int[polygonCount];
                ownedHead = new int[polygonCount];
                for (int p = 0; p < polygonCount; p++) ownedHead[p] = -1;
                ownedNext = new int[triangleCount];
            }

            /// <summary>Place every triangle; returns how many were choices between equal candidates.</summary>
            public int Assign(Candidates candidates)
            {
                int triangleCount = TrianglePolygon.Length;
                var pending = new List<int>();
                for (int t = 0; t < triangleCount; t++)
                {
                    int k = candidates.From[t], count = candidates.From[t + 1] - k;
                    if (count == 1) { if (HasRoom(candidates, k)) Take(t, candidates, k); }
                    else if (count > 1) pending.Add(t);
                }

                // Rounds that place only triangles whose best candidate is clear by the evidence (orientation,
                // conflicts, exact UVs): each placement can settle another triangle's tie.
                for (int round = 0; round < ClearRounds && pending.Count > 0; round++)
                {
                    int kept = 0;
                    for (int i = 0; i < pending.Count; i++)
                    {
                        int t = pending[i];
                        int best = Best(t, candidates, out bool tie);
                        if (best < 0) continue; // no candidate has room; room only shrinks, so it stands alone
                        if (tie) pending[kept++] = t;
                        else Take(t, candidates, best);
                    }
                    bool progress = kept < pending.Count;
                    pending.RemoveRange(kept, pending.Count - kept);
                    if (!progress) break;
                }

                // The rest, in triangle order. Where the evidence still ties, a convention decides (the
                // first corner of a run, then the lowest polygon id and slots) and the triangle counts as a choice.
                int choices = 0;
                foreach (int t in pending)
                {
                    int best = Best(t, candidates, out bool tie);
                    if (best < 0) continue;
                    if (tie)
                    {
                        best = ByConvention(t, candidates, Evidence(t, candidates, best));
                        choices++;
                    }
                    Take(t, candidates, best);
                }
                return choices;
            }

            /// <summary>
            /// The candidate with room and the best evidence, the first listed on a tie; -1 when none has
            /// room. <paramref name="tie"/> says another candidate had evidence as good.
            /// </summary>
            int Best(int t, Candidates candidates, out bool tie)
            {
                int best = -1;
                long bestScore = long.MaxValue;
                tie = false;
                for (int k = candidates.From[t]; k < candidates.From[t + 1]; k++)
                {
                    if (!HasRoom(candidates, k)) continue;
                    long score = Evidence(t, candidates, k);
                    if (score < bestScore) { best = k; bestScore = score; tie = false; }
                    else if (score == bestScore) tie = true;
                }
                return best;
            }

            /// <summary>Among the candidates with room and evidence <paramref name="score"/>: the fewest corners that start no run, then the first listed.</summary>
            int ByConvention(int t, Candidates candidates, long score)
            {
                int best = -1, bestNotFirst = int.MaxValue;
                for (int k = candidates.From[t]; k < candidates.From[t + 1]; k++)
                {
                    if (!HasRoom(candidates, k) || Evidence(t, candidates, k) != score) continue;
                    int start = polygonStart[candidates.Polygon[k]], notFirst = 0;
                    for (int j = 0; j < 3; j++)
                        if (!runStart[start + candidates.Slots[3 * k + j]]) notFirst++;
                    if (notFirst < bestNotFirst) { best = k; bestNotFirst = notFirst; }
                }
                return best;
            }

            /// <summary>
            /// What Unity's output says for a candidate, lower is better: orientation (0 preferred, 1 not),
            /// then conflicts with the polygon's triangles, then corners matched only by the nearest UV.
            /// </summary>
            long Evidence(int t, Candidates candidates, int k)
            {
                int p = candidates.Polygon[k], start = polygonStart[p], n = polygonStart[p + 1] - start;
                int s0 = candidates.Slots[3 * k], s1 = candidates.Slots[3 * k + 1], s2 = candidates.Slots[3 * k + 2];
                long orientation = 0;
                if (preferred != 0)
                {
                    // Forward: walking the polygon's corners from s0 meets s1 before s2.
                    bool forward = (s1 - s0 + n) % n < (s2 - s0 + n) % n;
                    orientation = forward == (preferred > 0) ? 0 : 1;
                }
                long conflicts = Math.Min(Conflicts(t, p, s0, s1, s2), (1 << 20) - 1);
                long inexact = (cornerInexact[start + s0] ? 1 : 0) + (cornerInexact[start + s1] ? 1 : 0) + (cornerInexact[start + s2] ? 1 : 0);
                return (orientation << 40) | (conflicts << 8) | inexact;
            }

            /// <summary>
            /// How badly triangle t on slots (s0, s1, s2) of polygon p disagrees with the triangles p
            /// already owns: per pair of corners, one mesh vertex on two slots; and per owned triangle,
            /// an edge that crosses one of the candidate's. One slot on two mesh vertices is no conflict:
            /// Unity splits a corner where its two triangles get different tangents or normals (the
            /// outfit's Milltina Hat_Metal has 3 such corners).
            /// </summary>
            int Conflicts(int t, int p, int s0, int s1, int s2)
            {
                int v0 = meshTriangles[3 * t], v1 = meshTriangles[3 * t + 1], v2 = meshTriangles[3 * t + 2];
                int conflicts = 0;
                for (int u = ownedHead[p]; u >= 0; u = ownedNext[u])
                {
                    for (int j = 0; j < 3; j++)
                    {
                        int w = meshTriangles[3 * u + j], s = CornerSlot[3 * u + j];
                        if (v0 == w && s0 != s) conflicts++;
                        if (v1 == w && s1 != s) conflicts++;
                        if (v2 == w && s2 != s) conflicts++;
                    }
                    if (Overlap(s0, s1, s2, CornerSlot[3 * u], CornerSlot[3 * u + 1], CornerSlot[3 * u + 2])) conflicts++;
                }
                return conflicts;
            }

            /// <summary>True when an edge of one slot triangle crosses an edge of the other, the slots read round the polygon.</summary>
            static bool Overlap(int a0, int a1, int a2, int b0, int b1, int b2)
            {
                Sort3(a0, a1, a2, out a0, out a1, out a2);
                Sort3(b0, b1, b2, out b0, out b1, out b2);
                return Cross(a0, a1, b0, b1) || Cross(a0, a1, b1, b2) || Cross(a0, a1, b0, b2)
                    || Cross(a1, a2, b0, b1) || Cross(a1, a2, b1, b2) || Cross(a1, a2, b0, b2)
                    || Cross(a0, a2, b0, b1) || Cross(a0, a2, b1, b2) || Cross(a0, a2, b0, b2);
            }

            /// <summary>Chords (a, b) and (c, d) of a polygon, a &lt; b and c &lt; d, cross when they share no corner and exactly one end of one lies between the ends of the other.</summary>
            static bool Cross(int a, int b, int c, int d)
            {
                if (a == c || a == d || b == c || b == d) return false;
                return (a < c && c < b) != (a < d && d < b);
            }

            bool HasRoom(Candidates candidates, int k)
            {
                int p = candidates.Polygon[k];
                if (Owned[p] >= polygonStart[p + 1] - polygonStart[p] - 2) return false;
                Sort3(candidates.Slots[3 * k], candidates.Slots[3 * k + 1], candidates.Slots[3 * k + 2], out int a, out int b, out int c);
                for (int u = ownedHead[p]; u >= 0; u = ownedNext[u])
                {
                    Sort3(CornerSlot[3 * u], CornerSlot[3 * u + 1], CornerSlot[3 * u + 2], out int ua, out int ub, out int uc);
                    if (ua == a && ub == b && uc == c) return false;
                }
                return true;
            }

            void Take(int t, Candidates candidates, int k)
            {
                int p = candidates.Polygon[k];
                TrianglePolygon[t] = p;
                CornerSlot[3 * t] = candidates.Slots[3 * k];
                CornerSlot[3 * t + 1] = candidates.Slots[3 * k + 1];
                CornerSlot[3 * t + 2] = candidates.Slots[3 * k + 2];
                Owned[p]++;
                ownedNext[t] = ownedHead[p];
                ownedHead[p] = t;
            }

            static void Sort3(int x, int y, int z, out int a, out int b, out int c)
            {
                if (x > y) (x, y) = (y, x);
                if (y > z) (y, z) = (z, y);
                if (x > y) (x, y) = (y, x);
                a = x; b = y; c = z;
            }
        }

        /// <summary>An exact position; -0 and +0 are one position.</summary>
        readonly struct PositionKey : IEquatable<PositionKey>
        {
            readonly float x, y, z;

            public PositionKey(Vector3 p)
            {
                x = p.x == 0f ? 0f : p.x;
                y = p.y == 0f ? 0f : p.y;
                z = p.z == 0f ? 0f : p.z;
            }

            public bool Equals(PositionKey other) => x == other.x && y == other.y && z == other.z;
            public override bool Equals(object obj) => obj is PositionKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = x.GetHashCode();
                    h = h * 73856093 ^ y.GetHashCode();
                    return h * 19349663 ^ z.GetHashCode();
                }
            }
        }
    }
}
