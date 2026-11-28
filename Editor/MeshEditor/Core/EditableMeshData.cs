using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
// `using System.Diagnostics` above is for Stopwatch; the alias that used to disambiguate Debug
// went with the four [FromMesh] Console lines. See BuildSummary.

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Maps split vertices (UV seams, hard edges) to canonical welded positions.
    /// All editing operations work on welded indices to ensure split copies move together.
    /// </summary>

    /// <summary>
    /// IEqualityComparer for long keys (edge pairs, spatial hash cells, etc.).
    /// Mono's default long.GetHashCode() returns (int)v ^ (int)(v >> 32) which
    /// produces catastrophic collisions for many common key patterns.
    /// This comparer uses a multiplicative hash to spread values properly.
    /// </summary>

    /// <summary>
    /// Holds all mutable mesh data for editing. Operates on welded vertex indices
    /// internally; expands to split copies when applying back to the Unity Mesh.
    /// </summary>
    public partial class EditableMeshData
    {
        // Original mesh data (split vertices, as Unity stores them)
        public Vector3[] Positions;
        public Vector3[] Normals;
        public int[] Triangles;
        public int VertexCount;
        public int TriangleCount;

        // Diagnostic: count of triangles whose three corners collapse to two or
        // fewer distinct welded vertices. Populated during BuildWeldedAdjacency.
        // Zero for clean meshes; non-zero values indicate authoring issues
        // (overlapping verts that weld together, or pre-existing zero-area faces).
        public int DegenerateTriangleCount;

        // Welded representation
        public WeldMap Weld;
        public Vector3[] WeldedPositions; // one position per welded vertex

        // Adjacency on welded vertices (for proportional edit BFS and symmetry)
        public List<int>[] WeldedAdjacency;

        int[] _weldedPiece;
        List<int>[] _weldedPieceOf;

        /// <summary>
        /// Each welded vertex's piece: the vertices its edges join it to, as Select Linked takes
        /// them (hidden or not), numbered from 0 in the order of each piece's lowest vertex.
        /// Connected Only keeps a brush or a proportional field to the pieces it starts on, with
        /// the falloff it has without it (2.0.89). Made on first use; made again when the
        /// adjacency is replaced.
        /// </summary>
        internal int[] WeldedPiece
        {
            get
            {
                if (_weldedPiece == null || !ReferenceEquals(_weldedPieceOf, WeldedAdjacency))
                {
                    _weldedPiece = LabelPieces(WeldedAdjacency);
                    _weldedPieceOf = WeldedAdjacency;
                }
                return _weldedPiece;
            }
        }

        static int[] LabelPieces(List<int>[] adjacency)
        {
            int n = adjacency.Length;
            var piece = new int[n];
            for (int i = 0; i < n; i++) piece[i] = -1;
            var stack = new int[n];
            int pieces = 0;
            for (int start = 0; start < n; start++)
            {
                if (piece[start] >= 0) continue;
                int top = 0;
                stack[top++] = start;
                piece[start] = pieces;
                while (top > 0)
                {
                    List<int> neighbours = adjacency[stack[--top]];
                    for (int k = 0; k < neighbours.Count; k++)
                    {
                        int nb = neighbours[k];
                        if (piece[nb] < 0) { piece[nb] = pieces; stack[top++] = nb; }
                    }
                }
                pieces++;
            }
            return piece;
        }

        // CSR (Compressed Sparse Row) flat arrays for high-performance smooth loops.
        // AdjOffsets[v] .. AdjOffsets[v+1] span the neighbor range for vertex v.
        // AdjNeighbors[i] is the neighbor welded index; AdjCotWeights[i] is the edge weight.
        public int[] AdjOffsets;
        public int[] AdjNeighbors;
        public float[] AdjCotWeights;

        // Mesh density metric (computed during BuildWeldedAdjacency)
        public float AverageEdgeLength;

        // Edge set for wireframe rendering (pairs of original vertex indices)
        // Built lazily on first access since wireframe may not be needed immediately.
        int[] _edgeIndices;
        public int[] EdgeIndices
        {
            get
            {
                if (_edgeIndices == null && Triangles != null)
                    BuildEdgeList();
                return _edgeIndices;
            }
        }

        // Transform from mesh local space to world and back
        public Matrix4x4 LocalToWorld;
        public Matrix4x4 WorldToLocal;

        // ── Skinned display: baked posed positions for visual overlay ──
        // When non-null, renderers and raycasts use these instead of bind-pose data.
        // Editing always stays in bind-pose (WeldedPositions); these are read-only.
        public Vector3[] DisplayPositions;          // split verts, world-space (from BakeMesh)
        public Vector3[] DisplayWeldedPositions;    // welded, world-space
        public Matrix4x4 DisplayLocalToWorld;       // identity (display positions already in world)
        public Matrix4x4 DisplayWorldToLocal;       // identity

        // Optional source for skinned-display CPU skinning. When non-null,
        // SkinnedDisplayProvider uses this array (split-vertex, mesh-local) as the
        // bind-pose basis instead of <see cref="Positions"/>. The display-composite
        // hook in MeshEditorSession sets this to its computed composite so that
        // wireframe / vertex points / raycasts reflect the visible surface even
        // when SMR-side weights are zeroed.
        public Vector3[] PositionsOverride;

        // Welded-vertex view of <see cref="PositionsOverride"/> (mesh-local). Same
        // semantics: when non-null, sculpt brush distance / proportional-edit falloff
        // and display raycast hit reconstruction use this so the brush radius
        // matches the visible surface, not bind-pose.
        public Vector3[] WeldedPositionsOverride;

        /// <summary>Welded-vertex array to use for sculpt distance / falloff math:
        /// composite override when present, otherwise the bind-pose working set.</summary>
        public Vector3[] EffectiveWeldedPositions => WeldedPositionsOverride ?? WeldedPositions;

        /// <summary>Split-vertex array to use for raycast hit reconstruction:
        /// composite override when present, otherwise the bind-pose working set.</summary>
        public Vector3[] EffectivePositions => PositionsOverride ?? Positions;

        // BVH for raycasting against display (posed) positions
        BVHTree _displayBvh;
        bool _displayBvhDirty = true;

        // Dirty tracking for incremental display skinning during sculpt drag
        HashSet<int> _dirtyDisplayWelded;

        // Dirty tracking for partial mesh apply (only expand modified welded→split copies)
        HashSet<int> _dirtyMeshWelded;

        // The vertices marked moved since the session's last pairing check (Docs/34, S3), or null
        // until the session starts it. Fed by MarkMeshVertexDirty; made incomplete by every write
        // or commit that marks nothing. See MovedVertexLog.
        MovedVertexLog _movedVertices;

        /// <summary>The moved-vertex log, or null when no session has started one (<see cref="StartMovedVertexLog"/>).</summary>
        internal MovedVertexLog MovedVertices => _movedVertices;

        /// <summary>Start (or restart) the moved-vertex log: empty and complete, from now.</summary>
        internal MovedVertexLog StartMovedVertexLog()
        {
            _movedVertices ??= new MovedVertexLog();
            // Sized by the array the pairing check reads: a mark outside it makes the log incomplete.
            _movedVertices.Start(WeldedPositions != null ? WeldedPositions.Length : 0);
            return _movedVertices;
        }

        /// <summary>Is skinned display data populated?</summary>
        public bool HasDisplayPositions => DisplayPositions != null;

        // BVH for raycasting
        BVHTree _bvh;
        bool _bvhDirty = true;


        /// <summary>
        /// What reading this mesh cost and how it was welded, as a few lines, for the caller's run log.
        ///
        /// These used to be <c>Debug.Log</c> calls with a <c>[FromMesh]</c> prefix — a prefix
        /// that is not one of the package's subsystem prefixes, printed unconditionally, once per
        /// mesh, on entering the editor. Manual check 1's guarantee is that a healthy avatar
        /// produces no Console line at all, and four lines a mesh is what the owner actually saw
        /// while that check said otherwise. The numbers are worth keeping — a weld epsilon and a
        /// split/welded count are exactly what a mesh-shaped bug report needs — so they go where
        /// the rest of the session's record goes: <c>Logs/Bavi-Geometry/MeshEditor/</c>, written
        /// by <see cref="MeshEditorSession.EnterSet"/>.
        ///
        /// The weld lines say which rule welded the mesh (<see cref="WeldedBy"/>), why a weld
        /// record was not used when the mesh has one, how many welded vertices keep copies a little
        /// apart (within the distance rule's epsilon, as that rule welds them), and how many the
        /// coincidence check split apart (<see cref="WeldSplitApart"/>). That last line is Docs/24's
        /// "split apart and logged": a writer moved copies the record still joins.
        /// </summary>
        public string BuildSummary { get; private set; } = string.Empty;

        /// <summary>Which rule welded this mesh at entry (Docs/24, rule 5).</summary>
        public WeldRule WeldedBy { get; private set; }

        /// <summary>
        /// How many welded vertices of the mesh's weld record had copies farther apart than the
        /// distance rule's epsilon, and were split apart at entry
        /// (<see cref="WeldMap.FromSplitToWelded(int[], Vector3[], float, out int, out int, out float)"/>).
        /// 0 for a distance weld and for a carried weld, which is used as it is.
        /// </summary>
        public int WeldSplitApart { get; private set; }

        public static EditableMeshData FromMesh(Mesh mesh, Transform transform)
        {
            // 0 → the mesh's weld record when one fits it, otherwise auto-derive from
            // min-edge × 0.1 (see FromMesh(mesh, transform, weldEpsilon))
            return FromMesh(mesh, transform, 0f);
        }

        /// <summary>
        /// Build with an explicit weld epsilon. Use a smaller value on meshes with
        /// dense bevels/detail where the default (0.1 mm) collapses distinct
        /// vertices and produces asymmetric welding.
        /// Pass <c>weldEpsilon &lt;= 0</c> to auto-derive epsilon from the mesh's
        /// minimum triangle-edge length (0.1 × min edge, guaranteed smaller than
        /// the closest intentionally-distinct vertex pair).
        ///
        /// THE WELD (Docs/24, rule 5), in this order:
        ///
        /// | Case | Weld | Why |
        /// |---|---|---|
        /// | <c>weldEpsilon &lt;= 0</c> and the mesh's <see cref="MeshWeld"/> record passes its identity check | The record's ids, then the coincidence check (<see cref="WeldMap.FromSplitToWelded(int[], Vector3[], float, out int, out int, out float)"/>) within the distance rule's epsilon | A Split Faces piece stays apart and touching Join parts stay two: positions never join two recorded welded vertices. The epsilon only decides whether one recorded welded vertex is still one point, so a record of a distance weld comes back whole |
        /// | <c>weldEpsilon &lt;= 0</c>, no record or one that fails | Today's rule: by distance, 0.1 × the shortest edge (<see cref="WeldMap.EntryEpsilon"/>) | Meshes saved before records existed, and FBX meshes, weld as they always did; the summary says why the record was not used |
        /// | <c>weldEpsilon &gt; 0</c> | By distance with that epsilon, the record ignored | The caller asked for a distance weld (the symmetry diagnostics) |
        ///
        /// A carried weld has its own overload, <see cref="FromMesh(Mesh, Transform, int[])"/>.
        /// </summary>
        public static EditableMeshData FromMesh(Mesh mesh, Transform transform, float weldEpsilon)
        {
            var sw = Stopwatch.StartNew();
            var summary = new System.Text.StringBuilder();
            EditableMeshData data = ReadMesh(mesh, transform, summary, sw);

            if (weldEpsilon <= 0f)
            {
                sw.Restart();
                MeshWeld record = MeshWeld.FindIn(mesh);
                if (record != null)
                {
                    if (record.TryRead(mesh, data.Triangles, out int[] splitToWelded, out string problem))
                    {
                        WeldFromRecord(data, splitToWelded, summary, sw);
                        return FinishFromMesh(data, summary, sw);
                    }
                    summary.Append($"\n[FromMesh] The weld record was not used, so the mesh is welded by distance: {problem}");
                }
                else
                {
                    summary.Append("\n[FromMesh] No weld record: welded by distance.");
                }
            }

            // Auto-epsilon: scan triangle edges for the minimum non-zero edge length,
            // then take a fraction of it so no intentionally-distinct edge can be
            // collapsed. Avoids the asymmetric welding seen with a fixed epsilon on
            // meshes that have dense bevels.
            float effectiveEpsilon = Mathf.Max(weldEpsilon, 1e-7f);
            if (weldEpsilon <= 0f)
            {
                float minEdge = WeldMap.ComputeMinEdgeLength(data.Positions, data.Triangles);
                // The one rule (WeldMap.EntryEpsilon), so a weld record's coincidence check, which
                // keeps copies within the same epsilon, can never disagree with this weld.
                effectiveEpsilon = WeldMap.EntryEpsilon(minEdge);
                summary.Append($"\n[FromMesh] Auto weldEpsilon: minEdge={minEdge:G4} -> eps={effectiveEpsilon:G4}");
            }

            // Build weld map
            sw.Restart();
            data.Weld = WeldMap.Build(data.Positions, effectiveEpsilon);
            data.WeldedBy = WeldRule.Distance;
            data.WeldSplitApart = 0;
            summary.Append($"\n[FromMesh] WeldMap.Build (eps={effectiveEpsilon:G4}): {sw.ElapsedMilliseconds}ms"
                + $"  split={data.Positions.Length} welded={data.Weld.WeldedCount}");

            return FinishFromMesh(data, summary, sw);
        }

        /// <summary>
        /// Build with a weld carried through a topology operation (Docs/24, rule 5): the next
        /// stage's re-entry passes the session's own weld, gathered into the new topology, so
        /// nothing is welded by position and the mesh's record, if any, is not read. A Split's rim
        /// keeps its two welded vertices at one point; Join parts that touch stay apart.
        ///
        /// | Rule | Why |
        /// |---|---|
        /// | <paramref name="splitToWelded"/> holds one id per vertex of <paramref name="mesh"/>, from 0 up without a gap, or this throws | A broken carry is a bug in its gather; it must stop, not become a weld |
        /// | The weld is used as it is: no coincidence check splits it (<see cref="WeldMap.FromSplitToWelded(int[])"/>) | "Never rebuilt by position". The session's weld was made for these vertices, and a first entry by distance joins copies a little apart on purpose (measured on the owner's avatar: 6 of 15 meshes, up to 2.3e-6); splitting them at a Delete would change the weld in the middle of a session |
        /// | The summary still counts the welded vertices whose copies are farther apart than the distance rule's epsilon | A diagnostic: after a record entry it is 0 (the record check split those), so a non-zero count there points at a gather that mixed up vertices |
        /// </summary>
        public static EditableMeshData FromMesh(Mesh mesh, Transform transform, int[] splitToWelded)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            if (splitToWelded == null) throw new ArgumentNullException(nameof(splitToWelded));
            var sw = Stopwatch.StartNew();
            var summary = new System.Text.StringBuilder();
            EditableMeshData data = ReadMesh(mesh, transform, summary, sw);
            if (splitToWelded.Length != data.VertexCount)
                throw new ArgumentException(
                    $"The carried weld has {splitToWelded.Length} welded ids; the mesh '{mesh.name}' has {data.VertexCount} vertices.",
                    nameof(splitToWelded));

            sw.Restart();
            data.Weld = WeldMap.FromSplitToWelded(splitToWelded);
            data.WeldedBy = WeldRule.Carried;
            data.WeldSplitApart = 0;
            // The diagnostic uses the record check's tolerance, so it reads 0 after a record entry
            // even where the record keeps copies a little apart.
            float tolerance = WeldMap.EntryEpsilon(WeldMap.ComputeMinEdgeLength(data.Positions, data.Triangles));
            int apart = data.Weld.CountWeldedApart(data.Positions, tolerance);
            summary.Append($"\n[FromMesh] Welded by the weld carried from the session, as it is: {sw.ElapsedMilliseconds}ms"
                + $"  split={data.Positions.Length} welded={data.Weld.WeldedCount}  split apart=0"
                + $"  (welded vertices whose copies are farther apart than eps={tolerance:G4}, kept welded: {apart})");
            return FinishFromMesh(data, summary, sw);
        }

        /// <summary>The mesh's split arrays and transform, read once for every weld rule.</summary>
        static EditableMeshData ReadMesh(Mesh mesh, Transform transform, System.Text.StringBuilder summary, Stopwatch sw)
        {
            var data = new EditableMeshData();
            data.Positions = mesh.vertices;
            data.Normals = mesh.normals;
            data.Triangles = mesh.triangles;
            data.VertexCount = data.Positions.Length;
            data.TriangleCount = data.Triangles.Length / 3;
            data.LocalToWorld = transform.localToWorldMatrix;
            data.WorldToLocal = transform.worldToLocalMatrix;
            summary.Append($"[FromMesh] \"{mesh.name}\" read mesh data: {sw.ElapsedMilliseconds}ms");
            return data;
        }

        /// <summary>
        /// The weld from a record's ids, with the coincidence check, and its summary lines. The
        /// check's tolerance is the distance rule's own epsilon for this mesh
        /// (<see cref="WeldMap.EntryEpsilon"/>): copies today's rule would weld stay one welded
        /// vertex, so a record of a distance weld comes back whole on the same positions (measured:
        /// 6 of the owner's 15 meshes hold such copies, up to 2.3e-6 apart). Only copies farther
        /// apart than that are split.
        /// </summary>
        static void WeldFromRecord(EditableMeshData data, int[] splitToWelded, System.Text.StringBuilder summary, Stopwatch sw)
        {
            float tolerance = WeldMap.EntryEpsilon(WeldMap.ComputeMinEdgeLength(data.Positions, data.Triangles));
            data.Weld = WeldMap.FromSplitToWelded(splitToWelded, data.Positions, tolerance,
                out int splitApart, out int keptNear, out float largestNearGap);
            data.WeldedBy = WeldRule.Record;
            data.WeldSplitApart = splitApart;
            summary.Append($"\n[FromMesh] Welded by the mesh's weld record (coincidence within eps={tolerance:G4}): {sw.ElapsedMilliseconds}ms"
                + $"  split={data.Positions.Length} welded={data.Weld.WeldedCount}  split apart={splitApart}");
            if (keptNear > 0)
                summary.Append($"\n[FromMesh] {keptNear} welded vertices keep copies that are not exactly at one point (at most {largestNearGap:G3} apart, " +
                               "within eps): kept welded, as the distance rule welds them.");
            if (splitApart > 0)
                summary.Append($"\n[FromMesh] {splitApart} welded vertices had copies farther apart than eps (a writer moved them " +
                               "after the weld was kept), so each such point is now its own welded vertex: an edit no longer snaps them together.");
        }

        /// <summary>Welded positions and adjacency, the same for every weld rule.</summary>
        static EditableMeshData FinishFromMesh(EditableMeshData data, System.Text.StringBuilder summary, Stopwatch sw)
        {
            // Build welded positions (use first split copy as canonical position)
            data.WeldedPositions = new Vector3[data.Weld.WeldedCount];
            for (int w = 0; w < data.Weld.WeldedCount; w++)
                data.WeldedPositions[w] = data.Positions[data.Weld.WeldedToOriginal[w][0]];

            // Build adjacency on welded indices
            sw.Restart();
            data.BuildWeldedAdjacency();
            summary.Append($"\n[FromMesh] Adjacency+Cotangent+CSR: {sw.ElapsedMilliseconds}ms");
            data.BuildSummary = summary.ToString();

            // Edge list for wireframe is built lazily on first access

            return data;
        }

        /// <summary>
        /// Scan all triangle edges and return the minimum non-zero edge length.
        /// Used to auto-derive a safe weld epsilon that cannot collapse
        /// intentionally-distinct vertices. Returns 0 when the mesh has no
        /// non-degenerate edges.
        /// </summary>

        /// <summary>
        /// The adjacency of one mesh, built from its triangles: the neighbour lists, the CSR arrays,
        /// the cotangent weights and the average edge length. <see cref="FromMesh(Mesh, Transform)"/>
        /// runs it; the aggregate concatenates the meshes' results instead
        /// (<see cref="ConcatenateAdjacency"/>), and a test holds the two to the same bits.
        /// </summary>
        internal void BuildWeldedAdjacency()
        {
            int vCount = Weld.WeldedCount;
            int triEdgeCount = Triangles.Length; // 3 edges per triangle, triCount * 3

            WeldedAdjacency = new List<int>[vCount];
            for (int i = 0; i < vCount; i++)
                WeldedAdjacency[i] = new List<int>(6); // avg valence ~6

            // Map from edge key → edge insertion index (used to accumulate cotangent weights)
            var comparer = new LongKeyComparer();
            var edgeIndex = new Dictionary<long, int>(triEdgeCount, comparer);
            var cotWeightsTemp = new List<float>(triEdgeCount);

            // Pass 1: Build adjacency + allocate edge slots + accumulate cotangent weights
            int degenerate = 0;
            for (int t = 0; t < Triangles.Length; t += 3)
            {
                int w0 = Weld.OriginalToWelded[Triangles[t]];
                int w1 = Weld.OriginalToWelded[Triangles[t + 1]];
                int w2 = Weld.OriginalToWelded[Triangles[t + 2]];

                // Add edges (builds adjacency lists + allocates edge index)
                AddEdgeIndexed(w0, w1, edgeIndex, cotWeightsTemp);
                AddEdgeIndexed(w1, w2, edgeIndex, cotWeightsTemp);
                AddEdgeIndexed(w2, w0, edgeIndex, cotWeightsTemp);

                // Accumulate cotangent weights for non-degenerate triangles
                if (w0 == w1 || w1 == w2 || w0 == w2) { degenerate++; continue; }

                Vector3 p0 = WeldedPositions[w0];
                Vector3 p1 = WeldedPositions[w1];
                Vector3 p2 = WeldedPositions[w2];

                AccumulateCotangentIndexed(w0, w1, p0, p1, p2, edgeIndex, cotWeightsTemp);
                AccumulateCotangentIndexed(w1, w2, p1, p2, p0, edgeIndex, cotWeightsTemp);
                AccumulateCotangentIndexed(w2, w0, p2, p0, p1, edgeIndex, cotWeightsTemp);
            }
            DegenerateTriangleCount = degenerate;

            // Compute average edge length from all unique edges
            double edgeLenSum = 0;
            foreach (var kv in edgeIndex)
            {
                long k = kv.Key;
                int ea = (int)(k >> 32);
                int eb = (int)(k & 0xFFFFFFFFL);
                edgeLenSum += Vector3.Distance(WeldedPositions[ea], WeldedPositions[eb]);
            }
            AverageEdgeLength = edgeIndex.Count > 0 ? (float)(edgeLenSum / edgeIndex.Count) : 0.001f;

            // Clamp negative/small weights from obtuse triangles
            for (int i = 0; i < cotWeightsTemp.Count; i++)
            {
                if (cotWeightsTemp[i] < 0.01f)
                    cotWeightsTemp[i] = 0.01f;
            }

            // Build CSR flat arrays directly from adjacency + cotangent temp
            BuildCSRAdjacency(edgeIndex, cotWeightsTemp);
        }

        void AddEdgeIndexed(int a, int b, Dictionary<long, int> edgeIndex, List<float> cotWeights)
        {
            if (a == b) return;
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            if (!edgeIndex.ContainsKey(key))
            {
                edgeIndex[key] = cotWeights.Count;
                cotWeights.Add(0f);
                WeldedAdjacency[a].Add(b);
                WeldedAdjacency[b].Add(a);
            }
        }

        void AccumulateCotangentIndexed(int a, int b, Vector3 pa, Vector3 pb, Vector3 pOpp,
            Dictionary<long, int> edgeIndex, List<float> cotWeights)
        {
            Vector3 ea = pa - pOpp;
            Vector3 eb = pb - pOpp;
            float dot = Vector3.Dot(ea, eb);
            float crossMag = Vector3.Cross(ea, eb).magnitude;
            float cot = crossMag > 1e-8f ? dot / crossMag : 0f;

            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            cotWeights[edgeIndex[key]] += cot;
        }

        void BuildCSRAdjacency(Dictionary<long, int> edgeIndex, List<float> cotWeights)
        {
            int vCount = Weld.WeldedCount;
            AdjOffsets = new int[vCount + 1];
            int totalEdges = 0;
            for (int v = 0; v < vCount; v++)
            {
                AdjOffsets[v] = totalEdges;
                totalEdges += WeldedAdjacency[v].Count;
            }
            AdjOffsets[vCount] = totalEdges;

            AdjNeighbors = new int[totalEdges];
            AdjCotWeights = new float[totalEdges];

            for (int v = 0; v < vCount; v++)
            {
                var neighbors = WeldedAdjacency[v];
                int offset = AdjOffsets[v];
                for (int n = 0; n < neighbors.Count; n++)
                {
                    int nb = neighbors[n];
                    AdjNeighbors[offset + n] = nb;

                    // Look up cotangent weight by edge index
                    long key = v < nb ? ((long)v << 32) | (uint)nb : ((long)nb << 32) | (uint)v;
                    AdjCotWeights[offset + n] = cotWeights[edgeIndex[key]];
                }
            }
        }

        void BuildEdgeList()
        {
            var comparer = new LongKeyComparer();
            var edges = new HashSet<long>(Triangles.Length, comparer);
            var edgeList = new List<int>(Triangles.Length * 2);

            for (int t = 0; t < Triangles.Length; t += 3)
            {
                int v0 = Triangles[t];
                int v1 = Triangles[t + 1];
                int v2 = Triangles[t + 2];

                AddOrigEdge(v0, v1, edges, edgeList);
                AddOrigEdge(v1, v2, edges, edgeList);
                AddOrigEdge(v2, v0, edges, edgeList);
            }

            _edgeIndices = edgeList.ToArray();
        }

        static void AddOrigEdge(int a, int b, HashSet<long> set, List<int> list)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            if (set.Add(key))
            {
                list.Add(a);
                list.Add(b);
            }
        }

        /// <summary>
        /// Get world-space position of a welded vertex.
        /// </summary>
        public Vector3 GetWorldPosition(int weldedIndex)
        {
            return LocalToWorld.MultiplyPoint3x4(WeldedPositions[weldedIndex]);
        }

        /// <summary>
        /// Get display-space (posed) world position if available, otherwise bind-pose world position.
        /// </summary>
        public Vector3 GetDisplayWorldPosition(int weldedIndex)
        {
            if (DisplayWeldedPositions != null)
                return DisplayWeldedPositions[weldedIndex];
            return LocalToWorld.MultiplyPoint3x4(WeldedPositions[weldedIndex]);
        }

        /// <summary>
        /// Get or rebuild the BVH tree for raycasting against display (posed) positions.
        /// Falls back to the bind-pose BVH if no display data.
        /// </summary>
        public BVHTree GetDisplayBVH()
        {
            if (DisplayPositions == null) return GetBVH();
            if (_displayBvh == null)
            {
                _displayBvh = BVHTree.ForPicking(DisplayPositions, Triangles);
                _displayBvhDirty = false;
            }
            else if (_displayBvhDirty)
            {
                // Rebind to the current DisplayPositions array — callers may
                // have reassigned it (RebuildDisplayComposite swaps in
                // _displayCompositeWorld; SkinnedDisplay reallocates after
                // Clear), in which case the tree's _verts field would point
                // at the old/stale array and Refit() would read bind-pose data.
                // S3 (SpeedPaths.PartialRefit): only the branches over vertices that moved, the
                // same boxes bit for bit (Common/Geometry/BVHTree.PartialRefit.cs).
                if (SpeedPaths.PartialRefit) _displayBvh.RefitMoved(DisplayPositions);
                else _displayBvh.Refit(DisplayPositions);
                _displayBvhDirty = false;
            }
            return _displayBvh;
        }

        public void MarkDisplayBVHDirty()
        {
            _displayBvhDirty = true;
        }

        /// <summary>
        /// Mark a welded vertex as needing its split copies updated in the Positions array.
        /// Called by tools when modifying vertex positions during drag.
        ///
        /// A TOOL THAT MARKS MUST MARK EVERY VERTEX IT WRITES before it commits with ApplyToMesh:
        /// the symmetry pairing check then walks only the marked vertices (MovedVertexLog, Docs/34
        /// S3). A writer that marks nothing is safe (its commit sends the check to the full walk);
        /// one that marks some writes and not others would hide the others from the check.
        /// </summary>
        public void MarkMeshVertexDirty(int weldedIndex)
        {
            if (_dirtyMeshWelded == null)
                _dirtyMeshWelded = new HashSet<int>();
            _dirtyMeshWelded.Add(weldedIndex);
            _movedVertices?.Note(weldedIndex);
        }

        /// <summary>
        /// Mark a welded vertex as needing display position refresh.
        /// Called by sculpt tools when modifying vertex positions.
        /// Also marks mesh dirty for partial apply.
        /// </summary>
        public void MarkDisplayVertexDirty(int weldedIndex)
        {
            if (_dirtyDisplayWelded == null)
                _dirtyDisplayWelded = new HashSet<int>();
            _dirtyDisplayWelded.Add(weldedIndex);
            MarkMeshVertexDirty(weldedIndex);
        }

        /// <summary>Set of welded indices modified since last display refresh.</summary>
        public HashSet<int> DirtyDisplayWelded => _dirtyDisplayWelded;

        /// <summary>True when there are tracked dirty display vertices.</summary>
        public bool HasDirtyDisplayVertices => _dirtyDisplayWelded != null && _dirtyDisplayWelded.Count > 0;

        /// <summary>Clear the dirty display vertex set after a display refresh.</summary>
        public void ClearDisplayDirtySet() => _dirtyDisplayWelded?.Clear();

        /// <summary>
        /// Find the nearest welded vertex to a bind-pose local position.
        /// Used for mapping mirrored local positions to display space.
        /// </summary>
        public int FindNearestWelded(Vector3 localPos)
        {
            float bestSq = float.MaxValue;
            int best = 0;
            for (int w = 0; w < Weld.WeldedCount; w++)
            {
                float sq = (WeldedPositions[w] - localPos).sqrMagnitude;
                if (sq < bestSq) { bestSq = sq; best = w; }
            }
            return best;
        }

        /// <summary>
        /// Get the display (posed) world position for a bind-pose local point.
        /// Finds the nearest welded vertex and returns its display position.
        /// Falls back to LocalToWorld transform when display data is unavailable.
        /// </summary>
        public Vector3 LocalToDisplay(Vector3 localPos)
        {
            if (!HasDisplayPositions)
                return LocalToWorld.MultiplyPoint3x4(localPos);
            int w = FindNearestWelded(localPos);
            return DisplayWeldedPositions[w];
        }

        /// <summary>
        /// Set welded vertex position in local space.
        /// Marks BVH as dirty.
        /// </summary>
        public void SetWeldedPosition(int weldedIndex, Vector3 localPos)
        {
            WeldedPositions[weldedIndex] = localPos;
            _bvhDirty = true;
            _movedVertices?.UnmarkedWrite();
        }

        /// <summary>
        /// Apply a world-space delta to a welded vertex.
        /// </summary>
        public void ApplyWorldDelta(int weldedIndex, Vector3 worldDelta)
        {
            Vector3 localDelta = WorldToLocal.MultiplyVector(worldDelta);
            WeldedPositions[weldedIndex] += localDelta;
            _bvhDirty = true;
            _movedVertices?.UnmarkedWrite();
        }

        /// <summary>Incremented each time new vertex data is written.</summary>
        public int MeshVersion { get; private set; }

        /// <summary>
        /// Incremented only by the writes a FINISHED edit makes: <see cref="ApplyToMesh"/>,
        /// <see cref="ApplyToMeshRaw"/>, <see cref="WritePositionsToMesh"/> and
        /// <see cref="BumpMeshVersion"/>. The per-mouse-move drag write,
        /// <see cref="ApplyToMeshPartial"/>, deliberately does NOT touch it.
        ///
        /// Anything that has to re-derive something expensive from the welded positions keys off
        /// this rather than off <see cref="MeshVersion"/>. MeshVersion moves on every frame of a
        /// drag, and the symmetry maps are read on every frame of a drag as well — by the mirror
        /// appliers in DragCache and by the overlays — so a reader that compared MeshVersion would
        /// re-derive once per frame for the whole drag. That is the trap
        /// Docs/19-symmetry-space-and-open-findings.md finding 4 sits behind: the cheap stamp is
        /// the one that moves when an edit FINISHES, not when it is in progress.
        /// </summary>
        public int CommittedVersion { get; private set; }

        internal void BumpMeshVersion() { MeshVersion++; CommittedVersion++; _movedVertices?.UnmarkedWrite(); }

        /// <summary>
        /// Optional post-apply hook. Invoked at the end of <see cref="ApplyToMesh"/> and
        /// <see cref="ApplyToMeshPartial"/>, after the working positions have been written
        /// to the Unity mesh. Allows an external owner (e.g. mask-preview attenuation in
        /// MeshEditorSession) to overwrite the mesh's vertex buffer without each call site
        /// needing to know about it. The hook receives the mesh that was just written.
        /// </summary>
        public System.Action<Mesh> AfterApplyHook;
        /// <summary>Aggregate output dispatch. True requests bounds recalculation.</summary>
        public System.Action<bool> MeshOutput;
        public System.Func<int, bool> VertexEligibility;
        /// <summary>Hidden faces and vertices (Docs/30), null while nothing is hidden: picking passes through them.</summary>
        public System.Func<int, bool> TriangleHidden, VertexHidden;
        public bool CanSelectVertex(int weldedIndex) =>
            (uint)weldedIndex < (uint)Weld.WeldedCount && (VertexEligibility == null || VertexEligibility(weldedIndex));

        /// <summary>
        /// Expand welded positions to all split copies and push to the Unity Mesh.
        /// Normals are never recalculated — original custom/split normals are preserved.
        /// </summary>
        public void ApplyToMesh(Mesh mesh)
        {
            MeshVersion++;
            CommittedVersion++;
            _movedVertices?.CommitOfMarkedWrites();
            for (int w = 0; w < Weld.WeldedCount; w++)
            {
                Vector3 pos = WeldedPositions[w];
                int[] copies = Weld.WeldedToOriginal[w];
                for (int c = 0; c < copies.Length; c++)
                    Positions[copies[c]] = pos;
            }

            WriteOutput(mesh, true);
            _dirtyMeshWelded?.Clear();
            AfterApplyHook?.Invoke(mesh);
        }

        /// <summary>
        /// <see cref="ApplyToMesh"/> for a brush tick after its stroke's first apply (2.0.87, Docs/35 A;
        /// <see cref="SpeedPaths.ApplyMarkedOnly"/>): the same versions, the same commit of the
        /// moved-vertex log, the same output and hook, but only the vertices marked since the last
        /// apply are expanded, and the scatter turns and compares only those.
        ///
        /// THE SAME RESULT, BIT FOR BIT, when the caller has marked every vertex it wrote since its
        /// stroke's first apply, which was a full <see cref="ApplyToMesh"/>, and nothing else wrote
        /// in between. The full apply leaves every split copy equal to its welded vertex, so the full
        /// expansion would write again what is there everywhere but at the marked vertices. Page 22's
        /// rule ("mark every vertex you write") already holds for every brush that calls this; the
        /// pairing check after a stroke relies on it too. Without a marked scatter (no set), the full apply.
        /// </summary>
        public void ApplyMarkedToMesh(Mesh mesh)
        {
            if (!SpeedPaths.ApplyMarkedOnly || MeshOutputMarked == null)
            {
                ApplyToMesh(mesh);
                return;
            }
            MeshVersion++;
            CommittedVersion++;
            _movedVertices?.CommitOfMarkedWrites();
            if (_dirtyMeshWelded != null)
            {
                foreach (int w in _dirtyMeshWelded)
                {
                    Vector3 pos = WeldedPositions[w];
                    int[] copies = Weld.WeldedToOriginal[w];
                    for (int c = 0; c < copies.Length; c++)
                        Positions[copies[c]] = pos;
                }
            }
            long t0 = Stopwatch.GetTimestamp();
            MeshOutputMarked(_dirtyMeshWelded, true);
            long t1 = Stopwatch.GetTimestamp();
            _dirtyMeshWelded?.Clear();
            AfterApplyHook?.Invoke(mesh);
            MeshEditorCounters.MarkedApplyScatterTicks += t1 - t0;
            MeshEditorCounters.MarkedApplyHookTicks += Stopwatch.GetTimestamp() - t1;
        }

        /// <summary>The scatter of <see cref="ApplyMarkedToMesh"/>: the marked welded vertices (null: none) and whether to recalculate bounds.</summary>
        public System.Action<HashSet<int>, bool> MeshOutputMarked;

        /// <summary>
        /// Same expansion + write as <see cref="ApplyToMesh"/> but without
        /// invoking <see cref="AfterApplyHook"/>. The hook re-bakes display
        /// previews (mixer composite, mask preview) into the mesh's vertex
        /// buffer. Callers: MeshEditSet.RestoreSnapshot (undo, which rebuilds the display
        /// afterwards itself) and MeshEditSet.ApplyWorkingPositions (the multi-mesh write).
        /// </summary>
        public void ApplyToMeshRaw(Mesh mesh)
        {
            MeshVersion++;
            CommittedVersion++;
            _movedVertices?.UnmarkedWrite();   // undo and redo write the welded buffer, then come here
            for (int w = 0; w < Weld.WeldedCount; w++)
            {
                Vector3 pos = WeldedPositions[w];
                int[] copies = Weld.WeldedToOriginal[w];
                for (int c = 0; c < copies.Length; c++)
                    Positions[copies[c]] = pos;
            }

            WriteOutput(mesh, true);
            _dirtyMeshWelded?.Clear();
        }

        /// <summary>
        /// Partial apply: only expand dirty welded→split copies, skip bounds recalculation.
        /// Used during drag for performance. Full ApplyToMesh should be called on mouse-up.
        /// </summary>
        public void ApplyToMeshPartial(Mesh mesh)
        {
            // Deliberately no CommittedVersion bump: this is the per-mouse-move write of a live
            // drag, and a reader that re-derives from the welded positions must not be woken 60
            // times a second. Every drag ends in a full ApplyToMesh, which is where the bump is.
            MeshVersion++;
            if (_dirtyMeshWelded != null && _dirtyMeshWelded.Count > 0)
            {
                foreach (int w in _dirtyMeshWelded)
                {
                    Vector3 pos = WeldedPositions[w];
                    int[] copies = Weld.WeldedToOriginal[w];
                    for (int c = 0; c < copies.Length; c++)
                        Positions[copies[c]] = pos;
                }
                _dirtyMeshWelded.Clear();
            }
            WriteOutput(mesh, false);
            AfterApplyHook?.Invoke(mesh);
        }

        /// <summary>
        /// Push <see cref="Positions"/> to the mesh without re-expanding welded to split.
        /// For callers that have already written the split buffer themselves — re-deriving it
        /// from the welded buffer would only reproduce the values they just wrote.
        /// </summary>
        public void WritePositionsToMesh(Mesh mesh, bool recalculateBounds)
        {
            MeshVersion++;
            CommittedVersion++;
            _movedVertices?.UnmarkedWrite();
            if (mesh != null)
            {
                mesh.SetVertices(Positions);
                if (recalculateBounds) mesh.RecalculateBounds();
            }
            _dirtyMeshWelded?.Clear();
        }

        // welded -> its first split copy, flat. WeldedToOriginal is a jagged array, so the
        // per-vertex deref in a welded gather chases a separate object for every vertex.
        int[] _weldedFirstSplit;

        /// <summary>Flat welded-to-first-split-copy table, built once.</summary>
        public int[] WeldedFirstSplit
        {
            get
            {
                if (_weldedFirstSplit == null || _weldedFirstSplit.Length != Weld.WeldedCount)
                {
                    var table = new int[Weld.WeldedCount];
                    for (int w = 0; w < table.Length; w++)
                    {
                        int[] copies = Weld.WeldedToOriginal[w];
                        table[w] = copies != null && copies.Length > 0 ? copies[0] : 0;
                    }
                    _weldedFirstSplit = table;
                }
                return _weldedFirstSplit;
            }
        }

        void WriteOutput(Mesh mesh, bool recalculateBounds)
        {
            if (MeshOutput != null)
            {
                MeshOutput(recalculateBounds);
                return;
            }
            mesh.SetVertices(Positions);
            if (recalculateBounds) mesh.RecalculateBounds();
        }

        /// <summary>
        /// Get or rebuild the BVH tree for raycasting.
        /// On first call builds from scratch; subsequent dirty calls refit bounds in-place (O(N), zero alloc).
        /// </summary>
        public BVHTree GetBVH()
        {
            if (_bvh == null)
            {
                // First build: expand welded→split into Positions so the base
                // buffer stays canonical for other consumers (normal recompute,
                // export paths). The BVH itself binds to EffectivePositions so
                // a composite override active at first build is respected.
                for (int w = 0; w < Weld.WeldedCount; w++)
                {
                    Vector3 pos = WeldedPositions[w];
                    int[] copies = Weld.WeldedToOriginal[w];
                    for (int c = 0; c < copies.Length; c++)
                        Positions[copies[c]] = pos;
                }
                _bvh = BVHTree.ForPicking(EffectivePositions, Triangles);
                _bvhDirty = false;
            }
            else if (_bvhDirty)
            {
                // Refit against the live effective buffer — covers composite
                // toggles (PositionsOverride ↔ null) without rebuilding the tree.
                if (SpeedPaths.PartialRefit) _bvh.RefitMoved(EffectivePositions);
                else _bvh.Refit(EffectivePositions);
                _bvhDirty = false;
            }
            return _bvh;
        }

        public void MarkBVHDirty()
        {
            _bvhDirty = true;
        }

        /// <summary>
        /// Update LocalToWorld/WorldToLocal from the renderer's current transform.
        /// Keeps the wireframe/vertex overlay aligned with the rendered mesh when
        /// the transform is moved, rotated, or scaled externally.
        /// </summary>
        public void UpdateTransform(Transform transform)
        {
            LocalToWorld = transform.localToWorldMatrix;
            WorldToLocal = transform.worldToLocalMatrix;
        }

        /// <summary>
        /// Update LocalToWorld/WorldToLocal from an explicit matrix.
        /// Used for SkinnedMeshRenderers where the correct transform is
        /// rootBone.localToWorldMatrix * bindposes[rootIdx], not the
        /// renderer's own transform.
        /// </summary>
        public void UpdateTransform(Matrix4x4 matrix)
        {
            LocalToWorld = matrix;
            WorldToLocal = matrix.inverse;
        }
    }

    // ────────────────────────────────────────────────────────────────────
    // BVH Tree for mesh raycasting (adapted from GeometricCorrespondence)
    // ────────────────────────────────────────────────────────────────────


}
