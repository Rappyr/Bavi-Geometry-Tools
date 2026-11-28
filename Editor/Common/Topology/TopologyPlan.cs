using System;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ONE OUTPUT MESH OF A TOPOLOGY OPERATION, as gather maps (Docs/24, rule 4): where each of its
    /// split vertices, triangles and submeshes comes from. Delete, Split Faces, Separate, Copy
    /// Selection, By Material and By Loose Parts make plans over one source mesh
    /// (<see cref="TopologyPlanner"/>); Join will make one over several. <see cref="TopologyRemap.Apply(UnityEngine.Mesh, TopologyPlan)"/>
    /// builds the mesh, and <see cref="TopologyGather"/> carries what rides with it.
    ///
    /// | Array | Size | Holds |
    /// |---|---|---|
    /// | <see cref="VertexSource"/> | V | The source split vertex of each output split vertex. Split Faces repeats an entry: the copy of a rim vertex |
    /// | <see cref="VertexSourceMesh"/> | V, or null | Which source mesh each vertex comes from; null when there is one source |
    /// | <see cref="Triangles"/> | 3T | The output triangles as output vertex indices, in the output's <c>mesh.triangles</c> order |
    /// | <see cref="TriangleSource"/> | T | The source triangle (in its mesh's <c>mesh.triangles</c> order) of each output triangle. Corner k of the output triangle is corner k of the source triangle |
    /// | <see cref="TriangleSourceMesh"/> | T, or null | Which source mesh each triangle comes from |
    /// | <see cref="TriangleSubmesh"/> | T | The output submesh of each triangle; never decreases, because a mesh's triangles run submesh by submesh |
    /// | <see cref="SubmeshSourceSlot"/> | S | The source slot (submesh) each output submesh came from |
    /// | <see cref="SubmeshSourceMesh"/> | S, or null | Which source mesh that slot belongs to |
    /// | <see cref="SplitPiece"/> | T, or null | Split Faces only: the triangles that took the copies. The weld and polygon gathers divide the rim between them and the rest |
    ///
    /// The source counts (<see cref="SourceVertexCounts"/>, <see cref="SourceTriangleCounts"/>,
    /// <see cref="SourceSubmeshCounts"/>) are kept so every gather and <see cref="TopologyRemap"/> can
    /// refuse a source of another size, instead of dropping or padding data in silence.
    ///
    /// <see cref="KeepsLooseElements"/> says whether this output keeps what no triangle owns in its
    /// sources: the planner puts the loose vertices in, and the polygon gather keeps the polygons
    /// Unity dropped every triangle of. True for the output that continues its source (Delete,
    /// Split Faces, the parent of a Separate); false for a new piece or a copy.
    ///
    /// Immutable once built: the arrays are not copied, so the builder hands them over. The
    /// constructor checks every rule above and throws on the first one broken.
    /// </summary>
    public sealed class TopologyPlan
    {
        /// <summary>The largest vertex count a 16-bit index buffer takes here. Index 0xFFFF is left out: Unity says it "might not be usable".</summary>
        public const int MaxUInt16Vertices = 65535;

        public int[] VertexSource { get; }
        public int[] VertexSourceMesh { get; }
        public int[] Triangles { get; }
        public int[] TriangleSource { get; }
        public int[] TriangleSourceMesh { get; }
        public int[] TriangleSubmesh { get; }
        public int[] SubmeshSourceSlot { get; }
        public int[] SubmeshSourceMesh { get; }
        public bool[] SplitPiece { get; }
        public bool KeepsLooseElements { get; }

        public int[] SourceVertexCounts { get; }
        public int[] SourceTriangleCounts { get; }
        public int[] SourceSubmeshCounts { get; }

        public int VertexCount => VertexSource.Length;
        public int TriangleCount => TriangleSource.Length;
        public int SubmeshCount => SubmeshSourceSlot.Length;
        public int SourceCount => SourceVertexCounts.Length;

        /// <summary>True when the output has more vertices than a 16-bit index buffer takes.</summary>
        public bool NeedsUInt32Indices => VertexCount > MaxUInt16Vertices;

        readonly int[] _submeshTriangleStart;

        /// <summary>Output submesh <paramref name="submesh"/>'s triangles are <c>SubmeshTriangleStart(s)</c> up to <c>SubmeshTriangleStart(s + 1)</c>.</summary>
        public int SubmeshTriangleStart(int submesh) => _submeshTriangleStart[submesh];

        public int SubmeshTriangleCount(int submesh) => _submeshTriangleStart[submesh + 1] - _submeshTriangleStart[submesh];

        public int SourceMeshOfVertex(int vertex) => VertexSourceMesh?[vertex] ?? 0;
        public int SourceMeshOfTriangle(int triangle) => TriangleSourceMesh?[triangle] ?? 0;
        public int SourceMeshOfSubmesh(int submesh) => SubmeshSourceMesh?[submesh] ?? 0;

        /// <summary>How many output vertices repeat a source vertex already in this output (Split Faces' copies).</summary>
        public int RepeatedVertexCount { get; }

        public TopologyPlan(
            int[] sourceVertexCounts, int[] sourceTriangleCounts, int[] sourceSubmeshCounts,
            int[] vertexSource, int[] vertexSourceMesh,
            int[] triangles, int[] triangleSource, int[] triangleSourceMesh, int[] triangleSubmesh,
            int[] submeshSourceSlot, int[] submeshSourceMesh,
            bool[] splitPiece, bool keepsLooseElements)
        {
            SourceVertexCounts = sourceVertexCounts ?? throw new ArgumentNullException(nameof(sourceVertexCounts));
            SourceTriangleCounts = sourceTriangleCounts ?? throw new ArgumentNullException(nameof(sourceTriangleCounts));
            SourceSubmeshCounts = sourceSubmeshCounts ?? throw new ArgumentNullException(nameof(sourceSubmeshCounts));
            VertexSource = vertexSource ?? throw new ArgumentNullException(nameof(vertexSource));
            Triangles = triangles ?? throw new ArgumentNullException(nameof(triangles));
            TriangleSource = triangleSource ?? throw new ArgumentNullException(nameof(triangleSource));
            TriangleSubmesh = triangleSubmesh ?? throw new ArgumentNullException(nameof(triangleSubmesh));
            SubmeshSourceSlot = submeshSourceSlot ?? throw new ArgumentNullException(nameof(submeshSourceSlot));
            VertexSourceMesh = vertexSourceMesh;
            TriangleSourceMesh = triangleSourceMesh;
            SubmeshSourceMesh = submeshSourceMesh;
            SplitPiece = splitPiece;
            KeepsLooseElements = keepsLooseElements;

            int sources = sourceVertexCounts.Length;
            if (sources < 1) throw new ArgumentException("A plan needs at least one source mesh.", nameof(sourceVertexCounts));
            if (sourceTriangleCounts.Length != sources || sourceSubmeshCounts.Length != sources)
                throw new ArgumentException("One vertex, triangle and submesh count per source mesh.", nameof(sourceTriangleCounts));
            if (sources > 1 && (vertexSourceMesh == null || triangleSourceMesh == null || submeshSourceMesh == null))
                throw new ArgumentException("A plan over several source meshes names the source mesh of every vertex, triangle and submesh.");

            int vertices = vertexSource.Length, triangleCount = triangleSource.Length, submeshes = submeshSourceSlot.Length;
            Check(vertexSourceMesh, vertices, sources, nameof(vertexSourceMesh));
            Check(triangleSourceMesh, triangleCount, sources, nameof(triangleSourceMesh));
            Check(submeshSourceMesh, submeshes, sources, nameof(submeshSourceMesh));
            if (triangles.Length != 3 * triangleCount) throw new ArgumentException($"{triangles.Length} corners for {triangleCount} triangles.", nameof(triangles));
            if (triangleSubmesh.Length != triangleCount) throw new ArgumentException($"{triangleSubmesh.Length} submesh entries for {triangleCount} triangles.", nameof(triangleSubmesh));
            if (splitPiece != null && splitPiece.Length != triangleCount) throw new ArgumentException($"{splitPiece.Length} piece entries for {triangleCount} triangles.", nameof(splitPiece));

            // Every vertex names a source vertex; repeats are counted (only Split Faces makes them).
            var seen = new bool[sources][];
            for (int m = 0; m < sources; m++) seen[m] = new bool[sourceVertexCounts[m]];
            int repeated = 0;
            for (int i = 0; i < vertices; i++)
            {
                int m = vertexSourceMesh?[i] ?? 0, v = vertexSource[i];
                if ((uint)v >= (uint)sourceVertexCounts[m]) throw new ArgumentException($"Output vertex {i} names vertex {v} of source {m}, which has {sourceVertexCounts[m]}.", nameof(vertexSource));
                if (seen[m][v]) repeated++;
                else seen[m][v] = true;
            }
            RepeatedVertexCount = repeated;

            for (int c = 0; c < triangles.Length; c++)
                if ((uint)triangles[c] >= (uint)vertices) throw new ArgumentException($"Corner {c} names vertex {triangles[c]} of {vertices}.", nameof(triangles));

            for (int s = 0; s < submeshes; s++)
            {
                int m = submeshSourceMesh?[s] ?? 0, slot = submeshSourceSlot[s];
                if ((uint)slot >= (uint)sourceSubmeshCounts[m]) throw new ArgumentException($"Output submesh {s} names slot {slot} of source {m}, which has {sourceSubmeshCounts[m]}.", nameof(submeshSourceSlot));
            }

            _submeshTriangleStart = new int[submeshes + 1];
            int previous = 0;
            for (int t = 0; t < triangleCount; t++)
            {
                int m = triangleSourceMesh?[t] ?? 0, source = triangleSource[t], s = triangleSubmesh[t];
                if ((uint)source >= (uint)sourceTriangleCounts[m]) throw new ArgumentException($"Output triangle {t} names triangle {source} of source {m}, which has {sourceTriangleCounts[m]}.", nameof(triangleSource));
                if ((uint)s >= (uint)submeshes) throw new ArgumentException($"Output triangle {t} names submesh {s} of {submeshes}.", nameof(triangleSubmesh));
                if (s < previous) throw new ArgumentException($"Output triangle {t} is in submesh {s} after submesh {previous}: a mesh's triangles run submesh by submesh.", nameof(triangleSubmesh));
                previous = s;
                _submeshTriangleStart[s + 1]++;
            }
            for (int s = 0; s < submeshes; s++) _submeshTriangleStart[s + 1] += _submeshTriangleStart[s];
        }

        static void Check(int[] sourceMesh, int length, int sources, string name)
        {
            if (sourceMesh == null) return;
            if (sourceMesh.Length != length) throw new ArgumentException($"{sourceMesh.Length} source mesh entries for {length} elements.", name);
            foreach (int m in sourceMesh)
                if ((uint)m >= (uint)sources) throw new ArgumentException($"Source mesh {m} of {sources}.", name);
        }
    }
}
