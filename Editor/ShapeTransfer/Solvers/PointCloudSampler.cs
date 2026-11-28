#if UNITY_EDITOR
using BaviGeometry.Common;
using UnityEngine;
using System.Threading.Tasks;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// Density-equalized subsampling for point clouds.
    /// Used to balance source/target vertex density before the heat solver
    /// so the KNN graph is not dominated by the denser mesh.
    /// </summary>
    public static class PointCloudSampler
    {
        /// <summary>
        /// Precomputed inverse-distance-weighted interpolation map from subsampled to full vertex set.
        /// </summary>
        public class IDWMap
        {
            /// <summary>Per-vertex: indices into the subsampled array (length = fullCount × K).</summary>
            public int[][] NeighborIndices;
            /// <summary>Per-vertex: normalized weights for each neighbor (length = fullCount × K).</summary>
            public float[][] NeighborWeights;
            /// <summary>Number of vertices in the full (non-subsampled) set.</summary>
            public int FullCount;
            /// <summary>Number of neighbors per vertex.</summary>
            public int K;
        }

        /// <summary>
        /// Greedy farthest-point sampling. Selects <paramref name="targetCount"/> representative
        /// points from <paramref name="positions"/> that are maximally spread out.
        /// O(n × targetCount) — fast enough for typical avatar meshes (up to ~30K welded verts).
        /// </summary>
        public static void FarthestPointSample(
            Vector3[] positions, int targetCount,
            out int[] selectedIndices, out Vector3[] sampledPositions)
        {
            int n = positions.Length;
            if (targetCount >= n)
            {
                // No subsampling needed
                selectedIndices = new int[n];
                sampledPositions = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    selectedIndices[i] = i;
                    sampledPositions[i] = positions[i];
                }
                return;
            }

            selectedIndices = new int[targetCount];
            sampledPositions = new Vector3[targetCount];

            // minDist[i] = distance from point i to the nearest already-selected point
            var minDist = new float[n];
            for (int i = 0; i < n; i++)
                minDist[i] = float.MaxValue;

            // Seed: pick point 0
            int current = 0;
            for (int s = 0; s < targetCount; s++)
            {
                selectedIndices[s] = current;
                sampledPositions[s] = positions[current];

                // Update min distances from the newly added point
                Vector3 cp = positions[current];

                // Parallel update + local argmax per chunk
                int chunkSize = Mathf.Max(4096, n / System.Environment.ProcessorCount);
                int chunkCount = (n + chunkSize - 1) / chunkSize;
                var chunkBest = new (float dist, int idx)[chunkCount];

                Parallel.For(0, chunkCount, c =>
                {
                    int start = c * chunkSize;
                    int end = Mathf.Min(start + chunkSize, n);
                    float localBestDist = -1f;
                    int localBestIdx = start;
                    float cpx = cp.x, cpy = cp.y, cpz = cp.z;

                    for (int i = start; i < end; i++)
                    {
                        float dx = positions[i].x - cpx;
                        float dy = positions[i].y - cpy;
                        float dz = positions[i].z - cpz;
                        float distSq = dx * dx + dy * dy + dz * dz;

                        if (distSq < minDist[i])
                            minDist[i] = distSq;

                        if (minDist[i] > localBestDist)
                        {
                            localBestDist = minDist[i];
                            localBestIdx = i;
                        }
                    }
                    chunkBest[c] = (localBestDist, localBestIdx);
                });

                float farthestDist = -1f;
                int farthestIdx = 0;
                for (int c = 0; c < chunkCount; c++)
                {
                    if (chunkBest[c].dist > farthestDist)
                    {
                        farthestDist = chunkBest[c].dist;
                        farthestIdx = chunkBest[c].idx;
                    }
                }

                current = farthestIdx;
            }
        }

        /// <summary>
        /// Precompute inverse-distance-weighted interpolation weights from the subsampled
        /// point set back to the full point set. For each full vertex, finds the K nearest
        /// subsampled points and computes normalized IDW weights.
        /// </summary>
        public static IDWMap ComputeIDWWeights(Vector3[] fullPositions, Vector3[] sampledPositions, int k = 4)
        {
            int fullCount = fullPositions.Length;
            int subCount = sampledPositions.Length;
            k = Mathf.Min(k, subCount);

            var map = new IDWMap
            {
                NeighborIndices = new int[fullCount][],
                NeighborWeights = new float[fullCount][],
                FullCount = fullCount,
                K = k
            };

            // For each full vertex, brute-force find K nearest subsampled points.
            // With typical sub counts of 1-5K this is fast enough (future: native KD-tree).
            Parallel.For(0, fullCount, fi =>
            {
                var indices = new int[k];
                var distsSq = new float[k];
                for (int j = 0; j < k; j++)
                {
                    indices[j] = -1;
                    distsSq[j] = float.MaxValue;
                }

                Vector3 fp = fullPositions[fi];

                for (int si = 0; si < subCount; si++)
                {
                    float dx = fp.x - sampledPositions[si].x;
                    float dy = fp.y - sampledPositions[si].y;
                    float dz = fp.z - sampledPositions[si].z;
                    float dSq = dx * dx + dy * dy + dz * dz;

                    // Insert into sorted top-K if closer than worst
                    if (dSq < distsSq[k - 1])
                    {
                        distsSq[k - 1] = dSq;
                        indices[k - 1] = si;

                        // Bubble up to maintain sorted order
                        for (int b = k - 1; b > 0; b--)
                        {
                            if (distsSq[b] < distsSq[b - 1])
                            {
                                (distsSq[b], distsSq[b - 1]) = (distsSq[b - 1], distsSq[b]);
                                (indices[b], indices[b - 1]) = (indices[b - 1], indices[b]);
                            }
                            else break;
                        }
                    }
                }

                // Compute IDW weights: w_i = 1/d_i, normalized
                var weights = new float[k];
                float weightSum = 0f;
                bool hasExact = false;

                for (int j = 0; j < k; j++)
                {
                    if (distsSq[j] < 1e-12f)
                    {
                        // Coincident point — give it all the weight
                        for (int jj = 0; jj < k; jj++) weights[jj] = 0f;
                        weights[j] = 1f;
                        weightSum = 1f;
                        hasExact = true;
                        break;
                    }
                    weights[j] = 1f / Mathf.Sqrt(distsSq[j]);
                    weightSum += weights[j];
                }

                if (!hasExact && weightSum > 0f)
                {
                    for (int j = 0; j < k; j++)
                        weights[j] /= weightSum;
                }

                map.NeighborIndices[fi] = indices;
                map.NeighborWeights[fi] = weights;
            });

            return map;
        }

        /// <summary>
        /// Apply IDW interpolation to scatter subsampled displacement results back to the full vertex set.
        /// </summary>
        public static Vector3[] ApplyIDW(Vector3[] subResult, IDWMap map)
        {
            var full = new Vector3[map.FullCount];
            for (int fi = 0; fi < map.FullCount; fi++)
            {
                var indices = map.NeighborIndices[fi];
                var weights = map.NeighborWeights[fi];
                Vector3 sum = Vector3.zero;
                for (int j = 0; j < map.K; j++)
                {
                    if (indices[j] >= 0)
                        sum += weights[j] * subResult[indices[j]];
                }
                full[fi] = sum;
            }
            return full;
        }
    }
}
#endif
