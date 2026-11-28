using System;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// "ARE THESE THE SAME TRIANGLES?" as one 64-bit number. A polygon record stores the hash of
    /// the triangles it was made for; a mesh whose hash differs gets no polygons from it
    /// (Docs/25, the identity check). Positions, normals, UVs, weights and shapes are left out,
    /// so a sculpted, shape or weight version keeps its record.
    ///
    /// V1 is FNV-1a 64 (<see cref="Fnv1a64"/>) over the little-endian bytes of this int sequence:
    ///
    /// | Order | Values | Why |
    /// |---|---|---|
    /// | 1 | 1, the hash's own version | A later version can never collide with this one by layout |
    /// | 2 | <c>vertexCount</c>, <c>subMeshCount</c> | |
    /// | 3 | For each submesh in order: <c>(int)GetTopology(s)</c>, <c>GetIndexCount(s)</c> | Moving triangles between submeshes renumbers them (material slots will) |
    /// | 4 | Every index of <c>mesh.triangles</c>, in its order | The session numbers triangles in this order, and the record is indexed by it |
    ///
    /// | Kept | Effect |
    /// |---|---|
    /// | Corner order | A triangle with rotated corners is another layout for the record's per-corner data, so the hash changes |
    /// | Absolute indices | 16- and 32-bit index buffers, and a submesh stored with <c>baseVertex</c>, hash alike: <c>mesh.triangles</c> applies the base |
    ///
    /// This is the TRIANGLE identity. It is not the right key for data kept per split vertex
    /// (vertex groups): a delete that keeps every vertex, or a material-slot move, changes it.
    ///
    /// The value is stored in users' files: never change V1. A different rule is a V2 beside it.
    /// </summary>
    public static class MeshTopologyHash
    {
        /// <summary>The hash of <paramref name="mesh"/>'s triangles as V1 defines it.</summary>
        public static ulong V1(Mesh mesh)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            return V1(mesh, mesh.triangles);
        }

        /// <summary>As <see cref="V1(Mesh)"/>, with <c>mesh.triangles</c> already in hand (it allocates).</summary>
        internal static ulong V1(Mesh mesh, int[] triangles)
        {
            int subMeshes = mesh.subMeshCount;
            var topologies = new int[subMeshes];
            var indexCounts = new int[subMeshes];
            for (int s = 0; s < subMeshes; s++)
            {
                topologies[s] = (int)mesh.GetTopology(s);
                indexCounts[s] = unchecked((int)mesh.GetIndexCount(s));
            }
            return V1(mesh.vertexCount, subMeshes, topologies, indexCounts, triangles);
        }

        /// <summary>
        /// V1 from its parts, for callers that hold the arrays rather than a mesh.
        /// <paramref name="triangles"/> is every submesh's indices with its base vertex added,
        /// concatenated in submesh order (what <c>mesh.triangles</c> returns).
        /// </summary>
        public static ulong V1(int vertexCount, int subMeshCount, int[] topologies, int[] indexCounts, int[] triangles)
        {
            if (topologies == null) throw new ArgumentNullException(nameof(topologies));
            if (indexCounts == null) throw new ArgumentNullException(nameof(indexCounts));
            if (triangles == null) throw new ArgumentNullException(nameof(triangles));
            if (topologies.Length != subMeshCount || indexCounts.Length != subMeshCount)
                throw new ArgumentException($"{subMeshCount} submeshes, but {topologies.Length} topologies and {indexCounts.Length} index counts.");

            ulong hash = Fnv1a64.Offset;
            hash = Fnv1a64.AddInt32(hash, 1);
            hash = Fnv1a64.AddInt32(hash, vertexCount);
            hash = Fnv1a64.AddInt32(hash, subMeshCount);
            for (int s = 0; s < subMeshCount; s++)
            {
                hash = Fnv1a64.AddInt32(hash, topologies[s]);
                hash = Fnv1a64.AddInt32(hash, indexCounts[s]);
            }
            for (int i = 0; i < triangles.Length; i++) hash = Fnv1a64.AddInt32(hash, triangles[i]);
            return hash;
        }
    }
}
