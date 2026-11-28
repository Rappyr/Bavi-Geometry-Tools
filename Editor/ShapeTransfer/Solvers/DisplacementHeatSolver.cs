using BaviGeometry.Common;
using BaviGeometry.Native;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// Settings controlling the heat-based displacement inpainting.
    /// </summary>
    public class HeatInpaintingSettings
    {
        public int NNeighbors = 30;
        public double TCoef = 1.0;
        public bool HandleIslands = true;
        public float IslandCoverageThreshold = 0.1f;
        public int FallbackSmoothIterations = 30;
    }

    /// <summary>
    /// Fills unmatched vertex displacements using geometry-central's
    /// PointCloudHeatSolver via <see cref="PointCloudHeat.ExtendScalars"/>.
    /// Replaces the old biharmonic/Eigen solver with heat diffusion on a point cloud.
    /// </summary>
    public static class DisplacementHeatSolver
    {
        /// <summary>
        /// Run heat-based inpainting to fill displacements for unmatched vertices.
        /// </summary>
        public static Vector3[] Solve(
            Vector3[] targetVertices,
            int[] targetTriangles,
            CorrespondenceResult correspondence,
            HeatInpaintingSettings settings)
        {
            int n = targetVertices.Length;
            var fullDisplacements = new Vector3[n];

            // Write matched displacements
            for (int i = 0; i < correspondence.MatchedCount; i++)
            {
                int idx = correspondence.MatchedTargetIndices[i];
                fullDisplacements[idx] = correspondence.MatchedDisplacements[i];
            }

            if (correspondence.UnmatchedCount == 0)
                return fullDisplacements;

            // Island handling
            List<MeshIsland> islands = null;
            if (settings.HandleIslands)
            {
                islands = IslandDetection.DetectIslands(
                    targetTriangles, n, correspondence.IsMatched);
            }

            // Build constraint mask and inject virtual constraints for disconnected islands
            var isConstraint = new bool[n];
            for (int i = 0; i < n; i++)
                isConstraint[i] = correspondence.IsMatched[i];

            var adjacency = new MeshAdjacency(targetTriangles, n);
            DisplacementSmoother.InjectVirtualConstraints(
                fullDisplacements, isConstraint, adjacency, targetVertices);

            // Collect constrained vertex data
            var constraintIndices = new List<int>();
            for (int i = 0; i < n; i++)
                if (isConstraint[i]) constraintIndices.Add(i);

            if (constraintIndices.Count == 0)
                return fullDisplacements;

            // Try heat solver
            bool heatSolved = false;
            try
            {
                heatSolved = SolveHeat(
                    targetVertices, fullDisplacements, isConstraint,
                    constraintIndices, n, settings);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Shape Transfer] Heat solver failed: {e.Message}");
            }

            if (!heatSolved)
            {
                BaviLog.Detail("[Shape Transfer] Using iterative fallback solver.");
                DisplacementSmoother.SolveFallback(
                    fullDisplacements, isConstraint, adjacency,
                    settings.FallbackSmoothIterations);
            }

            // Handle remaining poorly-matched islands
            if (islands != null)
            {
                IslandDetection.ApplyNearestDisplacementToIslands(
                    islands, targetVertices, fullDisplacements,
                    correspondence.IsMatched, settings.IslandCoverageThreshold);
            }

            return fullDisplacements;
        }

        private static bool SolveHeat(
            Vector3[] vertices,
            Vector3[] displacements,
            bool[] isConstraint,
            List<int> constraintIndices,
            int n,
            HeatInpaintingSettings settings)
        {
            int nConstraints = constraintIndices.Count;
            var srcIndices = constraintIndices.ToArray();

            // Pack 3 channels (x, y, z) into flat array
            var srcValues = new double[nConstraints * 3];
            for (int i = 0; i < nConstraints; i++)
            {
                int vi = srcIndices[i];
                srcValues[i * 3 + 0] = displacements[vi].x;
                srcValues[i * 3 + 1] = displacements[vi].y;
                srcValues[i * 3 + 2] = displacements[vi].z;
            }

            double[] result = PointCloudHeat.ExtendScalars(
                vertices, srcIndices, srcValues, 3,
                settings.NNeighbors, settings.TCoef);

            if (result == null || result.Length != n * 3)
                return false;

            // Write extended values only for unconstrained vertices
            // Output is column-major: result[channel * n + vertexIndex]
            for (int i = 0; i < n; i++)
            {
                if (!isConstraint[i])
                {
                    displacements[i] = new Vector3(
                        (float)result[0 * n + i],
                        (float)result[1 * n + i],
                        (float)result[2 * n + i]);
                }
            }

            return true;
        }
    }
}
