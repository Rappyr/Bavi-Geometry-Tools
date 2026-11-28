using System;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE TRIANGLES OF ONE SOURCE MESH, as the planner (<see cref="TopologyPlanner"/>) reads them:
    /// pure arrays, so a plan can be built and tested without a <see cref="Mesh"/>.
    ///
    /// | Member | Holds |
    /// |---|---|
    /// | <see cref="VertexCount"/> | The mesh's split vertices |
    /// | <see cref="Triangles"/> | 3T vertex indices in <c>mesh.triangles</c> order: every submesh's triangles, submesh by submesh, base vertex applied |
    /// | <see cref="SubmeshTriangleStart"/> | S + 1 entries: slot s owns triangles <c>SubmeshTriangleStart[s]</c> up to <c>SubmeshTriangleStart[s + 1]</c> |
    ///
    /// Triangle ids are the session's: the order <see cref="PolygonData"/> and
    /// <see cref="SurfaceTopology"/> use, so a face selection maps onto them directly.
    /// </summary>
    public sealed class TopologyInput
    {
        public int VertexCount { get; }
        public int[] Triangles { get; }
        public int[] SubmeshTriangleStart { get; }

        public int TriangleCount => Triangles.Length / 3;
        public int SubmeshCount => SubmeshTriangleStart.Length - 1;

        public TopologyInput(int vertexCount, int[] triangles, int[] submeshTriangleStart)
        {
            Triangles = triangles ?? throw new ArgumentNullException(nameof(triangles));
            SubmeshTriangleStart = submeshTriangleStart ?? throw new ArgumentNullException(nameof(submeshTriangleStart));
            VertexCount = vertexCount;
            if (vertexCount < 0) throw new ArgumentException("A negative vertex count.", nameof(vertexCount));
            if (triangles.Length % 3 != 0) throw new ArgumentException($"{triangles.Length} corners is not a whole number of triangles.", nameof(triangles));
            if (submeshTriangleStart.Length < 2) throw new ArgumentException("A mesh has at least one submesh.", nameof(submeshTriangleStart));
            if (submeshTriangleStart[0] != 0 || submeshTriangleStart[submeshTriangleStart.Length - 1] != triangles.Length / 3)
                throw new ArgumentException("The submesh ranges do not cover the triangles.", nameof(submeshTriangleStart));
            for (int s = 1; s < submeshTriangleStart.Length; s++)
                if (submeshTriangleStart[s] < submeshTriangleStart[s - 1]) throw new ArgumentException($"Submesh {s - 1} ends before it starts.", nameof(submeshTriangleStart));
            for (int c = 0; c < triangles.Length; c++)
                if ((uint)triangles[c] >= (uint)vertexCount) throw new ArgumentException($"Corner {c} names vertex {triangles[c]} of {vertexCount}.", nameof(triangles));
        }

        /// <summary>
        /// The triangles of a readable <paramref name="mesh"/>. Throws when a submesh is not made of
        /// triangles: a topology operation never meets lines or points (the Mesh Editor refuses them
        /// at entry).
        /// </summary>
        public static TopologyInput FromMesh(Mesh mesh)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            int submeshes = mesh.subMeshCount;
            var start = new int[submeshes + 1];
            for (int s = 0; s < submeshes; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles)
                    throw new ArgumentException($"\"{mesh.name}\" submesh {s} is {mesh.GetTopology(s)}, not triangles.", nameof(mesh));
                start[s + 1] = start[s] + (int)(mesh.GetIndexCount(s) / 3);
            }
            var triangles = new int[3 * start[submeshes]];
            for (int s = 0; s < submeshes; s++)
            {
                int[] run = mesh.GetTriangles(s);
                Array.Copy(run, 0, triangles, 3 * start[s], run.Length);
            }
            return new TopologyInput(mesh.vertexCount, triangles, start);
        }
    }
}
