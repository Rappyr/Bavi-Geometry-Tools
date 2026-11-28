using BaviGeometry.Common;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// Identifies vertices that should be treated as "free" for inpainting/smoothing
    /// based on the spatial mapping quality.
    /// </summary>
    public static class MatchCleanup
    {
        public static bool[] ComputeConstraintMask(
            SpatialMapping mapping,
            MeshAdjacency adjacency)
        {
            int n = mapping.TargetVertexCount;
            var isConstraint = new bool[n];
            for (int i = 0; i < n; i++)
                isConstraint[i] = mapping.IsMatched[i];

            return isConstraint;
        }

        /// <summary>
        /// Post-displacement coherence filter. Marks constrained vertices as free
        /// when their displacement direction diverges significantly from their
        /// constrained 1-ring neighbors.
        /// </summary>
        public static int ApplyCoherenceFilter(
            Vector3[] displacements,
            bool[] isConstraint,
            MeshAdjacency adjacency,
            float maxAngleDeg = 60f)
        {
            int n = isConstraint.Length;
            float cosThreshold = Mathf.Cos(maxAngleDeg * Mathf.Deg2Rad);
            var toFree = new bool[n];
            int freedCount = 0;

            for (int i = 0; i < n; i++)
            {
                if (!isConstraint[i]) continue;

                Vector3 disp = displacements[i];
                if (disp.sqrMagnitude < 1e-14f) continue;

                int[] neighbors = adjacency.Neighbors[i];
                Vector3 neighborAvg = Vector3.zero;
                int constNeighborCount = 0;

                for (int j = 0; j < neighbors.Length; j++)
                {
                    int nb = neighbors[j];
                    if (!isConstraint[nb]) continue;
                    Vector3 nbDisp = displacements[nb];
                    if (nbDisp.sqrMagnitude < 1e-14f) continue;
                    neighborAvg += nbDisp;
                    constNeighborCount++;
                }

                if (constNeighborCount < 2) continue;

                neighborAvg /= constNeighborCount;
                if (neighborAvg.sqrMagnitude < 1e-14f) continue;

                float dot = Vector3.Dot(disp.normalized, neighborAvg.normalized);
                if (dot < cosThreshold)
                    toFree[i] = true;
            }

            for (int i = 0; i < n; i++)
            {
                if (toFree[i])
                {
                    isConstraint[i] = false;
                    displacements[i] = Vector3.zero;
                    freedCount++;
                }
            }

            return freedCount;
        }
    }
}
