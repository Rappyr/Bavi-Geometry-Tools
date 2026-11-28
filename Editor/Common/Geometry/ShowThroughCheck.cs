using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHERE THE SOURCE SHOWS THROUGH (2.1.0, Weight Transfer's viewer, a test toggle; the owner: "checking from the source
    /// if it is occluded or not before and after", "the objective of weight painting isn't to never clip, it's to avoid
    /// clipping and to cause it to clip/pinch out of view"). Clipping counted by what can be seen, not by what is inside:
    /// rays go out from each source vertex in every direction around its normal, and a ray that meets nothing is a direction
    /// the vertex is seen from.
    ///
    /// | Step | What | Why |
    /// |---|---|---|
    /// | Before (the matching pose) | Each source vertex: the share of directions it is seen from, and the mesh its rays met most | A vertex no mesh covered (the face, a hand) is never counted; a vertex already seen is not news |
    /// | Now (the pose on show) | Each covered vertex: the share seen from now | Only the vertices a mesh covered are asked |
    /// | Counted | Seen from under half of the directions before, and from at least 15% more now | Skin by a hem, seen already, is not news; a small change at a fold is not a showing area; skin through the fabric is |
    /// | Through the fabric only | The mesh that covered it now lies under the skin there (its nearest point is behind the vertex along the skin's normal, so no face direction is trusted: an inner lining facing in fooled that); out past the mesh's open edge, or more than 5 cm from it, it is not counted | The owner (2026-11-17), "only through fabric": thighs coming out from under a skirt are not clipping |
    /// | Hidden by anything | The source's own surface past the start counts as cover, as every mesh does | A knee pinched into the thigh, hidden in the fold, is out of view: no problem (the owner) |
    /// | Give from the matching pose | Each ray starts 0.05 mm under the source's surface; a vertex seen in the matching pose only because it already stood a little out through the nearest mesh starts that much deeper (up to 2 mm); a mesh met from there on covers it | The owner (2026-11-17): the back of the knee peeking through by 0.2 mm is seen and must count, while skin that already touched or crossed the fabric in the matching pose counts only where it comes out further (a fixed 0.5 mm missed every such vertex) |
    /// | The meshes on show | The hidden meshes are left out, before and now | What covers the source is what is drawn |
    ///
    /// The rays run on every core, on a picking tree over the source and the meshes (<see cref="BVHTree.ForPicking"/>).
    /// </summary>
    public static class ShowThroughCheck
    {
        /// <summary>The least a vertex must come out through a mesh, past where it was in the matching pose, to count (metres).</summary>
        public const float Give = 5e-5f;

        /// <summary>The most of the matching pose's own crossing a vertex is allowed (metres): deeper, the mesh is not on the skin there.</summary>
        const float MostGiven = 2e-3f;

        /// <summary>A vertex counts when it is seen from at least this much more of the directions than before (0 to 1).</summary>
        public const float ShowsMore = 0.15f;

        /// <summary>A vertex counts only when it was seen from less than this share of the directions before (mostly hidden).</summary>
        public const float MostlyHidden = 0.5f;

        /// <summary>The directions asked: within about 78° of the vertex's normal (a ray along the surface meets the next bump).</summary>
        const float Cone = 0.2f;

        const int SphereCount = 128;
        static readonly Vector3[] Sphere = Fibonacci(SphereCount);

        /// <summary>
        /// The matching pose: the source's welded positions and triangles, and each mesh's welded positions and triangles
        /// (a null mesh is left out). Fills <see cref="ShowThroughResult.Cover"/> and <see cref="ShowThroughResult.SeenBefore"/>.
        /// </summary>
        public static ShowThroughResult Before(Vector3[] source, int[] sourceTriangles, IReadOnlyList<Vector3[]> meshes, IReadOnlyList<int[]> meshTriangles)
        {
            var watch = Stopwatch.StartNew();
            var scene = new Scene(source, sourceTriangles, meshes, meshTriangles);
            int n = source.Length, meshCount = meshes.Count;
            var cover = new int[n];
            var seen = new float[n];
            var give = new float[n];
            Vector3[] normals = Normals(source, scene.SourceTriangles);
            Parallel.For(0, n, () => new int[Math.Max(1, meshCount)], (v, _, hits) =>
            {
                Vector3 normal = normals[v];
                cover[v] = -1;
                if (normal == Vector3.zero) { seen[v] = 1f; return hits; }   // a loose point: never counted
                int rays = 0, open = 0, met = 0;
                void Cast(float depth)
                {
                    Array.Clear(hits, 0, hits.Length);
                    rays = open = met = 0;
                    Vector3 origin = source[v] - normal * depth;
                    for (int k = -1; k < SphereCount; k++)
                    {
                        Vector3 d = k < 0 ? normal : Sphere[k];
                        float along = Vector3.Dot(d, normal);
                        if (k >= 0 && along <= Cone) continue;
                        rays++;
                        int tri = scene.Tree.FirstHit(origin, d, scene.FirstOther, OwnFrom(along, depth), anyHit: false);
                        if (tri < 0) open++;
                        else if (tri >= scene.FirstOther)
                        {
                            hits[scene.Owner[tri - scene.FirstOther]]++;
                            met++;
                        }
                    }
                }
                give[v] = Give;
                Cast(Give);
                // Seen in the matching pose only because it already stands a little out through the nearest mesh (fabric that
                // touches the skin): it starts that much deeper, so it counts only where it comes out further. Asked only of a
                // vertex seen then: the nearest face of a mesh's inner layer, wound inward, gave covered skin up to 2 mm before
                // (2026-11-17, a regression the owner saw: "we see less clipping").
                if (open >= rays * MostlyHidden && scene.SignedTo(source[v], -1, MostGiven, out float out0) && out0 > 0f)
                {
                    give[v] = Give + Mathf.Min(out0, MostGiven);
                    Cast(give[v]);
                }
                seen[v] = rays > 0 ? open / (float)rays : 1f;
                if (met > 0)
                {
                    int best = 0;
                    for (int m = 1; m < meshCount; m++) if (hits[m] > hits[best]) best = m;
                    cover[v] = best;
                }
                return hits;
            }, _ => { });
            return new ShowThroughResult { Cover = cover, SeenBefore = seen, GiveAt = give, Milliseconds = watch.Elapsed.TotalMilliseconds };
        }

        /// <summary>
        /// The pose on show, against <paramref name="before"/> (the same meshes, in the same order): the share each covered
        /// vertex is seen from now, and per mesh the vertices it covered that are seen from <see cref="ShowsMore"/> more.
        /// <paramref name="sourceEdges"/>: the source's welded edges, as pairs (the areas).
        /// </summary>
        public static ShowThroughResult Now(ShowThroughResult before, Vector3[] source, int[] sourceTriangles, int[] sourceEdges,
            IReadOnlyList<Vector3[]> meshes, IReadOnlyList<int[]> meshTriangles)
        {
            var watch = Stopwatch.StartNew();
            var scene = new Scene(source, sourceTriangles, meshes, meshTriangles);
            int n = source.Length, meshCount = meshes.Count;
            var seenNow = new float[n];
            Vector3[] normals = Normals(source, scene.SourceTriangles);
            int[] cover = before.Cover;
            float[] seenBefore = before.SeenBefore;
            float[] giveAt = before.GiveAt;
            Parallel.For(0, n, v =>
            {
                if (v >= cover.Length || cover[v] < 0 || seenBefore[v] >= MostlyHidden) return;
                Vector3 normal = normals[v];
                if (normal == Vector3.zero) return;
                int rays = 0, open = 0;
                float g = giveAt != null && v < giveAt.Length ? giveAt[v] : Give;
                Vector3 origin = source[v] - normal * g;
                for (int k = -1; k < SphereCount; k++)
                {
                    Vector3 d = k < 0 ? normal : Sphere[k];
                    float along = Vector3.Dot(d, normal);
                    if (k >= 0 && along <= Cone) continue;
                    rays++;
                    if (scene.Tree.FirstHit(origin, d, scene.FirstOther, OwnFrom(along, g), anyHit: true) < 0) open++;
                }
                seenNow[v] = rays > 0 ? open / (float)rays : 0f;
            });
            // Seen more now: through the fabric only when the mesh that covered it now lies under the skin there: its nearest point is
            // beneath the vertex, along the skin's own normal (the owner, 2026-11-17: "only through fabric"). Out past the mesh's open
            // edge (a skirt's hem), or with the mesh gone from it (more than 5 cm away), it came out from under: not counted. The
            // skin's normal, not the mesh's faces: an inner lining wound to face in read the skin as on the wrong side (2026-11-17).
            var through = new bool[n];
            Parallel.For(0, n, v =>
            {
                if (v >= cover.Length || cover[v] < 0 || seenBefore[v] >= MostlyHidden || seenNow[v] - seenBefore[v] < ShowsMore) return;
                through[v] = scene.Beneath(source[v], normals[v], cover[v]);
            });
            var perMesh = new ClippingResult[meshCount];
            for (int m = 0; m < meshCount; m++) perMesh[m] = new ClippingResult { Inside = new bool[n], Depth = new float[n] };
            for (int v = 0; v < n && v < cover.Length; v++)
            {
                if (!through[v]) continue;
                float more = seenNow[v] - seenBefore[v];
                ClippingResult r = perMesh[cover[v]];
                r.Inside[v] = true;
                r.Depth[v] = more;
                r.InsideCount++;
                if (more > r.Deepest) r.Deepest = more;
            }
            foreach (ClippingResult r in perMesh) r.Areas = ClippingCheck.Areas(sourceEdges, source, r);
            double ms = watch.Elapsed.TotalMilliseconds;
            foreach (ClippingResult r in perMesh) r.Milliseconds = ms;
            return new ShowThroughResult
            {
                Cover = cover, SeenBefore = seenBefore, GiveAt = giveAt, SeenNow = seenNow, Through = through, PerMesh = perMesh, Milliseconds = ms,
            };
        }

        /// <summary>Where along a ray the source's own surface stops counting: past the start's depth, measured along the ray.</summary>
        static float OwnFrom(float along, float give) => give / Mathf.Max(along, Cone) + 1e-4f;

        /// <summary>A mesh's welded edges, as pairs, each once.</summary>
        public static int[] EdgesOf(int[] triangles)
        {
            var seen = new HashSet<long>(new LongKeyComparer());
            var list = new List<int>();
            for (int i = 0; i + 2 < triangles.Length; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = triangles[i + k], b = triangles[i + (k + 1) % 3];
                    if (a == b || !seen.Add(ClippingParts.EdgeKey(a, b))) continue;
                    list.Add(a);
                    list.Add(b);
                }
            return list.ToArray();
        }

        /// <summary>The source and the meshes in one tree: the source's triangles first, then each mesh's, with each mesh's number.</summary>
        sealed class Scene
        {
            public readonly BVHTree Tree;
            public readonly int FirstOther;
            public readonly int[] Owner;
            public readonly int[] SourceTriangles;
            readonly Vector3[] _positions;
            readonly int[] _tris;
            // Per mesh: its triangles' range, and (made on first use, by one thread) its open edges and their corners.
            readonly int[] _meshFrom, _meshTo;
            readonly Lazy<(HashSet<long> Edges, HashSet<int> Corners)>[] _open;

            /// <summary>How far the covering mesh is looked for (metres): farther, it has moved away from the vertex.</summary>
            const float Reach = 0.05f;

            /// <summary>
            /// The signed distance from <paramref name="point"/> to the nearest surface of <paramref name="mesh"/> (above zero: on
            /// the side its face looks to). False when the mesh is farther than 5 cm, or the nearest point is on its open edge.
            /// </summary>
            public bool SignedTo(Vector3 point, int mesh, out float signed) => SignedTo(point, mesh, Reach, out signed);

            /// <summary>
            /// The nearest point of <paramref name="mesh"/> (within 5 cm, not on its open edge) lies under the skin at
            /// <paramref name="point"/>: behind it along the skin's <paramref name="normal"/>. Needs no faces wound one way.
            /// </summary>
            public bool Beneath(Vector3 point, Vector3 normal, int mesh)
            {
                if (mesh < 0 || mesh >= _meshFrom.Length || _meshFrom[mesh] >= _meshTo[mesh]) return false;
                int from = _meshFrom[mesh], to = _meshTo[mesh];
                BVHHit hit = Tree.FindClosest(point, Reach, t => t >= from && t < to);
                if (!hit.Valid || OnOpenEdge(mesh, hit.TriangleIndex, hit.Barycentric)) return false;
                return Vector3.Dot(hit.ClosestPoint - point, normal) < 0f;
            }

            /// <summary>As above, within <paramref name="reach"/>; <paramref name="mesh"/> −1: the nearest of every mesh.</summary>
            public bool SignedTo(Vector3 point, int mesh, float reach, out float signed)
            {
                signed = 0f;
                if (mesh >= _meshFrom.Length || (mesh >= 0 && _meshFrom[mesh] >= _meshTo[mesh]) || FirstOther * 3 >= _tris.Length) return false;
                int from = mesh < 0 ? FirstOther : _meshFrom[mesh], to = mesh < 0 ? _tris.Length / 3 : _meshTo[mesh];
                BVHHit hit = Tree.FindClosest(point, reach, t => t >= from && t < to);
                if (!hit.Valid) return false;
                int owner = mesh >= 0 ? mesh : Owner[hit.TriangleIndex - FirstOther];
                if (OnOpenEdge(owner, hit.TriangleIndex, hit.Barycentric)) return false;
                int i = hit.TriangleIndex * 3;
                Vector3 a = _positions[_tris[i]], b = _positions[_tris[i + 1]], c = _positions[_tris[i + 2]];
                Vector3 face = Unit(Vector3.Cross(b - a, c - a));
                if (face == Vector3.zero) return false;
                signed = Vector3.Dot(point - hit.ClosestPoint, face);
                return true;
            }

            bool OnOpenEdge(int mesh, int tri, Vector3 bary)
            {
                const float OnEdge = 1e-4f;
                bool z0 = bary.x < OnEdge, z1 = bary.y < OnEdge, z2 = bary.z < OnEdge;
                int zeros = (z0 ? 1 : 0) + (z1 ? 1 : 0) + (z2 ? 1 : 0);
                if (zeros == 0) return false;
                var open = _open[mesh].Value;
                int a = _tris[tri * 3], b = _tris[tri * 3 + 1], c = _tris[tri * 3 + 2];
                if (zeros == 1)
                {
                    int u = z0 ? b : a, v = z0 ? c : z1 ? c : b;
                    return open.Edges.Contains(ClippingParts.EdgeKey(u, v));
                }
                return open.Corners.Contains(!z0 ? a : !z1 ? b : c);
            }

            (HashSet<long>, HashSet<int>) OpenEdges(int mesh)
            {
                var count = new Dictionary<long, int>(new LongKeyComparer());
                for (int t = _meshFrom[mesh]; t < _meshTo[mesh]; t++)
                    for (int k = 0; k < 3; k++)
                    {
                        long key = ClippingParts.EdgeKey(_tris[t * 3 + k], _tris[t * 3 + (k + 1) % 3]);
                        count[key] = count.TryGetValue(key, out int c) ? c + 1 : 1;
                    }
                var edges = new HashSet<long>(new LongKeyComparer());
                var corners = new HashSet<int>();
                foreach (var pair in count)
                {
                    if (pair.Value != 1) continue;
                    edges.Add(pair.Key);
                    corners.Add((int)(pair.Key >> 32));
                    corners.Add((int)(pair.Key & 0xffffffffL));
                }
                return (edges, corners);
            }

            public Scene(Vector3[] source, int[] sourceTriangles, IReadOnlyList<Vector3[]> meshes, IReadOnlyList<int[]> meshTriangles)
            {
                int count = source.Length;
                for (int m = 0; m < meshes.Count; m++) if (meshes[m] != null && meshTriangles[m] != null) count += meshes[m].Length;
                var positions = new Vector3[count];
                Array.Copy(source, positions, source.Length);
                var tris = new List<int>(sourceTriangles.Length + 3 * 1024);
                AddTriangles(tris, sourceTriangles, 0);
                SourceTriangles = tris.ToArray();
                FirstOther = tris.Count / 3;
                var owner = new List<int>();
                int offset = source.Length;
                _meshFrom = new int[meshes.Count];
                _meshTo = new int[meshes.Count];
                _open = new Lazy<(HashSet<long>, HashSet<int>)>[meshes.Count];
                for (int m = 0; m < meshes.Count; m++)
                {
                    int mesh = m;
                    _open[m] = new Lazy<(HashSet<long>, HashSet<int>)>(() => OpenEdges(mesh));
                    _meshFrom[m] = _meshTo[m] = tris.Count / 3;
                    Vector3[] p = meshes[m];
                    int[] t = meshTriangles[m];
                    if (p == null || t == null) continue;
                    Array.Copy(p, 0, positions, offset, p.Length);
                    int before = tris.Count;
                    AddTriangles(tris, t, offset);
                    for (int i = before; i < tris.Count; i += 3) owner.Add(m);
                    _meshTo[m] = tris.Count / 3;
                    offset += p.Length;
                }
                Owner = owner.ToArray();
                _positions = positions;
                _tris = tris.ToArray();
                Tree = BVHTree.ForPicking(positions, _tris);
            }

            static void AddTriangles(List<int> into, int[] triangles, int offset)
            {
                for (int i = 0; i + 2 < triangles.Length; i += 3)
                {
                    int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                    if (a == b || b == c || a == c) continue;   // collapsed by the weld
                    into.Add(a + offset);
                    into.Add(b + offset);
                    into.Add(c + offset);
                }
            }
        }

        /// <summary>Angle-weighted vertex normals (zero for a vertex in no triangle).</summary>
        static Vector3[] Normals(Vector3[] p, int[] tris)
        {
            var normals = new Vector3[p.Length];
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                Vector3 face = Unit(Vector3.Cross(p[tris[t + 1]] - p[tris[t]], p[tris[t + 2]] - p[tris[t]]));
                for (int k = 0; k < 3; k++)
                {
                    int v = tris[t + k];
                    Vector3 e1 = p[tris[t + (k + 1) % 3]] - p[v], e2 = p[tris[t + (k + 2) % 3]] - p[v];
                    normals[v] += face * (Vector3.Angle(e1, e2) * Mathf.Deg2Rad);
                }
            }
            for (int v = 0; v < normals.Length; v++) normals[v] = Unit(normals[v]);
            return normals;
        }

        /// <summary><paramref name="v"/> divided by its length, or zero (never Unity's .normalized: zero below 1e-5, a small triangle's normal).</summary>
        static Vector3 Unit(Vector3 v)
        {
            float m = v.magnitude;
            return m > 1e-30f ? v / m : Vector3.zero;
        }

        /// <summary>Evenly spread directions on the sphere.</summary>
        static Vector3[] Fibonacci(int count)
        {
            var d = new Vector3[count];
            float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
            for (int i = 0; i < count; i++)
            {
                float y = 1f - (i + 0.5f) * 2f / count;
                float r = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
                float a = i * golden;
                d[i] = new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r);
            }
            return d;
        }
    }
}
