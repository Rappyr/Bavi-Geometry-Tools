using BaviGeometry.Common;
using BaviGeometry.ShapeTransfer;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.Common
{

    /// <summary>
    /// Finds geometric correspondence between source and target meshes using
    /// a BVH tree for closest-surface-point queries, then interpolates blendshape
    /// displacements via barycentric coordinates on the source triangle.
    /// </summary>
    public static class GeometricCorrespondence
    {
        public static SpatialMapping ComputeSpatialMapping(
            TransferMeshData source,
            TransferMeshData target)
        {
            var bvh = new BVHTree(source.Vertices, source.Triangles);
            return ComputeSpatialMapping(source, target, bvh);
        }

        public static SpatialMapping ComputeSpatialMapping(
            TransferMeshData source,
            TransferMeshData target,
            BVHTree bvh)
        {
            int targetVertCount = target.VertexCount;

            var isMatched = new bool[targetVertCount];
            var triIndices = new int[targetVertCount];
            var baryCoords = new Vector3[targetVertCount];
            var distances = new float[targetVertCount];

            Parallel.For(0, targetVertCount, i =>
            {
                Vector3 targetPos = target.Vertices[i];
                Vector3 targetNormal = target.Normals[i];

                var hit = bvh.FindClosest(targetPos);
                if (!hit.Valid)
                    return;

                isMatched[i] = true;
                triIndices[i] = hit.TriangleIndex;
                baryCoords[i] = hit.Barycentric;
                distances[i] = hit.Distance;
            });

            var matchedIndices = new List<int>(targetVertCount);
            var matchedTris = new List<int>(targetVertCount);
            var matchedBarys = new List<Vector3>(targetVertCount);
            var matchedDists = new List<float>(targetVertCount);

            for (int i = 0; i < targetVertCount; i++)
            {
                if (isMatched[i])
                {
                    matchedIndices.Add(i);
                    matchedTris.Add(triIndices[i]);
                    matchedBarys.Add(baryCoords[i]);
                    matchedDists.Add(distances[i]);
                }
            }

            return new SpatialMapping
            {
                TargetVertexCount = targetVertCount,
                IsMatched = isMatched,
                MatchedTargetIndices = matchedIndices.ToArray(),
                SourceTriangleIndices = matchedTris.ToArray(),
                BarycentricCoords = matchedBarys.ToArray(),
                Distances = matchedDists.ToArray(),
                MatchedCount = matchedIndices.Count,
                UnmatchedCount = targetVertCount - matchedIndices.Count
            };
        }

        public static CorrespondenceResult InterpolateDisplacements(
            SpatialMapping mapping,
            Vector3[] sourceDisplacements,
            int[] sourceTriangles)
        {
            int matchedCount = mapping.MatchedCount;
            var displacements = new Vector3[matchedCount];

            for (int i = 0; i < matchedCount; i++)
            {
                int triIdx = mapping.SourceTriangleIndices[i];
                Vector3 bary = mapping.BarycentricCoords[i];

                int i0 = sourceTriangles[triIdx * 3];
                int i1 = sourceTriangles[triIdx * 3 + 1];
                int i2 = sourceTriangles[triIdx * 3 + 2];

                displacements[i] = sourceDisplacements[i0] * bary.x
                                 + sourceDisplacements[i1] * bary.y
                                 + sourceDisplacements[i2] * bary.z;
            }

            return new CorrespondenceResult
            {
                MatchedTargetIndices = mapping.MatchedTargetIndices,
                MatchedDisplacements = displacements,
                MatchedDistances = mapping.Distances,
                IsMatched = mapping.IsMatched,
                MatchedCount = matchedCount,
                UnmatchedCount = mapping.UnmatchedCount
            };
        }

        public static CorrespondenceResult FindCorrespondence(
            TransferMeshData source,
            TransferMeshData target,
            Vector3[] sourceDisplacements,
            BVHTree bvh)
        {
            var mapping = ComputeSpatialMapping(source, target, bvh);
            return InterpolateDisplacements(mapping, sourceDisplacements, source.Triangles);
        }

        private static Vector3 InterpolateNormal(
            Vector3[] normals, int[] tris, int triIdx, Vector3 bary)
        {
            int i0 = tris[triIdx * 3];
            int i1 = tris[triIdx * 3 + 1];
            int i2 = tris[triIdx * 3 + 2];
            return (normals[i0] * bary.x + normals[i1] * bary.y + normals[i2] * bary.z).normalized;
        }
    }

    // ── BVH Tree ──

}
