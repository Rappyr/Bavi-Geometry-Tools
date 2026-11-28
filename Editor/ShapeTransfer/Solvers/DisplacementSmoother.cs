using BaviGeometry.Common;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// IEqualityComparer for long keys to avoid Mono's degenerate long.GetHashCode().
    /// </summary>

    /// <summary>
    /// Precomputed mesh adjacency — used for constraint mask computation and
    /// as the iterative fallback. Built once per target mesh, reused across all blendshapes.
    /// </summary>

    /// <summary>
    /// Utility methods for smoothing and post-processing displacement fields.
    /// The primary inpainting is handled externally by DisplacementHeatSolver;
    /// this class provides fallback solving, spatial smoothing, weld sync,
    /// mirror symmetry, and displacement scaling.
    /// </summary>
    public static class DisplacementSmoother
    {
        /// <summary>
        /// Compute, in parallel, the index and squared distance of the nearest source
        /// welded vertex for each target welded vertex. The result is shape-invariant
        /// (positions don't change between blendshapes) so it should be cached per target.
        /// </summary>
        public static void ComputeNearestSource(
            Vector3[] tgtWorldPos,
            Vector3[] srcWorldPos,
            out int[] nearestIdx,
            out float[] nearestDistSq)
        {
            int tgtCount = tgtWorldPos.Length;
            int srcCount = srcWorldPos.Length;
            nearestIdx = new int[tgtCount];
            nearestDistSq = new float[tgtCount];

            if (srcCount == 0)
            {
                for (int i = 0; i < tgtCount; i++)
                {
                    nearestIdx[i] = -1;
                    nearestDistSq[i] = float.MaxValue;
                }
                return;
            }

            // Snapshot to locals so the parallel body doesn't capture out-vars
            var idxLocal = nearestIdx;
            var distLocal = nearestDistSq;
            var srcLocal = srcWorldPos;
            var tgtLocal = tgtWorldPos;

            Parallel.For(0, tgtCount, i =>
            {
                Vector3 p = tgtLocal[i];
                float bestSq = float.MaxValue;
                int bestIdx = 0;
                for (int s = 0; s < srcCount; s++)
                {
                    float dx = srcLocal[s].x - p.x;
                    float dy = srcLocal[s].y - p.y;
                    float dz = srcLocal[s].z - p.z;
                    float sq = dx * dx + dy * dy + dz * dz;
                    if (sq < bestSq) { bestSq = sq; bestIdx = s; }
                }
                idxLocal[i] = bestIdx;
                distLocal[i] = bestSq;
            });
        }

        /// <summary>
        /// Fallback smooth: inject virtual constraints for disconnected islands,
        /// then solve via iterative neighbor-averaging (SOR). Use when the heat
        /// solver is not available or as a secondary pass.
        /// </summary>
        public static void SmoothFallback(
            Vector3[] displacements,
            bool[] isConstraint,
            MeshAdjacency adjacency,
            Vector3[] targetVertices,
            int iterations)
        {
            int n = displacements.Length;

            int freeCount = 0;
            for (int i = 0; i < n; i++)
                if (!isConstraint[i]) freeCount++;
            if (freeCount == 0) return;

            InjectVirtualConstraints(displacements, isConstraint, adjacency, targetVertices);
            SolveFallback(displacements, isConstraint, adjacency, iterations);
        }

        /// <summary>
        /// Detect disconnected islands in the free-vertex set via BFS on mesh adjacency.
        /// For any island with no topological path to constrained vertices, assign every
        /// island vertex a displacement via K-nearest constrained vertex inverse-distance
        /// weighted interpolation, then mark them as constraints.
        /// </summary>
        public static void InjectVirtualConstraints(
            Vector3[] displacements,
            bool[] isConstraint,
            MeshAdjacency adjacency,
            Vector3[] targetVertices)
        {
            int n = isConstraint.Length;
            var visited = new bool[n];

            var constraintIndices = new List<int>();
            for (int i = 0; i < n; i++)
                if (isConstraint[i]) constraintIndices.Add(i);

            if (constraintIndices.Count == 0) return;

            const int K = 12;

            for (int start = 0; start < n; start++)
            {
                if (visited[start] || isConstraint[start]) continue;

                var island = new List<int>();
                var queue = new Queue<int>();
                queue.Enqueue(start);
                visited[start] = true;
                bool hasConstrainedNeighbor = false;

                while (queue.Count > 0)
                {
                    int v = queue.Dequeue();
                    island.Add(v);

                    foreach (int nb in adjacency.Neighbors[v])
                    {
                        if (isConstraint[nb])
                        {
                            hasConstrainedNeighbor = true;
                            continue;
                        }
                        if (!visited[nb])
                        {
                            visited[nb] = true;
                            queue.Enqueue(nb);
                        }
                    }
                }

                if (hasConstrainedNeighbor) continue;

                foreach (int idx in island)
                {
                    Vector3 pos = targetVertices[idx];
                    Vector3 weightedDisp = IDWInterpolate(pos, targetVertices, displacements,
                        constraintIndices, K);
                    displacements[idx] = weightedDisp;
                    isConstraint[idx] = true;
                }
            }
        }

        private static Vector3 IDWInterpolate(
            Vector3 queryPos,
            Vector3[] positions,
            Vector3[] displacements,
            List<int> constraintIndices,
            int k)
        {
            int count = constraintIndices.Count;
            int kActual = Mathf.Min(k, count);

            var nearest = new (int idx, float distSq)[kActual];
            for (int i = 0; i < kActual; i++)
                nearest[i] = (-1, float.MaxValue);

            for (int ci = 0; ci < count; ci++)
            {
                int idx = constraintIndices[ci];
                float dSq = (positions[idx] - queryPos).sqrMagnitude;
                int farthest = 0;
                for (int j = 1; j < kActual; j++)
                    if (nearest[j].distSq > nearest[farthest].distSq)
                        farthest = j;
                if (dSq < nearest[farthest].distSq)
                    nearest[farthest] = (idx, dSq);
            }

            Vector3 result = Vector3.zero;
            float totalWeight = 0f;
            for (int i = 0; i < kActual; i++)
            {
                if (nearest[i].idx < 0) continue;
                float dSq = nearest[i].distSq;
                if (dSq < 1e-12f)
                    return displacements[nearest[i].idx];
                float w = 1f / (dSq * Mathf.Sqrt(dSq)); // 1/d^3 cubic falloff
                result += displacements[nearest[i].idx] * w;
                totalWeight += w;
            }

            return totalWeight > 0f ? result / totalWeight : Vector3.zero;
        }

        /// <summary>
        /// Iterative neighbor-averaging fallback.
        /// Uses over-relaxation (SOR) for faster convergence across large free regions.
        /// </summary>
        public static void SolveFallback(
            Vector3[] displacements,
            bool[] isConstraint,
            MeshAdjacency adjacency,
            int iterations)
        {
            int n = displacements.Length;
            int freeCount = 0;
            for (int i = 0; i < n; i++)
                if (!isConstraint[i]) freeCount++;
            int minIters = Mathf.Max(iterations, freeCount > 1000 ? 80 : 40);

            var temp = new Vector3[n];
            const float omega = 1.4f;

            for (int iter = 0; iter < minIters; iter++)
            {
                System.Array.Copy(displacements, temp, n);

                for (int i = 0; i < n; i++)
                {
                    if (isConstraint[i]) continue;

                    int[] neighbors = adjacency.Neighbors[i];
                    if (neighbors.Length == 0) continue;

                    Vector3 avg = Vector3.zero;
                    foreach (int nb in neighbors)
                        avg += temp[nb];
                    avg /= neighbors.Length;

                    displacements[i] = temp[i] + omega * (avg - temp[i]);
                }
            }
        }

        /// <summary>
        /// Spatial (volumetric) displacement smoothing. Averages displacements across
        /// nearby vertices in 3D space using a hash grid, regardless of mesh connectivity.
        /// </summary>
        /// <summary>
        /// The most neighbours one vertex reads within the radius (2.0.97). An ordinary mesh has a few dozen to a few
        /// hundred; thousands of vertices in one place (bad geometry) made each read all of them, for every shape.
        /// </summary>
        internal const int MaxNeighbours = 1024;

        public static void SpatialSmooth(
            Vector3[] displacements,
            Vector3[] positions,
            float radius,
            float strength,
            int iterations = 1,
            System.Threading.CancellationToken cancel = default)
        {
            int n = displacements.Length;
            if (n == 0 || !(radius > 0f) || float.IsInfinity(radius) || strength <= 0f) return;

            float radiusSq = radius * radius;
            float sigma = radius * 0.33f;
            float invTwoSigmaSq = 1f / (2f * sigma * sigma);
            float cellSize = radius;

            // Build the spatial hash grid ONCE — target positions don't change between iterations.
            var grid = new Dictionary<long, List<int>>(n, new LongKeyComparer());
            for (int i = 0; i < n; i++)
            {
                long key = HashCell(positions[i], cellSize);
                if (!grid.TryGetValue(key, out var list))
                {
                    list = new List<int>(8);
                    grid[key] = list;
                }
                list.Add(i);
            }

            var smoothed = new Vector3[n];
            for (int iter = 0; iter < iterations; iter++)
            {
                if (cancel.IsCancellationRequested) return;
                Parallel.For(0, n, i =>
                {
                    if (cancel.IsCancellationRequested) return;
                    Vector3 pos = positions[i];
                    Vector3 weightedSum = Vector3.zero;
                    float totalWeight = 0f;
                    int read = 0;

                    int cx = Mathf.FloorToInt(pos.x / cellSize);
                    int cy = Mathf.FloorToInt(pos.y / cellSize);
                    int cz = Mathf.FloorToInt(pos.z / cellSize);

                    for (int dx = -1; dx <= 1 && read < MaxNeighbours; dx++)
                    for (int dy = -1; dy <= 1 && read < MaxNeighbours; dy++)
                    for (int dz = -1; dz <= 1 && read < MaxNeighbours; dz++)
                    {
                        long key = PackCellKey(cx + dx, cy + dy, cz + dz);
                        if (!grid.TryGetValue(key, out var cell)) continue;

                        for (int ci = 0; ci < cell.Count && read < MaxNeighbours; ci++)
                        {
                            int j = cell[ci];
                            float distSq = (positions[j] - pos).sqrMagnitude;
                            if (distSq > radiusSq) continue;

                            read++;
                            float w = Mathf.Exp(-distSq * invTwoSigmaSq);
                            weightedSum += displacements[j] * w;
                            totalWeight += w;
                        }
                    }

                    smoothed[i] = totalWeight > 0f ? weightedSum / totalWeight : displacements[i];
                });
                if (cancel.IsCancellationRequested) return;

                for (int i = 0; i < n; i++)
                    displacements[i] = Vector3.Lerp(displacements[i], smoothed[i], strength);
            }
        }

        /// <summary>
        /// Distance-weighted spatial (volumetric) displacement smoothing.
        /// Like <see cref="SpatialSmooth"/>, averages displacements across nearby vertices
        /// in 3D space using a hash grid, but modulates per-vertex smoothing strength based
        /// on distance to the nearest source vertex: vertices close to the source stay crisp,
        /// while vertices far from the source receive progressively more smoothing.
        /// This ensures all layers of geometry at a given 3D location are smoothed uniformly,
        /// preventing topology-dependent divergence that causes inter-layer clipping.
        /// </summary>
        public static void SpatialSmoothByDistance(
            Vector3[] displacements,
            Vector3[] positions,
            Vector3[] srcWorldPositions,
            float spatialRadius,
            float sourceDistRadius,
            float falloff,
            int iterations,
            float strength = 1f,
            float[] nearestSrcDistSq = null,
            System.Threading.CancellationToken cancel = default,
            float sourceDistStart = 0f)
        {
            int n = displacements.Length;
            if (n == 0 || !(spatialRadius > 0f) || float.IsInfinity(spatialRadius) || sourceDistRadius <= 0f || iterations <= 0) return;
            // 2.1.0 (the owner): nearer than sourceDistStart a vertex is left as it is; the strength grows from there to full at
            // sourceDistRadius. A start of 0 is the curve as before, bit for bit.
            float start = Mathf.Clamp(sourceDistStart, 0f, sourceDistRadius * 0.999f);
            float span = sourceDistRadius - start;
            int srcCount = srcWorldPositions.Length;

            float radiusSq = spatialRadius * spatialRadius;
            float sigma = spatialRadius * 0.33f;
            float invTwoSigmaSq = 1f / (2f * sigma * sigma);
            float cellSize = spatialRadius;

            // Precompute per-vertex smoothing weight based on distance to nearest source.
            // Use the cached nearest-source distances when supplied; otherwise fall back to
            // the original brute-force scan for callers that don't yet pass a cache.
            float exponent = Mathf.Lerp(4f, 0.5f, Mathf.Clamp01(falloff));
            var perVertexStrength = new float[n];

            if (nearestSrcDistSq != null && nearestSrcDistSq.Length == n)
            {
                for (int i = 0; i < n; i++)
                {
                    float dist = Mathf.Sqrt(nearestSrcDistSq[i]);
                    float t = start > 0f ? Mathf.Clamp01((dist - start) / span) : Mathf.Clamp01(dist / sourceDistRadius);
                    float smooth = t * t * (3f - 2f * t);
                    perVertexStrength[i] = Mathf.Pow(smooth, exponent) * strength;
                }
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    float minDistSq = float.MaxValue;
                    Vector3 pos = positions[i];
                    for (int s = 0; s < srcCount; s++)
                    {
                        float dSq = (srcWorldPositions[s] - pos).sqrMagnitude;
                        if (dSq < minDistSq) minDistSq = dSq;
                    }

                    float dist = Mathf.Sqrt(minDistSq);
                    float t = start > 0f ? Mathf.Clamp01((dist - start) / span) : Mathf.Clamp01(dist / sourceDistRadius);
                    float smooth = t * t * (3f - 2f * t);
                    perVertexStrength[i] = Mathf.Pow(smooth, exponent) * strength;
                }
            }

            // Build the spatial hash grid ONCE — target positions don't change between iterations.
            var grid = new Dictionary<long, List<int>>(n, new LongKeyComparer());
            for (int i = 0; i < n; i++)
            {
                long key = HashCell(positions[i], cellSize);
                if (!grid.TryGetValue(key, out var list))
                {
                    list = new List<int>(8);
                    grid[key] = list;
                }
                list.Add(i);
            }

            var smoothed = new Vector3[n];
            for (int iter = 0; iter < iterations; iter++)
            {
                if (cancel.IsCancellationRequested) return;
                Parallel.For(0, n, i =>
                {
                    if (cancel.IsCancellationRequested) return;
                    Vector3 pos = positions[i];
                    Vector3 weightedSum = Vector3.zero;
                    float totalWeight = 0f;
                    int read = 0;

                    int cx = Mathf.FloorToInt(pos.x / cellSize);
                    int cy = Mathf.FloorToInt(pos.y / cellSize);
                    int cz = Mathf.FloorToInt(pos.z / cellSize);

                    for (int dx = -1; dx <= 1 && read < MaxNeighbours; dx++)
                    for (int dy = -1; dy <= 1 && read < MaxNeighbours; dy++)
                    for (int dz = -1; dz <= 1 && read < MaxNeighbours; dz++)
                    {
                        long key = PackCellKey(cx + dx, cy + dy, cz + dz);
                        if (!grid.TryGetValue(key, out var cell)) continue;

                        for (int ci = 0; ci < cell.Count && read < MaxNeighbours; ci++)
                        {
                            int j = cell[ci];
                            float distSq = (positions[j] - pos).sqrMagnitude;
                            if (distSq > radiusSq) continue;

                            read++;
                            float w = Mathf.Exp(-distSq * invTwoSigmaSq);
                            weightedSum += displacements[j] * w;
                            totalWeight += w;
                        }
                    }

                    smoothed[i] = totalWeight > 0f ? weightedSum / totalWeight : displacements[i];
                });
                if (cancel.IsCancellationRequested) return;

                for (int i = 0; i < n; i++)
                {
                    float w = perVertexStrength[i];
                    if (w > 0f)
                        displacements[i] = Vector3.Lerp(displacements[i], smoothed[i], w);
                }
            }
        }

        private static long HashCell(Vector3 pos, float cellSize)
        {
            int x = Mathf.FloorToInt(pos.x / cellSize);
            int y = Mathf.FloorToInt(pos.y / cellSize);
            int z = Mathf.FloorToInt(pos.z / cellSize);
            return PackCellKey(x, y, z);
        }

        private static long PackCellKey(int x, int y, int z)
        {
            return ((long)(x & 0x1FFFFF)) | ((long)(y & 0x1FFFFF) << 21) | ((long)(z & 0x1FFFFF) << 42);
        }

        /// <summary>
        /// Re-synchronize split vertices that share the same geometric position.
        /// Averages displacements within each weld group so co-located vertices
        /// (UV seams, hard edges) always move identically.
        /// </summary>
        public static void SyncWeldGroups(Vector3[] displacements, WeldMap weldMap)
        {
            if (weldMap == null) return;

            for (int w = 0; w < weldMap.WeldedCount; w++)
            {
                int[] group = weldMap.WeldedToOriginal[w];
                if (group.Length <= 1) continue;

                Vector3 avg = Vector3.zero;
                for (int i = 0; i < group.Length; i++)
                    avg += displacements[group[i]];
                avg /= group.Length;

                for (int i = 0; i < group.Length; i++)
                    displacements[group[i]] = avg;
            }
        }

        /// <summary>
        /// Mirror symmetry pass: for each vertex, find its mirrored counterpart
        /// across the given axis and blend their displacements (with axis component flipped).
        /// </summary>
        public static void ApplyMirrorSymmetry(
            Vector3[] displacements,
            Vector3[] positions,
            int axis,
            float falloffDistance,
            float tolerance = 0.001f)
        {
            int n = displacements.Length;
            if (n == 0 || falloffDistance < 0f) return;

            float cellSize = Mathf.Max(tolerance * 4f, 0.001f);
            var grid = new Dictionary<long, List<int>>(n, new LongKeyComparer());
            for (int i = 0; i < n; i++)
            {
                Vector3 p = positions[i];
                int cx = Mathf.FloorToInt(p.x / cellSize);
                int cy = Mathf.FloorToInt(p.y / cellSize);
                int cz = Mathf.FloorToInt(p.z / cellSize);
                long key = PackCellKey(cx, cy, cz);
                if (!grid.TryGetValue(key, out var list))
                {
                    list = new List<int>(4);
                    grid[key] = list;
                }
                list.Add(i);
            }

            float tolSq = tolerance * tolerance;
            var mirroredDisp = new Vector3[n];
            System.Array.Copy(displacements, mirroredDisp, n);

            for (int i = 0; i < n; i++)
            {
                Vector3 pos = positions[i];
                float axisVal = pos[axis];

                Vector3 mirrorPos = pos;
                mirrorPos[axis] = -mirrorPos[axis];

                int mirrorIdx = -1;
                float bestDistSq = float.MaxValue;

                int mcx = Mathf.FloorToInt(mirrorPos.x / cellSize);
                int mcy = Mathf.FloorToInt(mirrorPos.y / cellSize);
                int mcz = Mathf.FloorToInt(mirrorPos.z / cellSize);

                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    long key = PackCellKey(mcx + dx, mcy + dy, mcz + dz);
                    if (!grid.TryGetValue(key, out var cell)) continue;
                    for (int ci = 0; ci < cell.Count; ci++)
                    {
                        int j = cell[ci];
                        float dSq = (positions[j] - mirrorPos).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            mirrorIdx = j;
                        }
                    }
                }

                if (mirrorIdx >= 0 && bestDistSq <= tolSq)
                {
                    Vector3 partnerDisp = displacements[mirrorIdx];
                    partnerDisp[axis] = -partnerDisp[axis];
                    mirroredDisp[i] = (displacements[i] + partnerDisp) * 0.5f;
                }

                if (falloffDistance > 0f)
                {
                    float absAxis = Mathf.Abs(axisVal);
                    if (absAxis < falloffDistance)
                    {
                        float t = absAxis / falloffDistance;
                        t = t * t * (3f - 2f * t); // smoothstep
                        float crossComp = mirroredDisp[i][axis];
                        mirroredDisp[i][axis] = crossComp * t;
                    }
                }
            }

            System.Array.Copy(mirroredDisp, displacements, n);
        }

        /// <summary>
        /// Scale all displacements by a uniform multiplier.
        /// </summary>
        public static void ApplyDisplacementScale(Vector3[] displacements, float scale)
        {
            if (Mathf.Approximately(scale, 1f)) return;
            for (int i = 0; i < displacements.Length; i++)
                displacements[i] *= scale;
        }

        /// <summary>
        /// Mesh-topology Laplacian smoothing on welded-space displacements.
        /// Each iteration blends each vertex's displacement toward the average of its
        /// topological neighbors. Operates on welded vertices so UV seams are seamless.
        /// </summary>
        public static void LaplacianSmoothWelded(
            Vector3[] weldedVals, int[][] weldedAdj, int iterations, float strength)
        {
            if (weldedAdj == null || iterations <= 0 || strength <= 0f) return;
            int n = weldedVals.Length;
            var temp = new Vector3[n];

            for (int iter = 0; iter < iterations; iter++)
            {
                System.Array.Copy(weldedVals, temp, n);
                for (int v = 0; v < n; v++)
                {
                    int[] neighbors = weldedAdj[v];
                    if (neighbors.Length == 0) continue;
                    Vector3 avg = Vector3.zero;
                    for (int j = 0; j < neighbors.Length; j++)
                        avg += temp[neighbors[j]];
                    avg /= neighbors.Length;
                    weldedVals[v] = Vector3.Lerp(temp[v], avg, strength);
                }
            }
        }

        /// <summary>
        /// Distance-weighted Laplacian smoothing. Vertices close to the source stay crisp;
        /// vertices beyond the distance threshold get progressively more smoothing applied.
        /// The per-vertex smoothing weight ramps from 0 (within radius) to full strength
        /// (at/beyond radius) using a smoothstep falloff curve.
        /// </summary>
        public static void LaplacianSmoothByDistance(
            Vector3[] weldedVals,
            int[][] weldedAdj,
            Vector3[] tgtWeldedWorldPos,
            Vector3[] srcWeldedWorldPos,
            float radius,
            float falloff,
            int iterations,
            float strength = 1f,
            float[] nearestSrcDistSq = null)
        {
            if (weldedAdj == null || radius <= 0f || iterations <= 0) return;
            int n = weldedVals.Length;
            int srcCount = srcWeldedWorldPos.Length;

            // Precompute per-vertex smoothing weight based on distance to nearest source.
            // When a per-target cache is supplied, reuse it; otherwise fall back to brute scan.
            var weights = new float[n];
            float exponent = Mathf.Lerp(4f, 0.5f, Mathf.Clamp01(falloff));

            if (nearestSrcDistSq != null && nearestSrcDistSq.Length == n)
            {
                for (int i = 0; i < n; i++)
                {
                    float dist = Mathf.Sqrt(nearestSrcDistSq[i]);
                    float t = Mathf.Clamp01(dist / radius);
                    float smooth = t * t * (3f - 2f * t);
                    weights[i] = Mathf.Pow(smooth, exponent) * strength;
                }
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    float minDistSq = float.MaxValue;
                    Vector3 pos = tgtWeldedWorldPos[i];
                    for (int s = 0; s < srcCount; s++)
                    {
                        float dSq = (srcWeldedWorldPos[s] - pos).sqrMagnitude;
                        if (dSq < minDistSq) minDistSq = dSq;
                    }

                    float dist = Mathf.Sqrt(minDistSq);
                    float t = Mathf.Clamp01(dist / radius);
                    float smooth = t * t * (3f - 2f * t);
                    weights[i] = Mathf.Pow(smooth, exponent) * strength;
                }
            }

            // Iterative Laplacian smoothing with per-vertex weight
            var temp = new Vector3[n];
            for (int iter = 0; iter < iterations; iter++)
            {
                System.Array.Copy(weldedVals, temp, n);
                for (int v = 0; v < n; v++)
                {
                    float w = weights[v];
                    if (w <= 0f) continue;

                    int[] neighbors = weldedAdj[v];
                    if (neighbors.Length == 0) continue;

                    Vector3 avg = Vector3.zero;
                    for (int j = 0; j < neighbors.Length; j++)
                        avg += temp[neighbors[j]];
                    avg /= neighbors.Length;

                    weldedVals[v] = Vector3.Lerp(temp[v], avg, w);
                }
            }
        }

        /// <summary>
        /// Fade displacements based on distance from each target welded vertex to the
        /// nearest source welded vertex. Vertices within the radius are unaffected;
        /// beyond the radius, displacement is attenuated toward zero using a smoothstep curve.
        /// </summary>
        public static void AttenuateBySourceDistance(
            Vector3[] tgtWeldedDisp,
            Vector3[] tgtWeldedPos,
            Vector3[] srcWeldedPos,
            float radius,
            float falloff,
            float[] nearestSrcDistSq = null)
        {
            if (radius <= 0f) return;
            int tgtCount = tgtWeldedDisp.Length;
            int srcCount = srcWeldedPos.Length;

            // Remap falloff 0..1 to exponent: 0 = sharp (exp=4), 1 = gradual (exp=0.5)
            float exponent = Mathf.Lerp(4f, 0.5f, Mathf.Clamp01(falloff));
            bool useCache = nearestSrcDistSq != null && nearestSrcDistSq.Length == tgtCount;

            for (int i = 0; i < tgtCount; i++)
            {
                float minDistSq;
                if (useCache)
                {
                    minDistSq = nearestSrcDistSq[i];
                }
                else
                {
                    minDistSq = float.MaxValue;
                    Vector3 pos = tgtWeldedPos[i];
                    for (int s = 0; s < srcCount; s++)
                    {
                        float dSq = (srcWeldedPos[s] - pos).sqrMagnitude;
                        if (dSq < minDistSq) minDistSq = dSq;
                    }
                }

                float dist = Mathf.Sqrt(minDistSq);
                if (dist <= 0f) continue;

                float t = Mathf.Clamp01(dist / radius);

                // Smoothstep, then power curve for falloff shaping
                float smooth = t * t * (3f - 2f * t);
                float weight = 1f - Mathf.Pow(smooth, exponent);
                tgtWeldedDisp[i] *= weight;
            }
        }

        /// <summary>
        /// Clamp each target vertex's displacement to a multiple of the nearest source vertex's
        /// displacement magnitude. Prevents erratic heat-solver results where distant source
        /// constraints (e.g. breast deltas) bleed into unrelated target meshes (e.g. shoes).
        /// Both tgtDisp and srcDelta must be in the same coordinate space (world space).
        /// </summary>
        public static void ClampToNearestSource(
            Vector3[] tgtDisp,
            Vector3[] tgtWorldPos,
            Vector3[] srcWorldPos,
            Vector3[] srcDelta,
            float factor,
            int[] nearestSrcIdx = null)
        {
            if (factor <= 0f) return;
            int tgtCount = tgtDisp.Length;
            int srcCount = srcWorldPos.Length;
            bool useCache = nearestSrcIdx != null && nearestSrcIdx.Length == tgtCount;

            for (int i = 0; i < tgtCount; i++)
            {
                int bestIdx;
                if (useCache)
                {
                    bestIdx = nearestSrcIdx[i];
                    if (bestIdx < 0) continue;
                }
                else
                {
                    // Find nearest source vertex
                    float bestSq = float.MaxValue;
                    bestIdx = 0;
                    Vector3 tp = tgtWorldPos[i];
                    for (int j = 0; j < srcCount; j++)
                    {
                        float dx = tp.x - srcWorldPos[j].x;
                        float dy = tp.y - srcWorldPos[j].y;
                        float dz = tp.z - srcWorldPos[j].z;
                        float sq = dx * dx + dy * dy + dz * dz;
                        if (sq < bestSq) { bestSq = sq; bestIdx = j; }
                    }
                }

                float srcMag = srcDelta[bestIdx].magnitude;
                float tgtMag = tgtDisp[i].magnitude;
                float allowed = srcMag * factor;

                if (tgtMag > allowed && tgtMag > 1e-8f)
                    tgtDisp[i] *= allowed / tgtMag;
            }
        }

        /// <summary>
        /// Smooth cross-axis displacements near the center plane (e.g. X=0 for bilateral symmetry).
        /// Vertices within falloffDistance of the center plane have their displacement on the
        /// specified axis faded toward zero using a smoothstep curve, keeping topology aligned.
        /// </summary>
        public static void AttenuateByCenterAxis(
            Vector3[] weldedDisp,
            Vector3[] weldedPositions,
            int axis,
            float falloffDistance)
            => AttenuateByCenterAxis(weldedDisp, weldedPositions, axis, falloffDistance, Matrix4x4.identity, Matrix4x4.identity);

        /// <summary>
        /// The centre plane is the BODY's (2.1.0): <paramref name="axis"/> = 0 in the source's own mesh space, placed by
        /// <paramref name="bodyToWorld"/> (the matrix the transfer places the source with). The positions are where the
        /// transfer matched them; the offsets are in the target's mesh space (<paramref name="targetWorldToLocal"/>), so
        /// the part faded is the offset along the body's axis, taken in the world and put back.
        /// </summary>
        /// <remarks>
        /// Before, the plane was x = 0 of whatever space the positions were in, and the offset's own component was faded.
        /// With Rest Pose both were the mesh's, so the plane was the avatar's midline. In Bind Pose the positions are in
        /// the scene: an avatar standing away from x = 0 (Liloumois at x = -0.594 on the owner's scene) lost the smoothing
        /// at its midline and had a slice through x = 0 faded instead, and a mesh imported Z-up had the wrong component
        /// faded for the Y and Z axes.
        /// </remarks>
        public static void AttenuateByCenterAxis(
            Vector3[] weldedDisp,
            Vector3[] weldedPositions,
            int axis,
            float falloffDistance,
            Matrix4x4 bodyToWorld,
            Matrix4x4 targetWorldToLocal)
        {
            if (falloffDistance <= 0f || axis < 0 || axis > 2) return;
            Vector3 axisWorld = bodyToWorld.GetColumn(axis);
            float axisLength = axisWorld.magnitude;
            if (!(axisLength > 1e-9f)) return;
            axisWorld /= axisLength;
            Matrix4x4 worldToBody = bodyToWorld.inverse;
            Matrix4x4 targetLocalToWorld = targetWorldToLocal.inverse;
            int n = weldedDisp.Length;

            for (int i = 0; i < n; i++)
            {
                float absAxis = Mathf.Abs(worldToBody.MultiplyPoint3x4(weldedPositions[i])[axis]) * axisLength;   // metres from the body's plane
                if (absAxis >= falloffDistance) continue;

                float t = absAxis / falloffDistance;
                float smooth = t * t * (3f - 2f * t); // smoothstep

                Vector3 d = targetLocalToWorld.MultiplyVector(weldedDisp[i]);
                d -= axisWorld * (Vector3.Dot(d, axisWorld) * (1f - smooth));
                weldedDisp[i] = targetWorldToLocal.MultiplyVector(d);
            }
        }

        /// <summary>
        /// Correct penetration of target welded vertices through the displaced source surface.
        /// Builds a BVH from the displaced source mesh, computes raw per-vertex corrections,
        /// then spatially smooths those corrections so the push spreads volumetrically across
        /// nearby vertices — preserving edges and surface detail instead of creating isolated spikes.
        /// </summary>
        /// <param name="tgtWeldedDisp">Target displacements in target-local space (modified in place).</param>
        /// <param name="tgtWeldedWorldPos">Target welded vertex positions in world space (rest pose).</param>
        /// <param name="sourceLocalVerts">Source mesh vertices in local space (rest pose).</param>
        /// <param name="sourceTriangles">Source mesh triangle indices.</param>
        /// <param name="sourceDeltaVerts">Source blendshape delta vertices in local space (per original vertex).</param>
        /// <param name="sourceLocalToWorld">Source mesh local-to-world matrix.</param>
        /// <param name="targetWorldToLocal">Target mesh world-to-local matrix.</param>
        /// <param name="clearance">Minimum distance from source surface (meters). Vertices closer are pushed out.</param>
        /// <param name="spatialRadius">Radius for spatial smoothing of corrections. 0 = per-vertex (no smoothing).</param>
        /// <param name="penetrationMode">Smart skips vertices already clipping in rest pose; AlwaysCorrect corrects all.</param>
        /// <remarks>
        /// 2.0.107 (Docs/38, the owner's V-6): with the source's parts and the target's bones in <paramref name="cache"/>,
        /// each vertex is measured as Advanced Shape Transfer's viewer measures it (<see cref="ClippingBody.Measure"/>):
        /// against its own part of the body, by bone, before any other. The whole-body closest point took the other thigh's
        /// side for a trouser leg, or the chest's for a breast, and pushed the wrong way or not at all.
        /// </remarks>
        public static void CorrectPenetration(
            Vector3[] tgtWeldedDisp,
            Vector3[] tgtWeldedWorldPos,
            Vector3[] sourceLocalVerts,
            int[] sourceTriangles,
            Vector3[] sourceDeltaVerts,
            Matrix4x4 sourceLocalToWorld,
            Matrix4x4 targetWorldToLocal,
            float clearance,
            float spatialRadius,
            PenetrationMode penetrationMode = PenetrationMode.Smart,
            TargetSmoothingCache cache = null,
            Vector3[] pushPlaces = null)
        {
            // pushPlaces (2.1.0, Legs spread): where the push is spread over neighbours; the test above reads tgtWeldedWorldPos,
            // where the vertices really are. Null: the same positions, as before.
            pushPlaces ??= tgtWeldedWorldPos;
            int srcVertCount = sourceLocalVerts.Length;
            int srcTriCount = sourceTriangles.Length / 3;
            int tgtCount = tgtWeldedDisp.Length;

            if (srcVertCount == 0 || srcTriCount == 0 || tgtCount == 0) return;

            // ── Smart mode: detect vertices already clipping in rest pose ──
            // The rest-pose precheck (BVH + normals + wasClipping) is shape-invariant, so
            // when a per-target cache is available we reuse it instead of rebuilding per shape.
            bool[] wasClipping = null;
            if (penetrationMode == PenetrationMode.Smart)
            {
                if (cache != null && cache.HasRestPenetrationData
                    && cache.WasClipping != null && cache.WasClipping.Length == tgtCount)
                {
                    wasClipping = cache.WasClipping;
                }
                else
                {
                    var restSrcWorld = new Vector3[srcVertCount];
                    for (int i = 0; i < srcVertCount; i++)
                        restSrcWorld[i] = sourceLocalToWorld.MultiplyPoint3x4(sourceLocalVerts[i]);

                    Vector3[] restNormals = ShapeTransferService.ComputeVertexNormals(restSrcWorld, sourceTriangles);
                    var restBvh = new BVHTree(restSrcWorld, sourceTriangles);

                    wasClipping = new bool[tgtCount];
                    const float clipEpsilon = 0.0001f;
                    int preClipCount = 0;

                    Parallel.For(0, tgtCount, i =>
                    {
                        BVHHit hit = restBvh.FindClosest(tgtWeldedWorldPos[i]);
                        if (!hit.Valid) return;

                        int tri = hit.TriangleIndex;
                        int i0 = sourceTriangles[tri * 3];
                        int i1 = sourceTriangles[tri * 3 + 1];
                        int i2 = sourceTriangles[tri * 3 + 2];

                        Vector3 n = restNormals[i0] * hit.Barycentric.x
                                  + restNormals[i1] * hit.Barycentric.y
                                  + restNormals[i2] * hit.Barycentric.z;
                        float nMag = n.magnitude;
                        if (nMag < 1e-8f) return;
                        n /= nMag;

                    float signedDist = Vector3.Dot(tgtWeldedWorldPos[i] - hit.ClosestPoint, n);
                    if (signedDist < -clipEpsilon)
                        wasClipping[i] = true;
                });

                for (int i = 0; i < tgtCount; i++)
                    if (wasClipping[i]) preClipCount++;

                if (preClipCount > 0)
                    BaviLog.Detail($"[Shape Transfer] Penetration correction (Smart): " +
                        $"skipping {preClipCount}/{tgtCount} vertices already clipping in rest pose");
                }
            }

            var rawCorrections = new Vector3[tgtCount]; // in target-local space
            float dispThresholdSq = clearance * clearance * 0.25f; // skip displacements smaller than half the clearance (measured in metres)
            Matrix4x4 targetLocalToWorld = targetWorldToLocal.inverse;

            if (cache != null && cache.Parts != null && cache.Parts.Weld != null && cache.TargetBones != null
                && cache.TargetBones.Length == tgtCount && cache.Parts.Weld.OriginalToWelded.Length == srcVertCount)
            {
                // The part-aware test: a body of this shape over the run's shared parts (one tree, as below).
                ClippingParts parts = cache.Parts;
                int[] bones = cache.TargetBones;
                var displacedWelded = new Vector3[parts.VertexCount];
                for (int w = 0; w < displacedWelded.Length; w++)
                {
                    int o = parts.Weld.WeldedToOriginal[w][0];
                    Vector3 v = sourceLocalVerts[o];
                    if (sourceDeltaVerts != null && o < sourceDeltaVerts.Length) v += sourceDeltaVerts[o];
                    displacedWelded[w] = sourceLocalToWorld.MultiplyPoint3x4(v);
                }
                var body = new ClippingBody(parts, displacedWelded, null);
                body.PrepareAllParts();
                body.Prepare(new HashSet<int>(bones));   // the levels a vertex escalates to, made before the threads ask
                Parallel.For(0, tgtCount, i =>
                {
                    if (wasClipping != null && wasClipping[i]) return;
                    Vector3 dispWorld = targetLocalToWorld.MultiplyVector(tgtWeldedDisp[i]);
                    if (dispWorld.sqrMagnitude < dispThresholdSq) return;   // in metres, as the clearance is (2.1.0)
                    Vector3 displacedTgtWorld = tgtWeldedWorldPos[i] + dispWorld;
                    float signed = body.Measure(displacedTgtWorld, bones[i], ClippingCheck.InsideBelow, out Vector3 normal, near: clearance);
                    if (signed < clearance && normal != Vector3.zero)
                        rawCorrections[i] = targetWorldToLocal.MultiplyVector(normal * (clearance - signed));
                });
                ApplyCorrections(tgtWeldedDisp, pushPlaces, rawCorrections, spatialRadius);
                return;
            }

            // Build displaced source positions in world space
            var displacedSrcWorld = new Vector3[srcVertCount];
            for (int i = 0; i < srcVertCount; i++)
            {
                Vector3 displaced = sourceLocalVerts[i];
                if (sourceDeltaVerts != null && i < sourceDeltaVerts.Length)
                    displaced += sourceDeltaVerts[i];
                displacedSrcWorld[i] = sourceLocalToWorld.MultiplyPoint3x4(displaced);
            }

            // Compute angle-weighted vertex normals on the displaced source surface
            Vector3[] srcNormals = ShapeTransferService.ComputeVertexNormals(displacedSrcWorld, sourceTriangles);

            // Build BVH acceleration structure for the displaced source mesh
            var bvh = new BVHTree(displacedSrcWorld, sourceTriangles);

            // Phase 1: Compute raw per-vertex corrections (don't apply yet)
            // Only process vertices that are actually displaced by this blendshape —
            // skipping idle vertices prevents corrections from stacking across multiple shapes.

            Parallel.For(0, tgtCount, i =>
            {
                // Skip vertices already clipping in rest pose (Smart mode)
                if (wasClipping != null && wasClipping[i]) return;

                // Skip vertices not meaningfully displaced by this blendshape
                // Displaced target world position = rest world pos + displacement in world space
                Vector3 dispWorld = targetLocalToWorld.MultiplyVector(tgtWeldedDisp[i]);
                if (dispWorld.sqrMagnitude < dispThresholdSq) return;   // in metres, as the clearance is (2.1.0)
                Vector3 displacedTgtWorld = tgtWeldedWorldPos[i] + dispWorld;

                // Find closest point on displaced source surface
                BVHHit hit = bvh.FindClosest(displacedTgtWorld);
                if (!hit.Valid) return;

                // Interpolate source normal at the closest point using barycentric coords
                int tri = hit.TriangleIndex;
                int i0 = sourceTriangles[tri * 3];
                int i1 = sourceTriangles[tri * 3 + 1];
                int i2 = sourceTriangles[tri * 3 + 2];

                Vector3 interpNormal = srcNormals[i0] * hit.Barycentric.x
                                     + srcNormals[i1] * hit.Barycentric.y
                                     + srcNormals[i2] * hit.Barycentric.z;
                float normalMag = interpNormal.magnitude;
                if (normalMag < 1e-8f) return;
                interpNormal /= normalMag;

                // Signed distance: positive = outside (in normal direction), negative = penetrating
                Vector3 offset = displacedTgtWorld - hit.ClosestPoint;
                float signedDist = Vector3.Dot(offset, interpNormal);

                // If the vertex is penetrating or within clearance threshold, compute correction
                if (signedDist < clearance)
                {
                    float correction = clearance - signedDist;
                    Vector3 worldCorrection = interpNormal * correction;
                    rawCorrections[i] = targetWorldToLocal.MultiplyVector(worldCorrection);
                }
            });

            ApplyCorrections(tgtWeldedDisp, pushPlaces, rawCorrections, spatialRadius);
        }

        /// <summary>
        /// Phase 2 of <see cref="CorrectPenetration"/>: the raw corrections, spatially smoothed so the push spreads
        /// volumetrically (no isolated spikes at edges or small clipping boundaries), added to the displacements.
        /// </summary>
        static void ApplyCorrections(Vector3[] tgtWeldedDisp, Vector3[] tgtWeldedWorldPos, Vector3[] rawCorrections, float spatialRadius)
        {
            int tgtCount = tgtWeldedDisp.Length;
            if (spatialRadius > 0f)
            {
                float cellSize = spatialRadius;
                float radiusSq = spatialRadius * spatialRadius;
                float sigma = spatialRadius * 0.5f;
                float invTwoSigmaSq = 1f / (2f * sigma * sigma);

                // Build spatial hash grid from target world positions
                var grid = new Dictionary<long, List<int>>(tgtCount, new LongKeyComparer());
                for (int i = 0; i < tgtCount; i++)
                {
                    long key = HashCell(tgtWeldedWorldPos[i], cellSize);
                    if (!grid.TryGetValue(key, out var list))
                    {
                        list = new List<int>(8);
                        grid[key] = list;
                    }
                    list.Add(i);
                }

                var smoothed = new Vector3[tgtCount];
                Parallel.For(0, tgtCount, i =>
                {
                    Vector3 pos = tgtWeldedWorldPos[i];
                    Vector3 weightedSum = Vector3.zero;
                    float totalWeight = 0f;

                    int cx = Mathf.FloorToInt(pos.x / cellSize);
                    int cy = Mathf.FloorToInt(pos.y / cellSize);
                    int cz = Mathf.FloorToInt(pos.z / cellSize);

                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        long key = PackCellKey(cx + dx, cy + dy, cz + dz);
                        if (!grid.TryGetValue(key, out var cell)) continue;

                        for (int ci = 0; ci < cell.Count; ci++)
                        {
                            int j = cell[ci];
                            float distSq = (tgtWeldedWorldPos[j] - pos).sqrMagnitude;
                            if (distSq > radiusSq) continue;

                            float w = Mathf.Exp(-distSq * invTwoSigmaSq);
                            weightedSum += rawCorrections[j] * w;
                            totalWeight += w;
                        }
                    }

                    smoothed[i] = totalWeight > 0f ? weightedSum / totalWeight : rawCorrections[i];
                });

                // Apply smoothed corrections
                for (int i = 0; i < tgtCount; i++)
                    tgtWeldedDisp[i] += smoothed[i];
            }
            else
            {
                // No spatial smoothing — apply raw corrections directly
                for (int i = 0; i < tgtCount; i++)
                    tgtWeldedDisp[i] += rawCorrections[i];
            }
        }
    }
}
