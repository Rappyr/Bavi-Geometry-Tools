using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// GUESSED QUADS (Docs/29, plan 1): for a mesh whose polygons are not known (no record kept with it,
    /// no FBX to match), which triangles to treat as one quad face. The mesh is never changed; the answer
    /// is a <see cref="PolygonData"/> over the mesh's welded vertices, the same type the FBX match gives,
    /// so faces, hidden diagonals, loops, rings and face loops take it unchanged. It is a guess: the
    /// session shows it as one, keeps it for the session only, and never saves it.
    ///
    /// The method is the research's best (Docs/28 and 29, "UVF+Opt+Reg"), measured over every mesh of a
    /// body and an outfit cut seven ways: about 90 % of the author's quad loops kept, against 63 % for
    /// Blender's Tris to Quads.
    ///
    /// | Step | Rule | Why |
    /// |---|---|---|
    /// | Walls | Never join across a seam (UV0 split), a material border, or a hard edge (split normals); hard edges are ignored when half or more of the edges are hard (a flat-shaded mesh) | No true diagonal lies on one |
    /// | Gates | The two triangles make a convex quad; they meet at no more than 90°; its worst corner is within 80° of a right angle | Loose on purpose: a quad refused leaves two triangles, and every loop through them breaks |
    /// | Cost | worst corner off 90° / 90 + the same in UV0 / 90 + 1.5 × face angle / 40° + 0.25 when the shared edge is not the longest side of both | UV shape tells a diagonal from a real edge best; stolen halves are folded |
    /// | Order | One queue over triangles by margin: the second-best option (or staying a triangle, cost 3) minus the best; a pair's neighbours are scored again | The clearest decisions first |
    /// | Repair | A lone triangle may take a paired neighbour when that neighbour's old partner can pair with another lone triangle for less | One more quad where the order left two triangles |
    /// | Local optimum | Where a triangle has a cheaper option than its pair, the triangles around it are paired again every way and the cheapest kept (the regularity term below counts here too) | Most mistakes are the order's, not the cost's |
    /// | Regularity | Around each inner vertex with other than four faces, the same, with 0.25 per face off four added | A loop ends at such a vertex |
    ///
    /// Two author triangles that form a clean quad are joined too; the owner's rule: that is fine.
    /// </summary>
    public static class QuadGuess
    {
        const float MaxFace = 90f, MaxShape = 80f, FaceWeight = 1.5f, NotLongestCost = 0.25f, AloneCost = 3f, RegularityWeight = 0.25f;
        const int SearchLimit = 20000;

        /// <summary>
        /// The guessed faces of one mesh.
        /// </summary>
        /// <param name="triangles">Split vertex indices, three per triangle (the mesh's own order).</param>
        /// <param name="splitToWelded">Each split vertex's welded vertex.</param>
        /// <param name="welded">Each welded vertex's position.</param>
        /// <param name="uv">UV0 per split vertex, or null.</param>
        /// <param name="normals">Normals per split vertex, or null.</param>
        /// <param name="triangleSlot">Each triangle's material slot, or null.</param>
        /// <param name="quadCount">How many quads were guessed.</param>
        public static PolygonData Guess(int[] triangles, int[] splitToWelded, Vector3[] welded, Vector2[] uv, Vector3[] normals,
            int[] triangleSlot, out int quadCount)
        {
            if (triangles == null) throw new ArgumentNullException(nameof(triangles));
            if (splitToWelded == null) throw new ArgumentNullException(nameof(splitToWelded));
            if (welded == null) throw new ArgumentNullException(nameof(welded));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var g = new Guesser(triangles, splitToWelded, welded, uv, normals, triangleSlot);
            double topology = clock.Elapsed.TotalMilliseconds;
            g.Run(clock);
            PolygonData result = g.Result(out quadCount);
            LastTimings = $"topology {topology:F0} ms, {g.Timings}, result {clock.Elapsed.TotalMilliseconds - g.EndMs:F0} ms";
            return result;
        }

        /// <summary>What each step of the last guess cost (for the run log).</summary>
        public static string LastTimings { get; private set; } = "";

        /// <summary>The working state of one guess.</summary>
        sealed class Guesser
        {
            readonly int[] _split;
            readonly Vector3[] _welded;
            readonly Vector2[] _uv;
            readonly Vector3[] _normals;
            readonly int[] _slot;
            readonly SurfaceTopology _topology;
            readonly int _n;
            readonly Vector3[] _triangleNormal;
            readonly int[] _partner;

            // Candidates: two triangles, the quad they make (A, D, B, C), its cost.
            readonly List<int> _candT0 = new List<int>(), _candT1 = new List<int>(), _candQuad = new List<int>();
            readonly List<float> _candOwn = new List<float>();
            readonly int[] _options;   // three per triangle, -1 for none

            public Guesser(int[] triangles, int[] splitToWelded, Vector3[] welded, Vector2[] uv, Vector3[] normals, int[] slot)
            {
                _split = triangles;
                _welded = welded;
                _uv = uv != null && uv.Length == splitToWelded.Length ? uv : null;
                _normals = normals != null && normals.Length == splitToWelded.Length ? normals : null;
                _slot = slot;
                _topology = SurfaceTopology.Build(triangles, splitToWelded, welded.Length, welded);
                _n = triangles.Length / 3;
                _triangleNormal = new Vector3[_n];
                for (int t = 0; t < _n; t++)
                {
                    Vector3 a = welded[_topology.CornerVertex[3 * t]], b = welded[_topology.CornerVertex[3 * t + 1]], c = welded[_topology.CornerVertex[3 * t + 2]];
                    _triangleNormal[t] = Unit(Vector3.Cross(b - a, c - a));
                }
                _partner = new int[_n];
                for (int t = 0; t < _n; t++) _partner[t] = -1;
                _options = new int[3 * _n];
                for (int i = 0; i < _options.Length; i++) _options[i] = -1;
            }

            public string Timings = "";
            public double EndMs;

            public void Run(System.Diagnostics.Stopwatch clock)
            {
                double last = clock.Elapsed.TotalMilliseconds;
                string Lap(string name)
                {
                    double now = clock.Elapsed.TotalMilliseconds;
                    string text = $"{name} {now - last:F0} ms";
                    last = now;
                    return text;
                }
                FindCandidates();
                string a = Lap("candidates");
                ClearestFirst();
                string b = Lap("clearest first");
                RepairPass();
                string c = Lap("repair");
                OptimumPass();
                string d = Lap("local optimum");
                RegularityPass();
                string e = Lap("regularity");
                Timings = string.Join(", ", a, b, c, d, e);
                EndMs = last;
            }

            public PolygonData Result(out int quadCount)
            {
                var start = new List<int> { 0 };
                var points = new List<int>(4 * _n);
                var trianglePolygon = new int[_n];
                var cornerSlot = new int[3 * _n];
                quadCount = 0;
                for (int t = 0; t < _n; t++)
                {
                    int p = _partner[t];
                    if (p >= 0 && p < t) continue;
                    int polygon = start.Count - 1;
                    if (p >= 0)
                    {
                        int c = FindCandidate(t, p);
                        int q = 4 * c;
                        for (int k = 0; k < 4; k++) points.Add(_candQuad[q + k]);
                        foreach (int tri in new[] { t, p })
                        {
                            trianglePolygon[tri] = polygon;
                            for (int k = 0; k < 3; k++)
                            {
                                int v = _topology.CornerVertex[3 * tri + k];
                                int slot = 0;
                                while (slot < 3 && _candQuad[q + slot] != v) slot++;
                                cornerSlot[3 * tri + k] = slot;
                            }
                        }
                        quadCount++;
                    }
                    else
                    {
                        for (int k = 0; k < 3; k++) { points.Add(_topology.CornerVertex[3 * t + k]); cornerSlot[3 * t + k] = k; }
                        trianglePolygon[t] = polygon;
                    }
                    start.Add(points.Count);
                }
                return new PolygonData(_welded.Length, trianglePolygon, cornerSlot, start.ToArray(), points.ToArray());
            }

            // ---------------------------------------------------------------- candidates

            void FindCandidates()
            {
                var edges = new List<int>();
                int hardCount = 0;
                var walls = new byte[_topology.EdgeCount];
                for (int e = 0; e < _topology.EdgeCount; e++)
                {
                    int c = _topology.EdgeCorner[e];
                    int twin = _topology.Twin[c];
                    if (twin < 0 || c / 3 == twin / 3) continue;
                    if ((_topology.EdgeFlags[e] & (SurfaceTopology.EdgeNonManifold | SurfaceTopology.EdgeFlippedPair)) != 0) continue;
                    int[] v = _topology.CornerVertex;
                    if (v[twin] == v[c]) continue;   // wound the same way
                    walls[e] = Walls(c, twin);
                    if ((walls[e] & 2) != 0) hardCount++;
                    edges.Add(e);
                }
                bool hardWalls = hardCount * 2 < edges.Count;

                // Each edge on its own (in parallel), then taken in edge order, so the result never
                // depends on the threads.
                var own = new float[edges.Count];
                var quads = new int[4 * edges.Count];
                System.Threading.Tasks.Parallel.For(0, edges.Count, i =>
                {
                    own[i] = float.NaN;
                    int e = edges[i];
                    byte w = walls[e];
                    if ((w & (1 | 4)) != 0 || (hardWalls && (w & 2) != 0)) return;
                    int c = _topology.EdgeCorner[e], t0 = c / 3, t1 = _topology.Twin[c] / 3;
                    if (_triangleNormal[t0] == Vector3.zero || _triangleNormal[t1] == Vector3.zero) return;
                    float face = Vector3.Angle(_triangleNormal[t0], _triangleNormal[t1]);
                    if (face > MaxFace) return;
                    if (!Quad(e, t0, t1, out Corners4 quad)) return;
                    float shape = ShapeError(quad, Unit(_triangleNormal[t0] + _triangleNormal[t1]));
                    if (shape < 0f || shape > MaxShape) return;
                    float uvShape = UvShapeError(quad, t0, t1);
                    own[i] = shape / 90f + FaceWeight * face / 40f + (LongestOfBoth(e, t0, t1) ? 0f : NotLongestCost)
                        + (uvShape >= 0f ? uvShape / 90f : 0f);
                    for (int k = 0; k < 4; k++) quads[4 * i + k] = quad[k];
                });
                for (int i = 0; i < edges.Count; i++)
                {
                    if (float.IsNaN(own[i])) continue;
                    int c = _topology.EdgeCorner[edges[i]], t0 = c / 3, t1 = _topology.Twin[c] / 3;
                    int index = _candOwn.Count;
                    _candT0.Add(t0); _candT1.Add(t1); _candOwn.Add(own[i]);
                    for (int k = 0; k < 4; k++) _candQuad.Add(quads[4 * i + k]);
                    AddOption(t0, index);
                    AddOption(t1, index);
                }
            }

            void AddOption(int t, int candidate)
            {
                for (int k = 0; k < 3; k++)
                    if (_options[3 * t + k] < 0) { _options[3 * t + k] = candidate; return; }
            }

            /// <summary>Seam 1, hard 2, material 4 on the edge of corner <paramref name="c"/> with its twin.</summary>
            byte Walls(int c, int twin)
            {
                // The twin's corner at c's own vertex, and at c's next vertex (it runs the other way).
                int atStart = SurfaceTopology.Next(twin), atEnd = twin;
                int a0 = _split[c], b0 = _split[SurfaceTopology.Next(c)], a1 = _split[atStart], b1 = _split[atEnd];
                byte flags = 0;
                if (_uv != null && (Differ(_uv[a0], _uv[a1]) || Differ(_uv[b0], _uv[b1]))) flags |= 1;
                if (_normals != null && (Differ(_normals[a0], _normals[a1]) || Differ(_normals[b0], _normals[b1]))) flags |= 2;
                if (_slot != null && _slot[c / 3] != _slot[twin / 3]) flags |= 4;
                return flags;
            }

            static bool Differ(Vector2 a, Vector2 b) => (a - b).sqrMagnitude > 1e-12f;
            static bool Differ(Vector3 a, Vector3 b) => (a - b).sqrMagnitude > 1e-12f;

            /// <summary>Four corners, without an allocation.</summary>
            struct Corners4
            {
                public int A, D, B, C;
                public int this[int i] => i == 0 ? A : i == 1 ? D : i == 2 ? B : C;
            }

            /// <summary>The quad across edge <paramref name="e"/> in t0's winding: A, D, B, C for t0 = A→B→C sharing A→B; false when it does not close.</summary>
            bool Quad(int e, int t0, int t1, out Corners4 quad)
            {
                quad = default;
                int[] v = _topology.CornerVertex;
                int a = _topology.EdgeV0[e], b = _topology.EdgeV1[e];
                int k = 0;
                for (; k < 3; k++)
                {
                    int x = v[3 * t0 + k], y = v[3 * t0 + (k + 1) % 3];
                    if ((x == a && y == b) || (x == b && y == a)) break;
                }
                if (k == 3) return false;
                int A = v[3 * t0 + k], B = v[3 * t0 + (k + 1) % 3], C = v[3 * t0 + (k + 2) % 3];
                int D = -1;
                for (int j = 0; j < 3; j++)
                {
                    int w = v[3 * t1 + j];
                    if (w != A && w != B) { D = w; break; }
                }
                if (D < 0 || D == C) return false;
                quad = new Corners4 { A = A, D = D, B = B, C = C };
                return true;
            }

            /// <summary>The worst corner's departure from 90° on the quad's plane; -1 when the quad is not convex.</summary>
            float ShapeError(Corners4 quad, Vector3 normal)
            {
                float worst = 0f;
                for (int i = 0; i < 4; i++)
                {
                    Vector3 p = _welded[quad[i]], prev = _welded[quad[(i + 3) % 4]], next = _welded[quad[(i + 1) % 4]];
                    float angle = Vector3.Angle(prev - p, next - p);
                    if (Vector3.Dot(Vector3.Cross(p - prev, next - p), normal) < 0f) return -1f;   // reflex: concave
                    worst = Mathf.Max(worst, Mathf.Abs(angle - 90f));
                }
                return worst;
            }

            /// <summary>The same in UV0 space; -1 without UVs or with no UV area.</summary>
            float UvShapeError(Corners4 quad, int t0, int t1)
            {
                if (_uv == null) return -1f;
                Vector2 u0 = UvAt(quad.A, t0, t1), u1 = UvAt(quad.D, t0, t1), u2 = UvAt(quad.B, t0, t1), u3 = UvAt(quad.C, t0, t1);
                Vector2 Uv(int i) => i == 0 ? u0 : i == 1 ? u1 : i == 2 ? u2 : u3;
                float area = 0f;
                for (int i = 0; i < 4; i++) area += Uv(i).x * Uv((i + 1) % 4).y - Uv((i + 1) % 4).x * Uv(i).y;
                if (float.IsNaN(area) || Mathf.Abs(area) < 1e-12f) return -1f;
                float worst = 0f;
                for (int i = 0; i < 4; i++)
                {
                    Vector2 p = Uv(i), prev = Uv((i + 3) % 4), next = Uv((i + 1) % 4);
                    Vector2 a = prev - p, b = next - p;
                    float la = a.magnitude, lb = b.magnitude;
                    if (la < 1e-12f || lb < 1e-12f) return -1f;
                    float angle = Mathf.Acos(Mathf.Clamp(Vector2.Dot(a, b) / (la * lb), -1f, 1f)) * Mathf.Rad2Deg;
                    float cross = (p.x - prev.x) * (next.y - p.y) - (p.y - prev.y) * (next.x - p.x);
                    if (cross * area < 0f) angle = 360f - angle;
                    worst = Mathf.Max(worst, Mathf.Abs(angle - 90f));
                }
                return worst;
            }

            /// <summary>The UV0 at welded vertex <paramref name="v"/> as t1 (else t0) uses it; NaN when neither does.</summary>
            Vector2 UvAt(int v, int t0, int t1)
            {
                var uv = new Vector2(float.NaN, float.NaN);
                for (int k = 0; k < 3; k++)
                {
                    if (_topology.CornerVertex[3 * t0 + k] == v) uv = _uv[_split[3 * t0 + k]];
                    if (_topology.CornerVertex[3 * t1 + k] == v) uv = _uv[_split[3 * t1 + k]];
                }
                return uv;
            }

            bool LongestOfBoth(int e, int t0, int t1)
            {
                float shared = Vector3.Distance(_welded[_topology.EdgeV0[e]], _welded[_topology.EdgeV1[e]]);
                for (int side = 0; side < 6; side++)
                {
                    int t = side < 3 ? t0 : t1, k = side % 3;
                    int a = _topology.CornerVertex[3 * t + k], b = _topology.CornerVertex[3 * t + (k + 1) % 3];
                    if (Vector3.Distance(_welded[a], _welded[b]) > shared * 1.001f) return false;
                }
                return true;
            }

            static Vector3 Unit(Vector3 v)
            {
                float length = v.magnitude;
                return length > 1e-30f ? v / length : Vector3.zero;
            }

            int Other(int candidate, int t) => _candT0[candidate] == t ? _candT1[candidate] : _candT0[candidate];

            int FindCandidate(int a, int b)
            {
                for (int k = 0; k < 3; k++)
                {
                    int c = _options[3 * a + k];
                    if (c >= 0 && Other(c, a) == b) return c;
                }
                return -1;
            }

            // ---------------------------------------------------------------- clearest first

            int Best(int t, out float bestCost, out float second)
            {
                int best = -1;
                bestCost = float.MaxValue;
                second = AloneCost;
                for (int k = 0; k < 3; k++)
                {
                    int c = _options[3 * t + k];
                    if (c < 0 || _partner[Other(c, t)] >= 0) continue;
                    float cost = _candOwn[c];
                    if (cost < bestCost) { second = Mathf.Min(second, bestCost); bestCost = cost; best = c; }
                    else second = Mathf.Min(second, cost);
                }
                return best;
            }

            void ClearestFirst()
            {
                var heap = new MaxHeap();
                var stamp = new int[_n];
                for (int t = 0; t < _n; t++)
                {
                    int best = Best(t, out float bestCost, out float second);
                    if (best >= 0 && bestCost < AloneCost) heap.Push(second - bestCost, t, 0);
                }
                while (heap.Count > 0)
                {
                    heap.Pop(out int t, out int s);
                    if (_partner[t] >= 0 || s != stamp[t]) continue;
                    int best = Best(t, out float bestCost, out _);
                    if (best < 0 || bestCost >= AloneCost) continue;
                    int t0 = _candT0[best], t1 = _candT1[best];
                    _partner[t0] = t1;
                    _partner[t1] = t0;
                    // Only a neighbour's options changed: score the triangles beside the pair again.
                    for (int side = 0; side < 6; side++)
                    {
                        int twin = _topology.Twin[3 * (side < 3 ? t0 : t1) + side % 3];
                        if (twin < 0) continue;
                        int near = twin / 3;
                        if (_partner[near] >= 0) continue;
                        int nb = Best(near, out float nc, out float ns);
                        if (nb >= 0 && nc < AloneCost) heap.Push(ns - nc, near, ++stamp[near]);
                    }
                }
            }

            // ---------------------------------------------------------------- repair

            float PairCost(int t) => _partner[t] < 0 ? AloneCost : _candOwn[FindCandidate(t, _partner[t])];

            void RepairPass()
            {
                for (int pass = 0; pass < 4; pass++)
                {
                    bool changed = false;
                    for (int t = 0; t < _n; t++)
                    {
                        if (_partner[t] >= 0) continue;
                        for (int k = 0; k < 3 && _partner[t] < 0; k++)
                        {
                            int i = _options[3 * t + k];
                            if (i < 0) continue;
                            int u = Other(i, t), w = _partner[u];
                            if (w < 0) continue;
                            float oldCost = PairCost(u) + 2f * AloneCost;
                            int bestJ = -1;
                            float bestNew = oldCost;
                            for (int m = 0; m < 3; m++)
                            {
                                int j = _options[3 * w + m];
                                if (j < 0) continue;
                                int x = Other(j, w);
                                if (x == t || x == u || _partner[x] >= 0) continue;
                                float total = _candOwn[i] + _candOwn[j];
                                if (total < bestNew - 1e-4f) { bestNew = total; bestJ = j; }
                            }
                            if (bestJ < 0) continue;
                            int xx = Other(bestJ, w);
                            _partner[t] = u; _partner[u] = t;
                            _partner[w] = xx; _partner[xx] = w;
                            changed = true;
                        }
                    }
                    if (!changed) break;
                }
            }

            // ---------------------------------------------------------------- local optimum and regularity

            int[] _faces;
            bool[] _border;

            /// <summary>The corners of the face <paramref name="t"/> is in (its quad, or itself).</summary>
            void FaceCorners(int t, List<int> into)
            {
                into.Clear();
                int p = _partner[t];
                if (p >= 0)
                {
                    int c = FindCandidate(t, p);
                    for (int k = 0; k < 4; k++) into.Add(_candQuad[4 * c + k]);
                }
                else for (int k = 0; k < 3; k++) into.Add(_topology.CornerVertex[3 * t + k]);
            }

            void CountFaces()
            {
                _faces = new int[_welded.Length];
                _border = new bool[_welded.Length];
                var corners = new List<int>(4);
                for (int t = 0; t < _n; t++)
                {
                    if (_partner[t] >= 0 && _partner[t] < t) continue;
                    FaceCorners(t, corners);
                    foreach (int v in corners) _faces[v]++;
                }
                for (int c = 0; c < _topology.CornerVertex.Length; c++)
                    if (_topology.Twin[c] < 0) { _border[_topology.CornerVertex[c]] = true; _border[_topology.CornerVertex[SurfaceTopology.Next(c)]] = true; }
            }

            bool HasCheaper(int t)
            {
                float now = PairCost(t);
                for (int k = 0; k < 3; k++)
                {
                    int c = _options[3 * t + k];
                    if (c >= 0 && _candOwn[c] < now - 1e-4f) return true;
                }
                return false;
            }

            void OptimumPass()
            {
                CountFaces();
                var queue = new Queue<int>();
                var queued = new bool[_n];
                for (int t = 0; t < _n; t++) if (HasCheaper(t)) { queue.Enqueue(t); queued[t] = true; }
                int budget = 4 * _n;
                var window = new HashSet<int>();
                var grow = new List<int>();
                while (queue.Count > 0 && budget-- > 0)
                {
                    int t = queue.Dequeue();
                    queued[t] = false;
                    if (!HasCheaper(t)) continue;
                    window.Clear();
                    window.Add(t);
                    for (int level = 0; level < 2; level++)
                    {
                        grow.Clear();
                        grow.AddRange(window);
                        foreach (int a in grow)
                        {
                            if (_partner[a] >= 0) window.Add(_partner[a]);
                            for (int k = 0; k < 3; k++) { int c = _options[3 * a + k]; if (c >= 0) window.Add(Other(c, a)); }
                        }
                    }
                    grow.Clear();
                    grow.AddRange(window);
                    foreach (int a in grow) if (_partner[a] >= 0) window.Add(_partner[a]);
                    var free = new List<int>(window);
                    free.Sort();
                    if (!TryImprove(free, RegularityWeight)) continue;
                    foreach (int a in free)
                        for (int k = 0; k < 3; k++)
                        {
                            int c = _options[3 * a + k];
                            if (c < 0) continue;
                            int b = Other(c, a);
                            if (!queued[b] && HasCheaper(b)) { queue.Enqueue(b); queued[b] = true; }
                        }
                }
            }

            int Irregularity(int v) => _border[v] ? 0 : Math.Abs(_faces[v] - 4);

            void RegularityPass()
            {
                CountFaces();
                var at = new List<int>[_welded.Length];
                for (int t = 0; t < _n; t++)
                    for (int k = 0; k < 3; k++) (at[_topology.CornerVertex[3 * t + k]] ??= new List<int>(6)).Add(t);
                var queue = new Queue<int>();
                var queued = new bool[_welded.Length];
                for (int v = 0; v < _welded.Length; v++) if (Irregularity(v) > 0) { queue.Enqueue(v); queued[v] = true; }
                int budget = 4 * _welded.Length;
                var window = new HashSet<int>();
                while (queue.Count > 0 && budget-- > 0)
                {
                    int v = queue.Dequeue();
                    queued[v] = false;
                    if (Irregularity(v) == 0 || at[v] == null) continue;
                    window.Clear();
                    foreach (int t in at[v])
                    {
                        window.Add(t);
                        if (_partner[t] >= 0) window.Add(_partner[t]);
                    }
                    foreach (int t in new List<int>(window))
                        for (int k = 0; k < 3; k++)
                        {
                            int twin = _topology.Twin[3 * t + k];
                            if (twin >= 0) window.Add(twin / 3);
                        }
                    var free = new List<int>();
                    foreach (int t in window) if (_partner[t] < 0 || window.Contains(_partner[t])) free.Add(t);
                    free.Sort();
                    if (free.Count < 2 || !TryImprove(free, RegularityWeight)) continue;
                    foreach (int t in free)
                        for (int k = 0; k < 3; k++)
                        {
                            int w = _topology.CornerVertex[3 * t + k];
                            if (!queued[w] && Irregularity(w) > 0) { queue.Enqueue(w); queued[w] = true; }
                        }
                }
            }

            /// <summary>
            /// Pair the free triangles (every partner among them) again every possible way, keeping the
            /// cheapest: own cost + staying-a-triangle cost + <paramref name="regularity"/> × Σ |faces − 4|
            /// over the inner vertices they touch. True when the pairing changed.
            /// </summary>
            bool TryImprove(List<int> free, float regularity)
            {
                var vertices = new List<int>();
                var seen = new HashSet<int>();
                foreach (int t in free)
                    for (int k = 0; k < 3; k++) if (seen.Add(_topology.CornerVertex[3 * t + k])) vertices.Add(_topology.CornerVertex[3 * t + k]);

                // Faces at each touched vertex from outside the window: the window's own taken off.
                var work = new Dictionary<int, int>(vertices.Count);
                foreach (int v in vertices) work[v] = _faces[v];
                var corners = new List<int>(4);
                double currentCost = 0;
                foreach (int t in free)
                {
                    if (_partner[t] >= 0 && _partner[t] < t) continue;
                    FaceCorners(t, corners);
                    foreach (int v in corners) work[v]--;
                    currentCost += PairCost(t);
                }
                var baseFaces = new Dictionary<int, int>(work);

                double Score(double cost)
                {
                    if (regularity <= 0f) return cost;
                    double irregular = 0;
                    foreach (var kv in work) if (!_border[kv.Key]) irregular += Math.Abs(kv.Value - 4);
                    return cost + regularity * irregular;
                }

                // The current pairing's score.
                foreach (int t in free)
                {
                    if (_partner[t] >= 0 && _partner[t] < t) continue;
                    FaceCorners(t, corners);
                    foreach (int v in corners) work[v]++;
                }
                double best = Score(currentCost) - 1e-4;
                foreach (int v in vertices) work[v] = baseFaces[v];

                int count = free.Count;
                var assign = new int[count];
                for (int i = 0; i < count; i++) assign[i] = -2;
                var index = new Dictionary<int, int>(count);
                for (int i = 0; i < count; i++) index[free[i]] = i;
                int[] bestAssign = null;
                int nodes = 0;

                void AddQuad(int c, int d) { for (int k = 0; k < 4; k++) work[_candQuad[4 * c + k]] += d; }
                void AddTriangle(int t, int d) { for (int k = 0; k < 3; k++) work[_topology.CornerVertex[3 * t + k]] += d; }

                void Search(int i, double cost)
                {
                    if (++nodes > SearchLimit) return;
                    while (i < count && assign[i] != -2) i++;
                    if (i == count)
                    {
                        double s = Score(cost);
                        if (s < best) { best = s; bestAssign = (int[])assign.Clone(); }
                        return;
                    }
                    if (cost >= best) return;
                    int t = free[i];
                    for (int k = 0; k < 3; k++)
                    {
                        int c = _options[3 * t + k];
                        if (c < 0) continue;
                        int u = Other(c, t);
                        if (!index.TryGetValue(u, out int j) || assign[j] != -2) continue;
                        assign[i] = u; assign[j] = t;
                        AddQuad(c, 1);
                        Search(i + 1, cost + _candOwn[c]);
                        AddQuad(c, -1);
                        assign[i] = assign[j] = -2;
                    }
                    assign[i] = -1;
                    AddTriangle(t, 1);
                    Search(i + 1, cost + AloneCost);
                    AddTriangle(t, -1);
                    assign[i] = -2;
                }
                Search(0, 0);
                if (bestAssign == null) return false;
                for (int i = 0; i < count; i++) _partner[free[i]] = bestAssign[i];
                foreach (int v in vertices) _faces[v] = baseFaces[v];
                foreach (int t in free)
                {
                    if (_partner[t] >= 0 && _partner[t] < t) continue;
                    FaceCorners(t, corners);
                    foreach (int v in corners) _faces[v]++;
                }
                return true;
            }
        }

        /// <summary>A binary max-heap of (priority, triangle, stamp) in flat arrays; equal priorities pop the lower triangle first.</summary>
        sealed class MaxHeap
        {
            float[] _p = new float[256];
            int[] _t = new int[256], _s = new int[256];
            public int Count { get; private set; }

            bool Above(int i, int j) => _p[i] > _p[j] || (_p[i] == _p[j] && _t[i] < _t[j]);

            void Swap(int i, int j)
            {
                (_p[i], _p[j]) = (_p[j], _p[i]);
                (_t[i], _t[j]) = (_t[j], _t[i]);
                (_s[i], _s[j]) = (_s[j], _s[i]);
            }

            public void Push(float p, int t, int s)
            {
                if (Count == _t.Length)
                {
                    Array.Resize(ref _p, 2 * Count);
                    Array.Resize(ref _t, 2 * Count);
                    Array.Resize(ref _s, 2 * Count);
                }
                _p[Count] = p; _t[Count] = t; _s[Count] = s;
                for (int i = Count++; i > 0;)
                {
                    int parent = (i - 1) / 2;
                    if (!Above(i, parent)) break;
                    Swap(i, parent);
                    i = parent;
                }
            }

            public void Pop(out int t, out int s)
            {
                t = _t[0]; s = _s[0];
                Count--;
                _p[0] = _p[Count]; _t[0] = _t[Count]; _s[0] = _s[Count];
                for (int i = 0; ;)
                {
                    int l = 2 * i + 1, r = l + 1, top = i;
                    if (l < Count && Above(l, top)) top = l;
                    if (r < Count && Above(r, top)) top = r;
                    if (top == i) break;
                    Swap(i, top);
                    i = top;
                }
            }
        }
    }
}
