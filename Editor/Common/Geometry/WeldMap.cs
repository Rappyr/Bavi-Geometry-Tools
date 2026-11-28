using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// The two-way map between split vertices (as Unity stores them) and welded vertices (one
    /// geometric point each; Docs/01). Made in one of two ways:
    ///
    /// | Way | Used for |
    /// |---|---|
    /// | <see cref="Build"/>: by distance | A mesh without a weld record: today's rule, 0.1 × the shortest edge (<see cref="BuildForMesh"/>, <see cref="EntryEpsilon"/>) |
    /// | <see cref="FromSplitToWelded(int[], Vector3[], float, out int, out int, out float)"/>: from given ids, with the coincidence check | A weld record (<see cref="MeshWeld"/>) at entry (Docs/24, rule 5), with the distance rule's epsilon as the tolerance |
    /// | <see cref="FromSplitToWelded(int[], Vector3[], out int)"/>: the same check, exact | Tests, and any caller that wants "exactly one point" |
    /// | <see cref="FromSplitToWelded(int[])"/>: from given ids, as they are | A weld carried through a topology operation inside one session |
    ///
    /// <see cref="WeldedToOriginal"/> lists each welded vertex's copies in ascending split order,
    /// and every welded id has at least one copy, both ways.
    /// </summary>
    public class WeldMap
    {
        public int[] OriginalToWelded;   // split vertex index → welded index
        public int[][] WeldedToOriginal; // welded index → all split copy indices
        public int WeldedCount;

        public static WeldMap Build(Vector3[] vertices, float epsilon = 0.0001f)
        {
            float cellSize = Mathf.Max(epsilon * 2f, 0.001f);
            float invCellSize = 1f / cellSize;
            float epsilonSq = epsilon * epsilon;

            var cellMap = new Dictionary<long, List<int>>(vertices.Length, new LongKeyComparer());
            int[] originalToWelded = new int[vertices.Length];
            for (int i = 0; i < originalToWelded.Length; i++)
                originalToWelded[i] = -1;

            int weldedCount = 0;
            var weldedToOrigTemp = new List<List<int>>();

            for (int i = 0; i < vertices.Length; i++)
            {
                if (originalToWelded[i] >= 0) continue;

                Vector3 v = vertices[i];
                int cx = Mathf.FloorToInt(v.x * invCellSize);
                int cy = Mathf.FloorToInt(v.y * invCellSize);
                int cz = Mathf.FloorToInt(v.z * invCellSize);

                int foundWelded = -1;

                // Check 27-cell neighborhood
                for (int dx = -1; dx <= 1 && foundWelded < 0; dx++)
                for (int dy = -1; dy <= 1 && foundWelded < 0; dy++)
                for (int dz = -1; dz <= 1 && foundWelded < 0; dz++)
                {
                    long key = HashCell(cx + dx, cy + dy, cz + dz);
                    if (cellMap.TryGetValue(key, out var bucket))
                    {
                        for (int b = 0; b < bucket.Count; b++)
                        {
                            int other = bucket[b];
                            if ((vertices[other] - v).sqrMagnitude <= epsilonSq)
                            {
                                foundWelded = originalToWelded[other];
                                break;
                            }
                        }
                    }
                }

                if (foundWelded >= 0)
                {
                    originalToWelded[i] = foundWelded;
                    weldedToOrigTemp[foundWelded].Add(i);
                }
                else
                {
                    int wIdx = weldedCount++;
                    originalToWelded[i] = wIdx;
                    weldedToOrigTemp.Add(new List<int> { i });
                }

                long cellKey = HashCell(cx, cy, cz);
                if (!cellMap.TryGetValue(cellKey, out var list))
                {
                    list = new List<int>();
                    cellMap[cellKey] = list;
                }
                list.Add(i);
            }

            var weldedToOrig = new int[weldedCount][];
            for (int w = 0; w < weldedCount; w++)
                weldedToOrig[w] = weldedToOrigTemp[w].ToArray();

            return new WeldMap
            {
                OriginalToWelded = originalToWelded,
                WeldedToOriginal = weldedToOrig,
                WeldedCount = weldedCount
            };
        }

        static long HashCell(int x, int y, int z)
        {
            unchecked
            {
                long h = (long)x * 73856093L ^ (long)y * 19349663L ^ (long)z * 83492791L;
                return h;
            }
        }

        /// <summary>Shortest non-degenerate edge; used to derive the weld epsilon (0.1 x this).</summary>
        public static float ComputeMinEdgeLength(Vector3[] positions, int[] triangles)
        {
            float minSq = float.MaxValue;
            for (int t = 0; t < triangles.Length; t += 3)
            {
                Vector3 a = positions[triangles[t]];
                Vector3 b = positions[triangles[t + 1]];
                Vector3 c = positions[triangles[t + 2]];

                float d0 = (b - a).sqrMagnitude;
                float d1 = (c - b).sqrMagnitude;
                float d2 = (a - c).sqrMagnitude;

                if (d0 > 0f && d0 < minSq) minSq = d0;
                if (d1 > 0f && d1 < minSq) minSq = d1;
                if (d2 > 0f && d2 < minSq) minSq = d2;
            }
            return minSq < float.MaxValue ? Mathf.Sqrt(minSq) : 0f;
        }

        /// <summary>Weld map with the epsilon this package uses everywhere: 0.1 x the shortest edge, never below 1e-7.</summary>
        public static WeldMap BuildForMesh(Vector3[] positions, int[] triangles)
        {
            float minEdge = ComputeMinEdgeLength(positions, triangles);
            return Build(positions, Mathf.Max(minEdge * 0.1f, 1e-7f));
        }

        /// <summary>
        /// The epsilon entry's distance rule welds by (<c>EditableMeshData.FromMesh</c>), from the
        /// mesh's shortest edge (<see cref="ComputeMinEdgeLength"/>): 0.1 × it, 1e-6 when every
        /// edge has zero length, never below 1e-7. The weld record's coincidence check uses the
        /// same value, so the two rules can never disagree about which copies are one point.
        /// </summary>
        public static float EntryEpsilon(float minEdge) => Mathf.Max(minEdge > 0f ? minEdge * 0.1f : 1e-6f, 1e-7f);

        /// <summary>
        /// A weld from given ids: <paramref name="splitToWelded"/>[i] is the welded vertex of split
        /// vertex i, as a weld record keeps it (Docs/24, rule 5). Nothing is welded by position.
        /// Then THE COINCIDENCE CHECK: the copies of one welded vertex must still be one point. A
        /// welded vertex whose copies are not is split apart, and <paramref name="splitApart"/>
        /// counts those.
        ///
        /// Why the check: <c>EditableMeshData.ApplyToMesh</c> writes a welded vertex's position onto
        /// all its copies. If a writer moved two copies apart (an Apply To Basis whose copies differ,
        /// a transfer, the Blender round trip) while the ids still say "one vertex", the first edit
        /// of the next session would snap one onto the other, and the save would keep it. The ids
        /// carry no positions, so only this check catches it.
        ///
        /// "One point" means: linked by steps of at most <paramref name="tolerance"/>, the test
        /// today's distance rule welds by. Entry passes that rule's own epsilon
        /// (<see cref="EntryEpsilon"/>); 0 means exactly one point
        /// (<see cref="FromSplitToWelded(int[], Vector3[], out int)"/>).
        ///
        /// | Rule | Why |
        /// |---|---|
        /// | Two copies are linked when they are equal on each of x, y and z, or when <c>(a - b).sqrMagnitude &lt;= tolerance * tolerance</c> | The second is <see cref="Build"/>'s own expression, so a weld it made comes back whole on the same positions: it joined each copy to one within the same epsilon. <c>Vector3 ==</c> is not used: it is approximate (about 1e-5). -0 and +0 are one point; NaN is linked to nothing, as the distance rule never welds it either |
        /// | Linked copies form a group, also through a chain (a to b to c, with a and c farther apart) | <see cref="Build"/> welds chains too, so a chain it welded is never split here |
        /// | The ids decide which copies may be one vertex; positions never join two welded vertices | A Split Faces rim and touching Join parts stay apart however close they are (Docs/24) |
        /// | The group holding the lowest split index keeps the welded id | That copy gives the welded vertex its position (<c>WeldedPositions</c> takes the first copy), and no given id moves, so data kept per welded id still lands on the same vertices |
        /// | Each other group gets a new welded id after the given ones, in order of welded id, then of its lowest copy | The result depends on nothing but the ids, the positions and the tolerance |
        /// | The ids must be a weld: one per position, from 0 up without a gap | Broken ids stop here (<see cref="ArgumentException"/>) rather than becoming a welded vertex with no copy. A record's ids are checked before (<see cref="MeshWeld"/> rule 4), so only a caller's bug reaches this |
        /// | A welded vertex with more than a few dozen copies is grouped through a grid, as <see cref="Build"/> is | A damaged or hostile record that names one welded vertex for every split vertex passes the record's own check. Comparing every pair is quadratic: 13.8 s for 60,000 copies (measured 2026-10-10), so about 14 minutes for 400,000, with the editor frozen at Tab. Through the grid: 47 ms and 317 ms |
        ///
        /// <paramref name="keptNear"/> counts the welded vertices, after the check, whose copies are
        /// one point by the tolerance but not exactly, and <paramref name="largestNearGap"/> is the
        /// largest distance of such a copy from its welded vertex's first copy. The run log says both.
        ///
        /// WHY A TOLERANCE, NOT AN EXACT CHECK (review of 2026-10-10). Measured on the owner's avatar
        /// (15 meshes): today's distance weld joins copies that are not exactly at one point on 6 of
        /// them (1 to 20 welded vertices a mesh, at most 2.3e-6 apart), and the versions the Mesh
        /// Editor saved keep those positions, as will the transfers' outputs that carry the record.
        /// An exact check splits each of them at the next entry into two welded vertices at almost
        /// one point: a Grab of one dot tears the seam, and a mirror pairs only one of the two. With
        /// the distance rule's epsilon the check splits only copies that no chain of steps within it
        /// links, so a weld today's rule made comes back whole (on the owner's 19 mesh files: 0
        /// split, against 50 with the exact check), it is never worse than today, and it still
        /// catches a writer that moved copies apart by more than that.
        ///
        /// What it does not remove: the epsilon follows the mesh's shortest edge, as today's rule
        /// does. A later version whose shortest edge shrank below a kept gap splits those copies,
        /// as today's rule would (the owner's Body: 20 copies 1.22e-6 apart, epsilon 1.26e-6).
        /// </summary>
        public static WeldMap FromSplitToWelded(int[] splitToWelded, Vector3[] positions, float tolerance,
            out int splitApart, out int keptNear, out float largestNearGap)
        {
            if (positions == null) throw new ArgumentNullException(nameof(positions));
            if (splitToWelded != null && positions.Length != splitToWelded.Length)
                throw new ArgumentException($"{splitToWelded.Length} welded ids for {positions.Length} positions.", nameof(splitToWelded));
            SortCopies(splitToWelded, out int given, out int[] start, out int[] copies);

            var originalToWelded = (int[])splitToWelded.Clone();
            var weldedToOriginal = new List<int[]>(given);
            var added = new List<int[]>();
            var check = new CoincidenceCheck(positions, tolerance);
            splitApart = 0;
            keptNear = 0;
            float largestNearSq = 0f;
            for (int w = 0; w < given; w++)
            {
                int first = start[w], end = start[w + 1];
                int groups = check.Group(copies, first, end);
                if (groups == 1)
                {
                    var all = new int[end - first];
                    Array.Copy(copies, first, all, 0, all.Length);
                    weldedToOriginal.Add(all);
                    if (check.NotExact(all, ref largestNearSq)) keptNear++;
                    continue;
                }

                splitApart++;
                int[][] parts = check.Parts(copies, first, end, groups);
                weldedToOriginal.Add(parts[0]);
                if (check.NotExact(parts[0], ref largestNearSq)) keptNear++;
                for (int g = 1; g < parts.Length; g++)
                {
                    int id = given + added.Count;
                    foreach (int copy in parts[g]) originalToWelded[copy] = id;
                    added.Add(parts[g]);
                    if (check.NotExact(parts[g], ref largestNearSq)) keptNear++;
                }
            }
            weldedToOriginal.AddRange(added);
            largestNearGap = Mathf.Sqrt(largestNearSq);

            return new WeldMap
            {
                OriginalToWelded = originalToWelded,
                WeldedToOriginal = weldedToOriginal.ToArray(),
                WeldedCount = weldedToOriginal.Count
            };
        }

        /// <summary>
        /// <see cref="FromSplitToWelded(int[], Vector3[], float, out int, out int, out float)"/> with
        /// no tolerance: the copies of a welded vertex stay one only when they are exactly at one
        /// point (equal on each of x, y and z). Entry does not use this form: it would split copies
        /// today's rule welds on purpose (see the tolerance's "why").
        /// </summary>
        public static WeldMap FromSplitToWelded(int[] splitToWelded, Vector3[] positions, out int splitApart) =>
            FromSplitToWelded(splitToWelded, positions, 0f, out splitApart, out _, out _);

        /// <summary>
        /// The weld exactly as given, with no coincidence check: for a weld carried through a
        /// topology operation inside one session (Docs/24: "never rebuilt by position"). That weld
        /// was made for these very vertices, and today's distance rule joins copies a little apart
        /// on purpose (measured on the owner's meshes: up to 2.3e-6 apart); splitting them at an
        /// operation would change the weld in the middle of a session. Throws when the ids are not
        /// a weld, as <see cref="FromSplitToWelded(int[], Vector3[], out int)"/> does.
        /// </summary>
        public static WeldMap FromSplitToWelded(int[] splitToWelded)
        {
            SortCopies(splitToWelded, out int given, out int[] start, out int[] copies);
            var weldedToOriginal = new int[given][];
            for (int w = 0; w < given; w++)
            {
                var all = new int[start[w + 1] - start[w]];
                Array.Copy(copies, start[w], all, 0, all.Length);
                weldedToOriginal[w] = all;
            }
            return new WeldMap
            {
                OriginalToWelded = (int[])splitToWelded.Clone(),
                WeldedToOriginal = weldedToOriginal,
                WeldedCount = given
            };
        }

        /// <summary>
        /// How many welded vertices the coincidence check would split with this
        /// <paramref name="tolerance"/> (<see cref="FromSplitToWelded(int[], Vector3[], float, out int, out int, out float)"/>):
        /// their copies are not one point of <paramref name="positions"/>. Changes nothing; a
        /// diagnostic for a carried weld, which is used as it is.
        /// </summary>
        public int CountWeldedApart(Vector3[] positions, float tolerance)
        {
            if (positions == null) throw new ArgumentNullException(nameof(positions));
            if (positions.Length != OriginalToWelded.Length)
                throw new ArgumentException($"{positions.Length} positions for {OriginalToWelded.Length} split vertices.", nameof(positions));
            var check = new CoincidenceCheck(positions, tolerance);
            int apart = 0;
            for (int w = 0; w < WeldedCount; w++)
            {
                int[] copies = WeldedToOriginal[w];
                if (check.Group(copies, 0, copies.Length) > 1) apart++;
            }
            return apart;
        }

        /// <summary><see cref="CountWeldedApart(Vector3[], float)"/> with no tolerance: copies not exactly at one point.</summary>
        public int CountWeldedApart(Vector3[] positions) => CountWeldedApart(positions, 0f);

        /// <summary>
        /// THE COINCIDENCE CHECK'S GROUPING, one welded vertex at a time: which of its copies are one
        /// point (<see cref="FromSplitToWelded(int[], Vector3[], float, out int, out int, out float)"/>).
        /// Copies are linked by <see cref="Linked"/>; groups are the linked components, numbered in
        /// order of their lowest copy. The buffers are kept from one welded vertex to the next.
        ///
        /// | Copies | How | Cost |
        /// |---|---|---|
        /// | All exactly at the first copy's point (almost every welded vertex) | One pass | n |
        /// | Up to <see cref="PairwiseLimit"/> | Every pair, joined by union-find | n² / 2, at most 496 |
        /// | More | The grid <see cref="Build"/> uses: cells of 2 × the tolerance (at least 0.001), each copy compared with the copies in its 27 cells | About 27 n |
        /// </summary>
        sealed class CoincidenceCheck
        {
            const int PairwiseLimit = 32;

            readonly Vector3[] _positions;
            readonly float _toleranceSq;
            readonly float _invCellSize;
            int[] _parent = new int[PairwiseLimit];
            int[] _group = new int[PairwiseLimit];
            Dictionary<long, List<int>> _cells;

            internal CoincidenceCheck(Vector3[] positions, float tolerance)
            {
                _positions = positions;
                // Not (tolerance > 0) covers NaN: no tolerance, exact points only.
                _toleranceSq = tolerance > 0f ? tolerance * tolerance : 0f;
                _invCellSize = 1f / Mathf.Max(tolerance > 0f ? tolerance * 2f : 0f, 0.001f);
            }

            /// <summary>
            /// Equal on each of x, y and z, or within the tolerance by <see cref="Build"/>'s own
            /// expression (so the comparison rounds exactly as the distance rule's did).
            /// </summary>
            bool Linked(Vector3 a, Vector3 b) =>
                SamePoint(a, b) || (_toleranceSq > 0f && (a - b).sqrMagnitude <= _toleranceSq);

            /// <summary>
            /// The number of groups among <paramref name="copies"/>[<paramref name="first"/>] to
            /// [<paramref name="end"/> - 1] (ascending split indices). After it, <see cref="Parts"/>
            /// lists them when there is more than one.
            /// </summary>
            internal int Group(int[] copies, int first, int end)
            {
                int n = end - first;
                Vector3 p = _positions[copies[first]];
                bool atFirst = true;
                for (int k = first + 1; k < end && atFirst; k++) atFirst = SamePoint(_positions[copies[k]], p);
                if (atFirst) return 1;

                if (_parent.Length < n)
                {
                    _parent = new int[n];
                    _group = new int[n];
                }
                for (int i = 0; i < n; i++) _parent[i] = i;
                if (n <= PairwiseLimit)
                {
                    for (int i = 1; i < n; i++)
                    {
                        Vector3 a = _positions[copies[first + i]];
                        for (int j = 0; j < i; j++)
                            if (Linked(a, _positions[copies[first + j]])) Union(i, j);
                    }
                }
                else
                {
                    LinkThroughGrid(copies, first, n);
                }

                // A component's root is its lowest member (Union keeps the smaller index), and the
                // copies are ascending, so the first time a root is met is its group's lowest copy.
                int groups = 0;
                for (int i = 0; i < n; i++)
                {
                    int root = Find(i);
                    _group[i] = root == i ? groups++ : _group[root];
                }
                return groups;
            }

            /// <summary>The groups <see cref="Group"/> found, each ascending, in order of their lowest copy.</summary>
            internal int[][] Parts(int[] copies, int first, int end, int groups)
            {
                var counts = new int[groups];
                int n = end - first;
                for (int i = 0; i < n; i++) counts[_group[i]]++;
                var parts = new int[groups][];
                for (int g = 0; g < groups; g++) parts[g] = new int[counts[g]];
                var fill = new int[groups];
                for (int i = 0; i < n; i++)
                {
                    int g = _group[i];
                    parts[g][fill[g]++] = copies[first + i];
                }
                return parts;
            }

            /// <summary>True when the copies of <paramref name="group"/> are not all exactly at its first copy's point; widens <paramref name="largestSq"/> to the farthest.</summary>
            internal bool NotExact(int[] group, ref float largestSq)
            {
                Vector3 p = _positions[group[0]];
                bool notExact = false;
                for (int c = 1; c < group.Length; c++)
                {
                    Vector3 q = _positions[group[c]];
                    if (SamePoint(q, p)) continue;
                    notExact = true;
                    float sq = (q - p).sqrMagnitude;
                    if (sq > largestSq) largestSq = sq;
                }
                return notExact;
            }

            /// <summary>
            /// Links each copy with every earlier copy in its own and the 26 neighbouring cells. A
            /// cell is at least twice the tolerance, so no linked pair is missed. A copy with a NaN
            /// links to nothing, so it goes into no cell: many of them cost nothing.
            /// </summary>
            void LinkThroughGrid(int[] copies, int first, int n)
            {
                if (_cells == null) _cells = new Dictionary<long, List<int>>(new LongKeyComparer());
                else _cells.Clear();
                for (int i = 0; i < n; i++)
                {
                    Vector3 a = _positions[copies[first + i]];
                    if (float.IsNaN(a.x) || float.IsNaN(a.y) || float.IsNaN(a.z)) continue;
                    int cx = Mathf.FloorToInt(a.x * _invCellSize);
                    int cy = Mathf.FloorToInt(a.y * _invCellSize);
                    int cz = Mathf.FloorToInt(a.z * _invCellSize);
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (_cells.TryGetValue(HashCell(cx + dx, cy + dy, cz + dz), out List<int> cell))
                            foreach (int j in cell)
                                if (Linked(a, _positions[copies[first + j]])) Union(i, j);
                    long key = HashCell(cx, cy, cz);
                    if (!_cells.TryGetValue(key, out List<int> own)) _cells[key] = own = new List<int>();
                    own.Add(i);
                }
            }

            int Find(int i)
            {
                while (_parent[i] != i)
                {
                    _parent[i] = _parent[_parent[i]];
                    i = _parent[i];
                }
                return i;
            }

            void Union(int a, int b)
            {
                int ra = Find(a), rb = Find(b);
                if (ra == rb) return;
                if (ra < rb) _parent[rb] = ra;
                else _parent[ra] = rb;
            }
        }

        /// <summary>
        /// Checks that <paramref name="splitToWelded"/> is a weld (throws when not) and lists every
        /// welded vertex's copies, ascending, by a counting sort: <paramref name="copies"/> from
        /// <paramref name="start"/>[w] to <paramref name="start"/>[w + 1].
        /// </summary>
        static void SortCopies(int[] splitToWelded, out int given, out int[] start, out int[] copies)
        {
            if (splitToWelded == null) throw new ArgumentNullException(nameof(splitToWelded));
            if (!TryCountWelded(splitToWelded, out given, out string problem))
                throw new ArgumentException("The welded ids are not a weld: " + problem + ".", nameof(splitToWelded));
            int n = splitToWelded.Length;
            start = new int[given + 1];
            for (int i = 0; i < n; i++) start[splitToWelded[i] + 1]++;
            for (int w = 0; w < given; w++) start[w + 1] += start[w];
            copies = new int[n];
            var fill = new int[given];
            Array.Copy(start, fill, given);
            for (int i = 0; i < n; i++) copies[fill[splitToWelded[i]]++] = i;
        }

        /// <summary>Exactly one point (summary of <see cref="FromSplitToWelded(int[], Vector3[], float, out int, out int, out float)"/>): never <c>Vector3 ==</c>, which is approximate.</summary>
        static bool SamePoint(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;

        /// <summary>
        /// Whether <paramref name="splitToWelded"/> is a weld: every id 0 or more and below the
        /// split count, and every id from 0 to the largest used by some split vertex. True with
        /// the welded count (0 for no split vertices); false with the first broken rule in plain
        /// words. Never throws; the weld record checks its stored ids with it.
        /// </summary>
        internal static bool TryCountWelded(int[] splitToWelded, out int weldedCount, out string problem)
        {
            weldedCount = 0;
            if (splitToWelded == null) { problem = "there are no welded ids"; return false; }
            int n = splitToWelded.Length, largest = -1;
            for (int i = 0; i < n; i++)
            {
                int w = splitToWelded[i];
                if (w < 0 || w >= n)
                {
                    problem = $"split vertex {N(i)} names welded vertex {N(w)}, outside 0 to {N(n - 1)}";
                    return false;
                }
                if (w > largest) largest = w;
            }
            var used = new bool[largest + 1];
            for (int i = 0; i < n; i++) used[splitToWelded[i]] = true;
            for (int w = 0; w < used.Length; w++)
                if (!used[w])
                {
                    problem = $"welded vertex {N(w)} has no split vertex (the ids must run from 0 to {N(largest)} without a gap)";
                    return false;
                }
            weldedCount = largest + 1;
            problem = null;
            return true;
        }

        static string N(int value) => value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    }
}
