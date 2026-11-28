using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE ONE MEASUREMENT of every reach in the Mesh Editor (Docs/21-two-spaces.md). Each tool
    /// used to carry its own copy — twelve straight-line balls, five surface walks, six
    /// nearest-vertex scans — each measuring in bind space while its ring was drawn in the
    /// picture. Every function here takes the positions to measure in as an array, and every
    /// caller passes the picture: world positions as drawn, in world units, so a radius is the
    /// radius of the ring and needs no conversion.
    ///
    /// Arrays in, a <see cref="Footprint"/> out; nothing here reads the session, so each is tested
    /// on plain arrays (FootprintMeasureTests). The falloff is applied afterwards by
    /// <see cref="Footprint.Weigh"/>, because proportional editing re-weighs the same distances
    /// when only its radius changes.
    /// </summary>
    internal static class FootprintMeasure
    {
        /// <summary>A weight at or below this is no reach at all.</summary>
        internal const float MinFalloff = 1e-6f;

        /// <summary>
        /// Every vertex within <paramref name="radius"/> of <paramref name="centre"/>, straight
        /// line, by scanning all of them. For press-time tools (Grab, Elastic Grab), which measure
        /// once per stroke; ascending welded index.
        /// </summary>
        internal static void Ball(Vector3[] positions, int count, Vector3 centre, float radius, Footprint into)
        {
            into.Clear();
            float radiusSq = radius * radius;
            float cx = centre.x, cy = centre.y, cz = centre.z;
            for (int w = 0; w < count; w++)
            {
                Vector3 p = positions[w];
                float dx = p.x - cx, dy = p.y - cy, dz = p.z - cz;
                float sq = dx * dx + dy * dy + dz * dz;
                if (sq <= radiusSq) into.Add(w, Mathf.Sqrt(sq), -1);
            }
        }

        // ── Walks along the surface ──

        // Pooled: a walk runs on every Connected Only press, and a SortedSet per call (the old
        // walks') allocated a node per push. Called from the main thread only; FromSources'
        // queries are the one parallel pass here, and they touch none of the walk's pools. Every
        // pool here is given back at the session's end (DropPools).
        static float[] _walkDistance = new float[0];
        static int[] _walkStamp = new int[0];
        static int[] _walkSource = new int[0];
        static int _walkGeneration;
        static readonly MinHeap _heap = new MinHeap();

        /// <summary>
        /// Every vertex reachable along the surface from <paramref name="source"/> within
        /// <paramref name="cutoff"/>, with its distance along the surface measured on
        /// <paramref name="positions"/>. Which vertices are connected is a mesh question (the
        /// adjacency); how far along them is a pointing question (the picture's edge lengths).
        /// </summary>
        internal static void Walk(Vector3[] positions, List<int>[] adjacency, int source, float cutoff, Footprint into)
        {
            s_single[0] = source;
            Walk(positions, adjacency, s_single, cutoff, into);
        }

        static readonly int[] s_single = new int[1];

        /// <summary>
        /// The same from several sources at once: each vertex's distance to its NEAREST source
        /// along the surface, and that source. Sources are in the footprint at distance 0.
        /// </summary>
        internal static void Walk(Vector3[] positions, List<int>[] adjacency, IReadOnlyList<int> sources, float cutoff, Footprint into)
            => Walk(positions, adjacency, sources, cutoff, default, float.PositiveInfinity, into);

        /// <summary>
        /// Every vertex connected to <paramref name="source"/> along the surface through vertices
        /// within <paramref name="radius"/> of <paramref name="centre"/>, straight line: the part of
        /// the ball the clicked surface reaches, however far round it the walk goes. Distances are
        /// along the surface, in pop order (nearest first), as <see cref="Walk(Vector3[], List{int}[], int, float, Footprint)"/>.
        ///
        /// Elastic Grab's Connected Only (2.0.86): it weighs by the straight line, so it must reach
        /// every connected vertex of the ball. A walk cut at the same length stops short of that on
        /// any surface, because the walk is never shorter than the straight line (round a limb, and
        /// along a triangle grid's edges by up to about 8 %), and the last vertex it reached kept a
        /// weight while the next one got none: a cliff (BrushFalloffProfileTests).
        /// </summary>
        internal static void WalkInBall(Vector3[] positions, List<int>[] adjacency, int source, Vector3 centre, float radius, Footprint into)
        {
            s_single[0] = source;
            Walk(positions, adjacency, s_single, float.PositiveInfinity, centre, radius, into);
        }

        static void Walk(Vector3[] positions, List<int>[] adjacency, IReadOnlyList<int> sources, float cutoff,
            Vector3 ballCentre, float ballRadius, Footprint into)
        {
            bool inBall = !float.IsPositiveInfinity(ballRadius);
            float ballSq = ballRadius * ballRadius;
            into.Clear();
            int n = positions.Length;
            if (_walkDistance.Length < n)
            {
                _walkDistance = new float[n];
                _walkStamp = new int[n];
                _walkSource = new int[n];
                _walkGeneration = 0;
            }
            int gen = ++_walkGeneration;
            if (gen == int.MaxValue) { System.Array.Clear(_walkStamp, 0, _walkStamp.Length); _walkGeneration = gen = 1; }

            _heap.Clear();
            for (int i = 0; i < sources.Count; i++)
            {
                int s = sources[i];
                if ((uint)s >= (uint)n) continue;
                if (_walkStamp[s] == gen) continue;   // listed twice: one entry, as for any vertex
                _walkStamp[s] = gen;
                _walkDistance[s] = 0f;
                _walkSource[s] = s;
                _heap.Push(0f, s);
            }

            while (_heap.Count > 0)
            {
                _heap.Pop(out float dist, out int current);
                if (dist > _walkDistance[current]) continue;   // a stale entry: a shorter path came first
                into.Add(current, dist, _walkSource[current]);
                List<int> neighbours = adjacency[current];
                if (neighbours == null) continue;
                Vector3 here = positions[current];
                for (int k = 0; k < neighbours.Count; k++)
                {
                    int nb = neighbours[k];
                    float next = dist + Vector3.Distance(here, positions[nb]);
                    if (next > cutoff) continue;
                    if (inBall && (positions[nb] - ballCentre).sqrMagnitude > ballSq) continue;
                    if (_walkStamp[nb] == gen && next >= _walkDistance[nb]) continue;
                    _walkStamp[nb] = gen;
                    _walkDistance[nb] = next;
                    _walkSource[nb] = _walkSource[current];
                    _heap.Push(next, nb);
                }
            }
        }

        // ── Walks across faces (2.0.87, D-b) ──
        //
        // An edge walk measures the shortest path along edges, which is longer than the path over
        // the surface: where a mesh's quads are all split the same way, the walk can cut diagonally
        // one way only, and along the other diagonal it measures |dx| + |dy|, 41 % too long. A
        // circle of reach then comes out as a hexagon or a diamond. Blender's Connected Only
        // measures across faces, and so does this walk: besides the edges, each triangle carries a
        // distance to its third corner from the two it already has, as if the front came straight
        // from a source point beyond the shared edge (laid flat, the point at the first corner's
        // distance from the first corner and the second's from the second). That front counts only
        // when its straight line to the third corner crosses the shared edge; otherwise the edges
        // decide. A vertex is only updated from corners nearer the source than it, and is looked
        // at again whenever its distance improves, until none does.

        static int[] _reached = new int[0];
        static int _reachedCount;
        static long[] _order = new long[0];

        /// <summary>
        /// Every vertex reachable along the surface from <paramref name="sources"/> within
        /// <paramref name="cutoff"/>, its distance measured across the faces (above), and its nearest
        /// source. Nearest first, ties by index. Sources are in the footprint at distance 0.
        /// </summary>
        internal static void WalkAcrossFaces(Vector3[] positions, List<int>[] adjacency, WeldedTriangles faces,
            IReadOnlyList<int> sources, float cutoff, Footprint into)
        {
            into.Clear();
            int n = positions.Length;
            if (_walkDistance.Length < n)
            {
                _walkDistance = new float[n];
                _walkStamp = new int[n];
                _walkSource = new int[n];
                _walkGeneration = 0;
            }
            int gen = ++_walkGeneration;
            if (gen == int.MaxValue) { System.Array.Clear(_walkStamp, 0, _walkStamp.Length); _walkGeneration = gen = 1; }
            _reachedCount = 0;

            _heap.Clear();
            for (int i = 0; i < sources.Count; i++)
            {
                int s = sources[i];
                if ((uint)s >= (uint)n || _walkStamp[s] == gen) continue;
                Reach(s, 0f, s, gen);
                _heap.Push(0f, s);
            }

            int[] corners = faces.Corners, offsets = faces.Offsets, faceList = faces.Faces;
            while (_heap.Count > 0)
            {
                _heap.Pop(out float dist, out int current);
                if (dist > _walkDistance[current]) continue;   // a stale entry: a shorter distance came since
                Vector3 here = positions[current];

                List<int> neighbours = adjacency[current];
                if (neighbours != null)
                {
                    for (int k = 0; k < neighbours.Count; k++)
                    {
                        int nb = neighbours[k];
                        float next = dist + Vector3.Distance(here, positions[nb]);
                        if (next > cutoff) continue;
                        if (_walkStamp[nb] == gen && next >= _walkDistance[nb]) continue;
                        Reach(nb, next, _walkSource[current], gen);
                        _heap.Push(next, nb);
                    }
                }

                if ((uint)current + 1 >= (uint)offsets.Length) continue;
                for (int f = offsets[current]; f < offsets[current + 1]; f++)
                {
                    int t = 3 * faceList[f];
                    int a = corners[t], b = corners[t + 1], c = corners[t + 2];
                    int p = a == current ? b : a, q = c == current ? b : c;   // the other two corners
                    if (p == q) continue;
                    AcrossTriangle(positions, current, p, q, cutoff, gen);
                    AcrossTriangle(positions, current, q, p, cutoff, gen);
                }
            }

            // Nearest first, ties by index: a distance's bits order like the distance, as none is negative.
            if (_order.Length < _reachedCount) _order = new long[System.Math.Max(_reachedCount, 256)];
            int listed = 0;
            for (int i = 0; i < _reachedCount; i++)
            {
                int v = _reached[i];
                if (_walkDistance[v] > cutoff) continue;
                _order[listed++] = ((long)System.BitConverter.SingleToInt32Bits(_walkDistance[v]) << 32) | (uint)v;
            }
            System.Array.Sort(_order, 0, listed);
            for (int i = 0; i < listed; i++)
            {
                int v = (int)(_order[i] & 0xFFFFFFFF);
                into.Add(v, _walkDistance[v], _walkSource[v]);
            }
        }

        static void Reach(int v, float distance, int source, int gen)
        {
            if (_walkStamp[v] != gen)
            {
                _walkStamp[v] = gen;
                if (_reachedCount == _reached.Length) System.Array.Resize(ref _reached, System.Math.Max(256, _reached.Length * 2));
                _reached[_reachedCount++] = v;
            }
            _walkDistance[v] = distance;
            _walkSource[v] = source;
        }

        /// <summary>
        /// Triangle (<paramref name="from"/>, <paramref name="known"/>, <paramref name="target"/>): when
        /// <paramref name="known"/> has a distance and <paramref name="target"/> lies farther than both,
        /// the distance the front crossing the edge from–known gives <paramref name="target"/>.
        /// </summary>
        static void AcrossTriangle(Vector3[] positions, int from, int known, int target, float cutoff, int gen)
        {
            if (_walkStamp[known] != gen) return;
            float d1 = _walkDistance[from], d2 = _walkDistance[known];
            bool targetReached = _walkStamp[target] == gen;
            if (targetReached && (_walkDistance[target] <= d1 || _walkDistance[target] <= d2)) return;
            float distance = FrontAcross(positions[target], positions[from], positions[known], d1, d2);
            if (distance > cutoff) return;
            // Float rounding must not keep a vertex coming back for ever: an improvement under a
            // millionth of the distance is none.
            if (targetReached && distance >= _walkDistance[target] * (1f - 1e-6f)) return;
            Reach(target, distance, d1 <= d2 ? _walkSource[from] : _walkSource[known], gen);
            _heap.Push(distance, target);
        }

        /// <summary>
        /// The distance at <paramref name="p0"/> of a front that is at <paramref name="d1"/> on
        /// <paramref name="p1"/> and at <paramref name="d2"/> on <paramref name="p2"/>, coming across
        /// the edge p1–p2: the triangle laid flat with p1 at the origin and p2 on the x axis, p0 above
        /// it, and the front's source point below it at d1 from p1 and d2 from p2. Where no such point
        /// exists, or the straight line from it to p0 misses the edge, the shorter way round an edge.
        /// </summary>
        internal static float FrontAcross(Vector3 p0, Vector3 p1, Vector3 p2, float d1, float d2)
        {
            float byEdges = System.Math.Min(d1 + Vector3.Distance(p0, p1), d2 + Vector3.Distance(p0, p2));
            Vector3 edge = p2 - p1;
            float length = edge.magnitude;
            if (length <= 0f || d1 <= 0f || d2 <= 0f) return byEdges;
            Vector3 along = edge / length;
            Vector3 toTarget = p0 - p1;
            float x0 = Vector3.Dot(toTarget, along);
            float y0 = (toTarget - along * x0).magnitude;
            float sx = 0.5f * (length + (d1 * d1 - d2 * d2) / length);
            float sySquared = d1 * d1 - sx * sx;
            if (!(sySquared > 0f)) return byEdges;
            float sy = -Mathf.Sqrt(sySquared);
            // Where the straight line from the source point to p0 crosses the x axis.
            float crossing = sx + (x0 - sx) * (-sy) / (y0 - sy);
            if (crossing < 0f || crossing > length) return byEdges;
            float dx = x0 - sx, dy = y0 - sy;
            return Mathf.Min(Mathf.Sqrt(dx * dx + dy * dy), byEdges);
        }

        // ── Distance to the nearest of several sources, straight line ──

        static readonly KDTree _sources = new KDTree();
        static int[] _sourceStamp = new int[0];
        static int _sourceGeneration;

        // The candidates of one call and each one's query result, pooled. The queries write only
        // their own slot, so they can run on several threads; the footprint is then built from
        // the slots in index order, on the calling thread.
        static int[] _candidate = new int[0];
        static float[] _candidateSq = new float[0];
        static int[] _candidateSource = new int[0];

        /// <summary>
        /// From this many candidates the nearest-source queries run in parallel. Below it,
        /// scheduling costs more than it saves (a query is about 2 µs). A field around one vertex
        /// stays well under it; a field around a 2,000-vertex selection on an 80k mesh is tens of
        /// thousands of candidates, 63 ms on one thread at twice the radius (B6, 2.0.25).
        /// </summary>
        internal const int ParallelCandidates = 4096;

        /// <summary>
        /// Every vertex within <paramref name="cutoff"/> of its nearest source, straight line, with
        /// that distance and source; the sources themselves are left out (proportional editing
        /// gives them weight 1). Vertices outside the sources' bounds grown by the cutoff are
        /// skipped with one test, so a field of radius r around a small selection costs a pass of
        /// comparisons and a nearest-source query for the vertices near it, not one per vertex.
        /// Many queries run in parallel (<see cref="ParallelCandidates"/>); each is the same query
        /// as on one thread and the footprint is built in index order, so the result is the same
        /// bit for bit however the work was split.
        /// </summary>
        internal static void FromSources(Vector3[] positions, int count, ICollection<int> sources, float cutoff, Footprint into)
        {
            into.Clear();
            if (sources.Count == 0) return;

            Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            foreach (int s in sources)
            {
                Vector3 p = positions[s];
                if (p.x < min.x) min.x = p.x; if (p.x > max.x) max.x = p.x;
                if (p.y < min.y) min.y = p.y; if (p.y > max.y) max.y = p.y;
                if (p.z < min.z) min.z = p.z; if (p.z > max.z) max.z = p.z;
            }
            _sources.Build(positions, sources);

            // Which vertices are sources, by stamp: ICollection.Contains is a scan on a List,
            // which would make this O(vertices × sources).
            if (_sourceStamp.Length < positions.Length) { _sourceStamp = new int[positions.Length]; _sourceGeneration = 0; }
            if (++_sourceGeneration == int.MaxValue) { System.Array.Clear(_sourceStamp, 0, _sourceStamp.Length); _sourceGeneration = 1; }
            foreach (int s in sources)
                if ((uint)s < (uint)_sourceStamp.Length) _sourceStamp[s] = _sourceGeneration;

            // THE RIM is Footprint.Weigh's: a vertex is kept when the root of its squared
            // distance, the number the footprint stores, is at most the cutoff. A field measured
            // at a radius and one measured further and re-weighed down to it then keep exactly
            // the same vertices (Constant falloff keeps weight 1 on the rim). The query's bound
            // admits every squared distance whose root can round to the cutoff; the root decides.
            float rootBound = NextUp(cutoff);
            float boundSq = NextUp(rootBound * rootBound);

            // The candidates, in index order: inside the grown bounds and not a source.
            if (_candidate.Length < count)
            {
                _candidate = new int[count];
                _candidateSq = new float[count];
                _candidateSource = new int[count];
            }
            // The cull is exact, not just safe: per axis, the gap to the sources' bounds is
            // computed in the query's own float arithmetic and is never more than the gap to any
            // source, so a vertex dropped here is one the query would drop. (Growing the bounds by
            // the cutoff rounded differently and dropped rim vertices off the origin.)
            int candidates = 0;
            for (int w = 0; w < count; w++)
            {
                Vector3 p = positions[w];
                float ex = p.x > max.x ? p.x - max.x : (p.x < min.x ? min.x - p.x : 0f);
                if (ex * ex >= boundSq) continue;
                float ey = p.y > max.y ? p.y - max.y : (p.y < min.y ? min.y - p.y : 0f);
                if (ey * ey >= boundSq) continue;
                float ez = p.z > max.z ? p.z - max.z : (p.z < min.z ? min.z - p.z : 0f);
                if (ez * ez >= boundSq) continue;
                if (_sourceStamp[w] == _sourceGeneration) continue;
                _candidate[candidates++] = w;
            }

            // One bounded nearest-source query each. A query reads only the tree and the
            // positions, and writes only its own slot.
            if (candidates >= ParallelCandidates)
            {
                int chunk = System.Math.Max(512, candidates / (System.Environment.ProcessorCount * 4));
                Parallel.ForEach(Partitioner.Create(0, candidates, chunk), range =>
                {
                    for (int i = range.Item1; i < range.Item2; i++) Query(positions, i, boundSq);
                });
            }
            else
            {
                for (int i = 0; i < candidates; i++) Query(positions, i, boundSq);
            }

            for (int i = 0; i < candidates; i++)
            {
                int src = _candidateSource[i];
                if (src < 0) continue;
                float distance = Mathf.Sqrt(_candidateSq[i]);
                if (distance <= cutoff) into.Add(_candidate[i], distance, src);
            }
        }

        // ── The session's end ──

        /// <summary>
        /// Give the pools back. They keep the size of the largest session measured: 12 bytes a
        /// welded vertex for the walk and 16 for the queries, both sized by the whole picture, so
        /// 4.8 MB and 6.4 MB on 5x80k once both have run. The tree keeps a reference to the last
        /// picture it was built on. MeshEditorSession.Exit has this called once the session is
        /// gone (MeshEditorSceneViewHandler.DropToolsAfterSession), the moment the other tools
        /// give their buffers back. The next measure allocates again. Main thread, between
        /// measures, like every caller here.
        /// </summary>
        internal static void DropPools()
        {
            _walkDistance = new float[0];
            _walkStamp = new int[0];
            _walkSource = new int[0];
            _walkGeneration = 0;
            _heap.Drop();
            _sources.Drop();
            _sourceStamp = new int[0];
            _sourceGeneration = 0;
            _candidate = new int[0];
            _candidateSq = new float[0];
            _candidateSource = new int[0];
            _reached = new int[0];
            _reachedCount = 0;
            _order = new long[0];
        }

        /// <summary>
        /// How many array elements the pools hold, the heap's and the tree's included, with the
        /// picture the tree borrowed. Zero after <see cref="DropPools"/>; for tests.
        /// </summary>
        internal static int HeldLength
            => _walkDistance.Length + _walkStamp.Length + _walkSource.Length + _heap.Capacity
             + _sourceStamp.Length + _candidate.Length + _candidateSq.Length + _candidateSource.Length
             + _sources.HeldLength + _reached.Length + _order.Length;

        /// <summary>The next float above a non-negative <paramref name="x"/> (itself when infinite).</summary>
        static float NextUp(float x)
            => float.IsInfinity(x) || float.IsNaN(x) ? x : System.BitConverter.Int32BitsToSingle(System.BitConverter.SingleToInt32Bits(x) + 1);

        static void Query(Vector3[] positions, int i, float boundSq)
        {
            _candidateSource[i] = _sources.FindNearest(positions[_candidate[i]], boundSq, out float bestSq);
            _candidateSq[i] = bestSq;
        }

        /// <summary>A binary min-heap of (distance, vertex), reused across walks. Its arrays grow on the first push.</summary>
        sealed class MinHeap
        {
            float[] _key = new float[0];
            int[] _value = new int[0];
            internal int Count;

            internal int Capacity => _key.Length + _value.Length;

            internal void Clear() => Count = 0;

            /// <summary>Empty, and the arrays go (FootprintMeasure.DropPools).</summary>
            internal void Drop()
            {
                _key = new float[0];
                _value = new int[0];
                Count = 0;
            }

            internal void Push(float key, int value)
            {
                if (Count == _key.Length)
                {
                    int grown = System.Math.Max(64, Count * 2);
                    System.Array.Resize(ref _key, grown);
                    System.Array.Resize(ref _value, grown);
                }
                int i = Count++;
                while (i > 0)
                {
                    int parent = (i - 1) >> 1;
                    if (!Less(key, value, _key[parent], _value[parent])) break;
                    _key[i] = _key[parent];
                    _value[i] = _value[parent];
                    i = parent;
                }
                _key[i] = key;
                _value[i] = value;
            }

            internal void Pop(out float key, out int value)
            {
                key = _key[0];
                value = _value[0];
                Count--;
                if (Count == 0) return;
                float k = _key[Count];
                int v = _value[Count];
                int i = 0;
                while (true)
                {
                    int left = 2 * i + 1;
                    if (left >= Count) break;
                    int right = left + 1;
                    int child = right < Count && Less(_key[right], _value[right], _key[left], _value[left]) ? right : left;
                    if (!Less(_key[child], _value[child], k, v)) break;
                    _key[i] = _key[child];
                    _value[i] = _value[child];
                    i = child;
                }
                _key[i] = k;
                _value[i] = v;
            }

            // Ties broken by vertex index, as the SortedSet walks did, so the visit order is fixed.
            static bool Less(float ka, int va, float kb, int vb) => ka < kb || (ka == kb && va < vb);
        }
    }
}
