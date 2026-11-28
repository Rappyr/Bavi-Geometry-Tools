using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHICH CLOTHING VERTICES ARE INSIDE THE BODY (2.0.107, Docs/38: Advanced Shape Transfer's viewer). Each welded
    /// clothing vertex, with its own copy of the body's shape at the same weight when it has one, is measured against the
    /// part of the body its bone belongs to (<see cref="ClippingBody"/>); outside it, against the part of the nearest body
    /// surface alone. Inside = more than 0.1 mm under the surface. The inside vertices are joined into areas over the
    /// clothing's edges.
    ///
    /// It takes plain arrays (<see cref="ClippingMesh"/>), so a posed avatar (Weight Transfer) or two shapes at once can
    /// be fed in later without changing it.
    /// </summary>
    public static class ClippingCheck
    {
        /// <summary>Deeper than this under the body's surface is inside (metres).</summary>
        public const float InsideBelow = 1e-4f;

        /// <summary>
        /// The check with the body as it is now (its shape at its weight) and the clothing's own shape at
        /// <paramref name="weight"/>. <paramref name="positions"/> receives the clothing's positions (welded; allocated
        /// when null or the wrong size), for the caller to draw.
        /// </summary>
        public static ClippingResult Run(ClippingBody body, ClippingMesh mesh, float weight, ref Vector3[] positions) =>
            Run(body, mesh, weight, ref positions, null);

        /// <summary>
        /// As above, with <paramref name="filters"/> (null: none): a vertex inside the body that a filter leaves out is not
        /// <see cref="ClippingResult.Inside"/>, and <see cref="ClippingResult.LeftOut"/> says which filter left it out
        /// (2026-11-18, Weight Transfer's viewer).
        /// </summary>
        public static ClippingResult Run(ClippingBody body, ClippingMesh mesh, float weight, ref Vector3[] positions, ClippingFilters filters)
        {
            var watch = Stopwatch.StartNew();
            int n = mesh.VertexCount;
            if (positions == null || positions.Length != n) positions = new Vector3[n];
            if (mesh.OwnShape != null) mesh.OwnShape.Apply(mesh.Rest, weight, positions);
            else System.Array.Copy(mesh.Rest, positions, n);

            // The parts the threads will read are built here, on one thread.
            var bones = new HashSet<int>();
            foreach (int b in mesh.Bone) bones.Add(b);
            body.Prepare(bones);

            var result = new ClippingResult { Inside = new bool[n], Depth = new float[n] };
            Vector3[] p = positions;
            float[] still = filters?.StillSigned != null && filters.StillSigned.Length == n ? filters.StillSigned : null;
            // The front of a vertex is worked out only for the vertices inside (2026-11-18: of every vertex, it was a part of each check).
            bool backFaces = filters != null && filters.BackFacesOnly && mesh.Triangles != null;
            int[][] around = backFaces ? mesh.TrianglesOfVertex : null;
            System.Lazy<BVHTree> occluders = filters?.Occluders;
            if (still != null || backFaces || occluders != null) result.LeftOut = new byte[n];
            if (filters != null && filters.KeepSigned) result.Signed = new float[n];
            // Vertices that moved as one piece with the body round them take the matching pose's answer (same as a measure); with
            // the occluders, not one inside there: whether it can be seen depends on everything round it, so it is measured.
            ClippingResult took = filters?.Still;
            bool[] unbent = filters?.Unbent != null && filters.Unbent.Length == n && took?.Signed != null && took.Signed.Length == n ? filters.Unbent : null;
            body.PrepareAllParts();
            // Against the vertex's own part first; outside it, inside another part (a trouser leg pushed into the other
            // thigh) counts, a crease between two parts does not (Docs/38). The transfer's correction measures the same way.
            Parallel.For(0, n, i =>
            {
                bool take = unbent != null && unbent[i] && !(occluders != null && took.Signed[i] < -InsideBelow);
                Vector3 wayOut = Vector3.zero;
                float signed = take ? took.Signed[i] : body.Measure(p[i], mesh.Bone[i], InsideBelow, out wayOut);
                if (result.Signed != null) result.Signed[i] = signed;
                if (signed >= -InsideBelow) return;
                // No deeper than in the matching pose, give or take the tolerance: the outfit as it was made.
                if (still != null && still[i] - signed < ClippingFilters.StillTolerance)
                {
                    result.LeftOut[i] = ClippingResult.LeftOutStill;
                    return;
                }
                // The body's surface is nearer behind the face than in front of it: the body it is in lies in front, so the
                // body came in through the front, from outside (the mesh's own skin is just behind it).
                if (backFaces && (take ? took.LeftOutOf(i) == ClippingResult.LeftOutFront : CameInThroughTheFront(body, p, mesh.Triangles, around[i], i)))
                {
                    result.LeftOut[i] = ClippingResult.LeftOutFront;
                    return;
                }
                // The skin over it cannot be seen from any side: hidden in a fold, or under another mesh.
                if (occluders != null && !take && !CanBeSeen(occluders.Value, p[i] + wayOut * -signed, wayOut))
                {
                    result.LeftOut[i] = ClippingResult.LeftOutHidden;
                    return;
                }
                result.Inside[i] = true;
                result.Depth[i] = -signed;
            });
            for (int i = 0; i < n; i++)
            {
                if (result.Inside[i])
                {
                    result.InsideCount++;
                    if (result.Depth[i] > result.Deepest) result.Deepest = result.Depth[i];
                }
                else if (result.LeftOut != null)
                {
                    if (result.LeftOut[i] == ClippingResult.LeftOutStill) result.LeftOutStillCount++;
                    else if (result.LeftOut[i] == ClippingResult.LeftOutFront) result.LeftOutFrontCount++;
                    else if (result.LeftOut[i] == ClippingResult.LeftOutHidden) result.LeftOutHiddenCount++;
                }
            }
            result.Areas = Areas(mesh.Edges, p, result);
            result.Milliseconds = watch.Elapsed.TotalMilliseconds;
            return result;
        }

        /// <summary>
        /// The body and every mesh at their positions now, in one tree, for <see cref="ClippingFilters.Occluders"/>: a mesh that is
        /// null (hidden) is left out.
        /// </summary>
        public static BVHTree Occluders(Vector3[] body, int[] bodyTriangles, IReadOnlyList<Vector3[]> meshes, IReadOnlyList<int[]> meshTriangles)
        {
            var positions = new List<Vector3>(body);
            var triangles = new List<int>(bodyTriangles);
            for (int k = 0; k < meshes.Count; k++)
            {
                if (meshes[k] == null || meshTriangles[k] == null) continue;
                int offset = positions.Count;
                positions.AddRange(meshes[k]);
                foreach (int t in meshTriangles[k]) triangles.Add(t + offset);
            }
            return BVHTree.ForPicking(positions.ToArray(), triangles.ToArray());
        }

        static readonly Vector3[] SeenFrom = SphereDirections(ClippingFilters.SeenDirections);

        static Vector3[] SphereDirections(int count)
        {
            var d = new Vector3[count];
            float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
            for (int i = 0; i < count; i++)
            {
                float y = 1f - (i + 0.5f) * 2f / count, r = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)), a = i * golden;
                d[i] = new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r);
            }
            return d;
        }

        /// <summary>
        /// The skin at <paramref name="skin"/>, facing <paramref name="normal"/>, can be seen: of the directions within about 78°
        /// of its normal, <see cref="ClippingFilters.SeenAtLeast"/> or more meet nothing in <paramref name="occluders"/> (rays
        /// from 0.1 mm off the skin). A skin point with no normal counts as seen.
        /// </summary>
        internal static bool CanBeSeen(BVHTree occluders, Vector3 skin, Vector3 normal)
        {
            if (normal.sqrMagnitude < 0.25f) return true;
            Vector3 origin = skin + normal * 1e-4f;
            int seen = 0;
            foreach (Vector3 d in SeenFrom)
            {
                if (Vector3.Dot(d, normal) < 0.2f) continue;
                if (occluders.FirstHit(origin, d, 0, 0f, anyHit: true) >= 0) continue;
                if (++seen >= ClippingFilters.SeenAtLeast) return true;
            }
            return false;
        }

        /// <summary>
        /// The back-face rule on a result whose counted vertices are all inside the body (the GPU's measure, 2026-11-19): each
        /// that came in through the mesh's front is left out, with no measure again (the body need only answer rays: moved
        /// without its normals is enough). The counts are made again; the areas only when <paramref name="areas"/>.
        /// </summary>
        internal static void LeaveOutFrontInside(ClippingBody body, ClippingMesh mesh, Vector3[] positions, ClippingResult r, bool areas)
        {
            if (r == null || mesh.Triangles == null || r.InsideCount == 0) return;
            int n = r.Inside.Length;
            int[][] around = mesh.TrianglesOfVertex;
            int[] tris = mesh.Triangles;
            r.LeftOut ??= new byte[n];
            var counted = new List<int>(r.InsideCount);
            for (int i = 0; i < n; i++) if (r.Inside[i]) counted.Add(i);
            Parallel.For(0, counted.Count, c =>
            {
                int i = counted[c];
                if (!CameInThroughTheFront(body, positions, tris, around[i], i)) return;
                r.Inside[i] = false;
                r.Depth[i] = 0f;
                r.LeftOut[i] = ClippingResult.LeftOutFront;
            });
            r.InsideCount = r.LeftOutFrontCount = r.LeftOutStillCount = 0;
            r.Deepest = 0f;
            for (int i = 0; i < n; i++)
            {
                if (r.Inside[i]) { r.InsideCount++; r.Deepest = Mathf.Max(r.Deepest, r.Depth[i]); }
                else if (r.LeftOut[i] == ClippingResult.LeftOutFront) r.LeftOutFrontCount++;
                else if (r.LeftOut[i] == ClippingResult.LeftOutStill) r.LeftOutStillCount++;
            }
            if (areas) r.Areas = Areas(mesh.Edges, positions, r);
        }

        /// <summary>
        /// The back-face rule for one vertex inside the body: along its front (as <see cref="FrontNormals"/>, from the triangles
        /// round it), the body's surface is farther than behind it. A vertex whose faces point both ways is not judged.
        /// </summary>
        static bool CameInThroughTheFront(ClippingBody body, Vector3[] positions, int[] triangles, int[] aroundVertex, int vertex)
        {
            Vector3 sum = Vector3.zero;
            float weights = 0f;
            foreach (int t in aroundVertex)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                if (a == b || b == c || a == c) continue;
                Vector3 face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                float length = face.magnitude;
                if (length <= 1e-30f) continue;
                face /= length;
                int k = vertex == a ? 0 : vertex == b ? 1 : 2;
                Vector3 p = positions[triangles[t + k]];
                float angle = Vector3.Angle(positions[triangles[t + (k + 1) % 3]] - p, positions[triangles[t + (k + 2) % 3]] - p) * Mathf.Deg2Rad;
                sum += face * angle;
                weights += angle;
            }
            float m = sum.magnitude;
            if (weights <= 0f || m / weights < ClippingFilters.OneSidedAtLeast) return false;
            Vector3 front = sum / m;
            return body.RayDistance(positions[vertex], -front) < body.RayDistance(positions[vertex], front);
        }

        /// <summary>
        /// Each welded vertex's front: its faces' normals by winding, weighted by the corner's angle (as the body's), and how
        /// far they agree (the sum's length over the weights': 1 for one flat side, near 0 for a doubled shell welded into one
        /// vertex, whose two sides cancel).
        /// </summary>
        internal static Vector3[] FrontNormals(Vector3[] positions, int[] triangles, out float[] agreement)
        {
            int n = positions.Length;
            var sum = new Vector3[n];
            var weights = new float[n];
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                if (a == b || b == c || a == c || a >= n || b >= n || c >= n) continue;
                Vector3 face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                float length = face.magnitude;
                if (length <= 1e-30f) continue;   // never Unity's .normalized: zero below 1e-5, a triangle of 5 mm² or less
                face /= length;
                for (int k = 0; k < 3; k++)
                {
                    int v = triangles[t + k];
                    Vector3 p = positions[v];
                    float angle = Vector3.Angle(positions[triangles[t + (k + 1) % 3]] - p, positions[triangles[t + (k + 2) % 3]] - p) * Mathf.Deg2Rad;
                    sum[v] += face * angle;
                    weights[v] += angle;
                }
            }
            agreement = new float[n];
            for (int v = 0; v < n; v++)
            {
                float m = sum[v].magnitude;
                agreement[v] = weights[v] > 0f ? m / weights[v] : 0f;
                sum[v] = m > 1e-30f ? sum[v] / m : Vector3.zero;
            }
            return sum;
        }

        /// <summary>
        /// Inside vertices joined over <paramref name="edges"/> (welded pairs, so a UV seam does not split an area), largest
        /// first. <see cref="ShowThroughCheck"/> joins the source's vertices the same way.
        /// </summary>
        internal static List<ClippingResult.Area> Areas(int[] edges, Vector3[] positions, ClippingResult result)
        {
            int n = result.Inside.Length;
            var parent = new int[n];
            for (int i = 0; i < n; i++) parent[i] = i;
            int Find(int x)
            {
                while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
                return x;
            }
            for (int e = 0; e + 1 < edges.Length; e += 2)
            {
                int a = edges[e], b = edges[e + 1];
                if (!result.Inside[a] || !result.Inside[b]) continue;
                int ra = Find(a), rb = Find(b);
                if (ra != rb) parent[ra] = rb;
            }
            var groups = new Dictionary<int, List<int>>();
            for (int i = 0; i < n; i++)
            {
                if (!result.Inside[i]) continue;
                int r = Find(i);
                if (!groups.TryGetValue(r, out var list)) groups[r] = list = new List<int>();
                list.Add(i);
            }
            var areas = new List<ClippingResult.Area>(groups.Count);
            foreach (var list in groups.Values)
            {
                Vector3 centre = Vector3.zero;
                float depth = 0f;
                foreach (int v in list)
                {
                    centre += positions[v];
                    depth = Mathf.Max(depth, result.Depth[v]);
                }
                centre /= list.Count;
                float radius = 0f;
                foreach (int v in list) radius = Mathf.Max(radius, Vector3.Distance(centre, positions[v]));
                areas.Add(new ClippingResult.Area { Vertices = list.ToArray(), Centre = centre, Radius = radius, Depth = depth });
            }
            areas.Sort((x, y) => y.Vertices.Length.CompareTo(x.Vertices.Length));
            return areas;
        }

        /// <summary>
        /// Marks in <paramref name="result"/> the vertices that are inside with the body's and the clothing's shape at 0:
        /// <paramref name="atZero"/> is a check run with both at 0.
        /// </summary>
        public static void MarkInsideAtZero(ClippingResult result, ClippingResult atZero)
        {
            if (result == null || atZero == null || atZero.Inside.Length != result.Inside.Length) return;
            result.InsideAtZero = atZero.Inside;
        }
    }
}
