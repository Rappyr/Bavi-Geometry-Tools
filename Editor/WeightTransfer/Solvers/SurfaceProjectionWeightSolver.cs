using BaviGeometry.Common;
using BaviGeometry.Native;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// Transfers bone weights from source to target using surface projection + biharmonic inpainting.
    /// Projects target vertices onto the source mesh surface, interpolates bone weights via
    /// barycentric coordinates, then uses (L² + Λ)w = Λ·w_proj to smoothly inpaint weights
    /// for distant/occluded vertices. Reuses the same native solver infrastructure as the
    /// blendshape surface projection pipeline.
    /// </summary>
    public static class SurfaceProjectionWeightSolver
    {
        /// <summary>
        /// Transfer bone weights from source to target using surface projection + biharmonic inpainting.
        /// Returns the same flat array format as WeightHeatSolver.Solve:
        /// float[tgtVertCount * targetBoneCount], row-major.
        /// </summary>
        /// <param name="forceAnchoredVertices">Per original (unwelded) vertex: true if this vertex
        /// belongs to a disconnected island that had no naturally-anchored vertices and was force-anchored.
        /// Used by the service for cross-target IDW fixup when a mesh is a separate GameObject.</param>
        public static float[] Solve(
            Vector3[] sourceWorldPositions,
            DenseWeightData sourceWeights,
            Vector3[] targetWorldPositions,
            DenseWeightData targetExistingWeights,
            BoneMappingResult boneMapping,
            int targetBoneCount,
            PreservedBoneInfo preservedBones,
            WeightInpaintingSettings settings,
            int[] sourceTriangles,
            float[] transferMask,
            int[] targetTriangles,
            Matrix4x4[] targetBindPoses,
            float anchorDistance,
            float anchorAutoMultiplier,
            bool visibilityFiltering,
            out bool[] forceAnchoredVertices,
            bool verbose = false,
            int targetRendererInstanceId = 0)
        {
            int srcVertCount = sourceWorldPositions.Length;
            int tgtVertCount = targetWorldPositions.Length;
            forceAnchoredVertices = new bool[tgtVertCount];

            // ── Step 1: Identify which target bones to solve ──
            bool usePreserved = settings.PreservedBoneMode != PreservedBoneMode.Disabled;
            var bonesToSolve = new List<int>();
            for (int b = 0; b < targetBoneCount; b++)
            {
                if (usePreserved && preservedBones.LockedBoneIndices.Contains(b))
                    continue;
                bonesToSolve.Add(b);
            }
            int nSolveBones = bonesToSolve.Count;

            if (nSolveBones == 0)
            {
                Debug.LogWarning("[Weight Transfer] SP: All target bones are locked — nothing to solve.");
                return BuildLockedOnlyWeights(targetExistingWeights, tgtVertCount, targetBoneCount);
            }

            var solveBoneToTarget = bonesToSolve.ToArray();
            var targetBoneToSolve = new int[targetBoneCount];
            for (int b = 0; b < targetBoneCount; b++) targetBoneToSolve[b] = -1;
            for (int si = 0; si < nSolveBones; si++) targetBoneToSolve[solveBoneToTarget[si]] = si;

            // ── Step 2: Remap source weights to target bone space ──
            int srcBoneCount = sourceWeights.BoneCount;
            var srcRemapped = new float[srcVertCount * targetBoneCount];
            var srcRow = new float[srcBoneCount];

            for (int v = 0; v < srcVertCount; v++)
            {
                for (int b = 0; b < srcBoneCount; b++)
                    srcRow[b] = sourceWeights.GetWeight(v, b);

                float[] tgtRow = BoneMapper.RemapWeightsForVertex(
                    srcRow, srcBoneCount, boneMapping, targetBoneCount,
                    sourceWeights.Bones);

                Array.Copy(tgtRow, 0, srcRemapped, v * targetBoneCount, targetBoneCount);
            }
            // Matching ▸ Lock (2.1.0): the body's weight on a locked bone goes to the solved bone above it (the hand, for a finger).
            if (usePreserved) BoneLock.RedirectLocked(srcRemapped, srcVertCount, targetBoneCount, preservedBones.Redirect);

            // ── Step 3: Weld source and target ──
            WeldMap srcWeld = MeshDataExtractor.ComputeWeldMap(sourceWorldPositions);
            WeldMap tgtWeld = MeshDataExtractor.ComputeWeldMap(targetWorldPositions);
            int srcWeldedCount = srcWeld.WeldedCount;
            int tgtWeldedCount = tgtWeld.WeldedCount;

            // Average source remapped weights per weld group
            var srcWeldedWeights = new float[srcWeldedCount * nSolveBones];
            var srcWeldedCounts = new int[srcWeldedCount];
            for (int v = 0; v < srcVertCount; v++)
            {
                int wi = srcWeld.OriginalToWelded[v];
                srcWeldedCounts[wi]++;
                for (int si = 0; si < nSolveBones; si++)
                {
                    int tgtBone = solveBoneToTarget[si];
                    srcWeldedWeights[wi * nSolveBones + si] += srcRemapped[v * targetBoneCount + tgtBone];
                }
            }
            for (int wi = 0; wi < srcWeldedCount; wi++)
            {
                if (srcWeldedCounts[wi] > 1)
                {
                    float inv = 1f / srcWeldedCounts[wi];
                    for (int si = 0; si < nSolveBones; si++)
                        srcWeldedWeights[wi * nSolveBones + si] *= inv;
                }
            }

            // Build welded position arrays
            var srcWeldedPos = new Vector3[srcWeldedCount];
            for (int wi = 0; wi < srcWeldedCount; wi++)
                srcWeldedPos[wi] = sourceWorldPositions[srcWeld.WeldedToOriginal[wi][0]];

            var tgtWeldedPos = new Vector3[tgtWeldedCount];
            for (int wi = 0; wi < tgtWeldedCount; wi++)
                tgtWeldedPos[wi] = targetWorldPositions[tgtWeld.WeldedToOriginal[wi][0]];

            // ── Step 4: Weld source triangles ──
            int[] srcWeldedTris = RemapTrianglesToWelded(sourceTriangles, srcWeld);
            int srcWeldedTriCount = srcWeldedTris.Length / 3;

            if (srcWeldedTriCount == 0)
            {
                Debug.LogError("[Weight Transfer] SP: Source has no valid welded triangles — cannot project.");
                return BuildLockedOnlyWeights(targetExistingWeights, tgtVertCount, targetBoneCount);
            }

            // ── Step 5: ClosestPointOnMesh — project target onto source surface ──
            var srcFlatVerts = new double[srcWeldedCount * 3];
            for (int i = 0; i < srcWeldedCount; i++)
            {
                srcFlatVerts[i * 3 + 0] = srcWeldedPos[i].x;
                srcFlatVerts[i * 3 + 1] = srcWeldedPos[i].y;
                srcFlatVerts[i * 3 + 2] = srcWeldedPos[i].z;
            }

            var tgtFlatVerts = new double[tgtWeldedCount * 3];
            for (int i = 0; i < tgtWeldedCount; i++)
            {
                tgtFlatVerts[i * 3 + 0] = tgtWeldedPos[i].x;
                tgtFlatVerts[i * 3 + 1] = tgtWeldedPos[i].y;
                tgtFlatVerts[i * 3 + 2] = tgtWeldedPos[i].z;
            }

            if (!NativeSolvers.ClosestPointOnMesh(
                tgtFlatVerts, tgtWeldedCount,
                srcFlatVerts, srcWeldedCount,
                srcWeldedTris, srcWeldedTriCount,
                out double[] sqrDist,
                out int[] faceIndices,
                out double[] baryCoords))
            {
                Debug.LogError("[Weight Transfer] SP: ClosestPointOnMesh failed.");
                return BuildLockedOnlyWeights(targetExistingWeights, tgtVertCount, targetBoneCount);
            }

            if (verbose)
                BaviLog.Detail($"[Weight Transfer] SP weight solve: src={srcWeldedCount}, tgt={tgtWeldedCount}, " +
                          $"bones={nSolveBones}, srcTris={srcWeldedTriCount}");

            // ── Step 6: Barycentric weight interpolation ──
            // For each target welded vertex, interpolate source bone weights from the closest triangle
            var projectedWeights = new double[tgtWeldedCount * nSolveBones];
            for (int i = 0; i < tgtWeldedCount; i++)
            {
                int fi = faceIndices[i];
                double bu = baryCoords[i * 3 + 0];
                double bv = baryCoords[i * 3 + 1];
                double bw = baryCoords[i * 3 + 2];

                int va = srcWeldedTris[fi * 3 + 0];
                int vb = srcWeldedTris[fi * 3 + 1];
                int vc = srcWeldedTris[fi * 3 + 2];

                for (int si = 0; si < nSolveBones; si++)
                {
                    double wa = srcWeldedWeights[va * nSolveBones + si];
                    double wb = srcWeldedWeights[vb * nSolveBones + si];
                    double wc = srcWeldedWeights[vc * nSolveBones + si];
                    projectedWeights[i * nSolveBones + si] = bu * wa + bv * wb + bw * wc;
                }
            }

            // ── Step 7: Compute λ (per-vertex confidence) ──
            float autoAnchor = anchorDistance;
            if (autoAnchor <= 0f)
            {
                // Use the 75th percentile of actual target→source distances × 2.
                // This adapts to the real gap between meshes instead of source edge length,
                // so dense meshes with tight-fitting clothing anchor most vertices correctly.
                var sortedDist = new float[tgtWeldedCount];
                for (int i = 0; i < tgtWeldedCount; i++)
                    sortedDist[i] = (float)System.Math.Sqrt(sqrDist[i]);
                System.Array.Sort(sortedDist);
                int p75Index = Mathf.Clamp((int)(tgtWeldedCount * 0.75f), 0, tgtWeldedCount - 1);
                float p75Dist = sortedDist[p75Index];
                float mult = anchorAutoMultiplier > 0f ? anchorAutoMultiplier : 2f;
                autoAnchor = p75Dist > 0f ? p75Dist * mult : 0.03f;
                // Never below the floor (2.1.0, twentieth round; the owner, on Airi_Stockings: clothing all within a few
                // millimetres of the body gets an Auto distance of a few millimetres, and a vertex "still only 3mm away from the
                // source" was filled in instead of copying the body's weights).
                if (settings.AnchorAutoFloor > 0f) autoAnchor = Mathf.Max(autoAnchor, settings.AnchorAutoFloor);
            }
            double anchorDistSq = (double)autoAnchor * autoAnchor;

            var lambdas = new double[tgtWeldedCount];

            // Optional visibility filtering
            int[] occluded = null;
            if (visibilityFiltering)
            {
                // Reconstruct closest points from barycentric coords
                var closestPts = new double[tgtWeldedCount * 3];
                for (int i = 0; i < tgtWeldedCount; i++)
                {
                    int fi = faceIndices[i];
                    double bu = baryCoords[i * 3 + 0];
                    double bv = baryCoords[i * 3 + 1];
                    double bw = baryCoords[i * 3 + 2];
                    int va = srcWeldedTris[fi * 3 + 0];
                    int vb = srcWeldedTris[fi * 3 + 1];
                    int vc = srcWeldedTris[fi * 3 + 2];
                    closestPts[i * 3 + 0] = bu * srcFlatVerts[va * 3 + 0] + bv * srcFlatVerts[vb * 3 + 0] + bw * srcFlatVerts[vc * 3 + 0];
                    closestPts[i * 3 + 1] = bu * srcFlatVerts[va * 3 + 1] + bv * srcFlatVerts[vb * 3 + 1] + bw * srcFlatVerts[vc * 3 + 1];
                    closestPts[i * 3 + 2] = bu * srcFlatVerts[va * 3 + 2] + bv * srcFlatVerts[vb * 3 + 2] + bw * srcFlatVerts[vc * 3 + 2];
                }

                if (NativeSolvers.RayMeshOcclusion(
                    tgtFlatVerts, closestPts,
                    srcFlatVerts, srcWeldedCount,
                    srcWeldedTris, srcWeldedTriCount,
                    tgtWeldedCount, 0.95,
                    out occluded))
                {
                    int occCount = 0;
                    for (int i = 0; i < tgtWeldedCount; i++)
                        if (occluded[i] != 0) occCount++;
                    if (occCount > 0 && verbose)
                        BaviLog.Detail($"[Weight Transfer] SP: visibility — {occCount}/{tgtWeldedCount} vertices occluded");
                }
                else
                {
                    Debug.LogWarning("[Weight Transfer] SP: ray occlusion failed, skipping the occlusion check.");
                    occluded = null;
                }
            }

            // Transfer mask → welded space (min across weld group: if any original vert is masked out, welded is masked out)
            bool[] weldedMaskedOut = null;
            if (transferMask != null)
            {
                weldedMaskedOut = new bool[tgtWeldedCount];
                for (int v = 0; v < tgtVertCount; v++)
                {
                    if (transferMask[v] <= 0f)
                        weldedMaskedOut[tgtWeld.OriginalToWelded[v]] = true;
                }
            }

            int anchoredCount = 0;
            // Why each is or is not an anchor, for the viewer (2.1.0, eighteenth round): it only records.
            var reasons = new byte[tgtWeldedCount];
            for (int i = 0; i < tgtWeldedCount; i++)
            {
                if (weldedMaskedOut != null && weldedMaskedOut[i])
                {
                    lambdas[i] = 0.0;
                    reasons[i] = (byte)MatchReason.Mask;
                    continue;
                }
                if (occluded != null && occluded[i] != 0)
                {
                    lambdas[i] = 0.0;
                    reasons[i] = (byte)MatchReason.VisibilityFiltering;
                    continue;
                }
                bool anchored = sqrDist[i] <= anchorDistSq;
                reasons[i] = (byte)(anchored ? MatchReason.Anchor : MatchReason.AnchorDistance);
                lambdas[i] = anchored ? 1.0 : 0.0;
                // Soft anchors (no row in the window since the twentieth round, page 44): full to half the anchor distance, fading to none at it.
                if (anchored && settings.SoftAnchors)
                {
                    lambdas[i] = WeightExperiments.SoftLambda(sqrDist[i], anchorDistSq);
                    anchored = lambdas[i] > 0.0;
                    if (!anchored) reasons[i] = (byte)MatchReason.AnchorDistance;
                }
                if (anchored) anchoredCount++;
            }

            if (verbose)
                BaviLog.Detail($"[Weight Transfer] SP: binary confidence — {anchoredCount}/{tgtWeldedCount} anchored, " +
                          $"{tgtWeldedCount - anchoredCount} free (anchor={autoAnchor:F4}m)");

            // ── The normal check and the tear check (Matching ▸ Surface Projection; Experimental until the twentieth round): matches that are likely wrong are filled in instead ──
            if (settings.NormalCheck || settings.TearCheck)
            {
                int[] experimentTris = RemapTrianglesToWelded(targetTriangles, tgtWeld);
                double[] beforeChecks = (double[])lambdas.Clone();
                int byNormal = settings.NormalCheck
                    ? WeightExperiments.NormalCheck(lambdas, tgtWeldedPos, experimentTris, srcWeldedPos, srcWeldedTris, faceIndices, baryCoords, settings.NormalMaxAngle) : 0;
                for (int i = 0; i < tgtWeldedCount; i++)
                    if (beforeChecks[i] > 0.0 && lambdas[i] <= 0.0) { reasons[i] = (byte)MatchReason.NormalCheck; beforeChecks[i] = 0.0; }
                int byTear = settings.TearCheck
                    ? WeightExperiments.TearCheck(lambdas, tgtWeldedPos, experimentTris, srcWeldedPos, srcWeldedTris, faceIndices, baryCoords, settings.TearMaxStretch) : 0;
                for (int i = 0; i < tgtWeldedCount; i++)
                    if (beforeChecks[i] > 0.0 && lambdas[i] <= 0.0) reasons[i] = (byte)MatchReason.TearCheck;
                if (verbose) BaviLog.Detail($"[Weight Transfer] SP experimental: {byNormal} matches filled in by the normal check, {byTear} by the tear check");
            }

            // ── Step 8: Target mesh Laplacian ──
            int[] tgtWeldedTris = RemapTrianglesToWelded(targetTriangles, tgtWeld);
            int tgtWeldedTriCount = tgtWeldedTris.Length / 3;

            if (tgtWeldedTriCount == 0)
            {
                Debug.LogError("[Weight Transfer] SP: Target has no valid welded triangles.");
                return BuildLockedOnlyWeights(targetExistingWeights, tgtVertCount, targetBoneCount);
            }

            // Force-anchor disconnected islands with no anchored vertices.
            // These get temporary λ=1 so the solver doesn't produce zeros,
            // then post-solve we replace their weights with spatial IDW from
            // nearby naturally-anchored vertices (e.g. ruffle inherits from shirt hem).
            var forceAnchoredMask = new bool[tgtWeldedCount];
            {
                var isAnchored = new bool[tgtWeldedCount];
                for (int i = 0; i < tgtWeldedCount; i++)
                    isAnchored[i] = lambdas[i] > 0.0;

                var islands = IslandDetection.DetectIslands(tgtWeldedTris, tgtWeldedCount, isAnchored);
                int forceCount = 0;
                foreach (var island in islands)
                {
                    if (island.MatchedCount == 0 && island.TotalCount > 0)
                    {
                        foreach (int vi in island.VertexIndices)
                        {
                            lambdas[vi] = 1.0;
                            forceAnchoredMask[vi] = true;
                            reasons[vi] = (byte)MatchReason.NoAnchorOnPart;
                        }
                        forceCount += island.TotalCount;
                    }
                }
                if (forceCount > 0 && verbose)
                    BaviLog.Detail($"[Weight Transfer] SP: force-anchored {forceCount} vertices in unmatched islands (will IDW-replace post-solve)");

                // Scatter welded force-anchored mask to original vertices
                for (int v = 0; v < tgtVertCount; v++)
                {
                    int wi = tgtWeld.OriginalToWelded[v];
                    if (forceAnchoredMask[wi])
                        forceAnchoredVertices[v] = true;
                }
            }

            // Compute target Laplacian
            if (!NativeSolvers.ComputeMeshLaplacian(
                tgtFlatVerts, tgtWeldedCount,
                tgtWeldedTris, tgtWeldedTriCount,
                out var cachedL))
            {
                Debug.LogError("[Weight Transfer] SP: ComputeMeshLaplacian failed.");
                return BuildLockedOnlyWeights(targetExistingWeights, tgtVertCount, targetBoneCount);
            }

            // ── Step 9: Biharmonic solve — factorize once, back-substitute per bone triplet ──
            IntPtr solver = NativeSolvers.CreateSoftBiharmonicSolver(cachedL, lambdas);
            if (solver == IntPtr.Zero)
            {
                Debug.LogError("[Weight Transfer] SP: CreateSoftBiharmonicSolver failed.");
                return BuildLockedOnlyWeights(targetExistingWeights, tgtVertCount, targetBoneCount);
            }

            var tgtWeldedSolved = new float[tgtWeldedCount * nSolveBones];

            try
            {
                // Batch bones in groups of 3 (XYZ channels of the native solver)
                int nBatches = (nSolveBones + 2) / 3;
                for (int batch = 0; batch < nBatches; batch++)
                {
                    int si0 = batch * 3;
                    int si1 = si0 + 1 < nSolveBones ? si0 + 1 : si0;
                    int si2 = si0 + 2 < nSolveBones ? si0 + 2 : si0;

                    var projX = new double[tgtWeldedCount];
                    var projY = new double[tgtWeldedCount];
                    var projZ = new double[tgtWeldedCount];

                    for (int i = 0; i < tgtWeldedCount; i++)
                    {
                        projX[i] = projectedWeights[i * nSolveBones + si0];
                        projY[i] = projectedWeights[i * nSolveBones + si1];
                        projZ[i] = projectedWeights[i * nSolveBones + si2];
                    }

                    if (!NativeSolvers.SolveSoftBiharmonic(
                        solver, projX, projY, projZ,
                        tgtWeldedCount,
                        out Vector3[] result))
                    {
                        Debug.LogWarning($"[Weight Transfer] SP: SolveSoftBiharmonic failed for batch {batch}, using projected weights.");
                        // Fallback: use raw projected weights for this batch
                        for (int i = 0; i < tgtWeldedCount; i++)
                        {
                            tgtWeldedSolved[i * nSolveBones + si0] = (float)projX[i];
                            if (si1 != si0) tgtWeldedSolved[i * nSolveBones + si1] = (float)projY[i];
                            if (si2 != si0) tgtWeldedSolved[i * nSolveBones + si2] = (float)projZ[i];
                        }
                        continue;
                    }

                    // Extract results
                    for (int i = 0; i < tgtWeldedCount; i++)
                    {
                        tgtWeldedSolved[i * nSolveBones + si0] = Mathf.Max(0f, result[i].x);
                        if (si1 != si0)
                            tgtWeldedSolved[i * nSolveBones + si1] = Mathf.Max(0f, result[i].y);
                        if (si2 != si0)
                            tgtWeldedSolved[i * nSolveBones + si2] = Mathf.Max(0f, result[i].z);
                    }
                }

                if (verbose)
                    BaviLog.Detail($"[Weight Transfer] SP: biharmonic solve completed — {nBatches} batches for {nSolveBones} bones");
            }
            finally
            {
                NativeSolvers.FreeSoftBiharmonicSolver(solver);
            }

            // ── Step 9b: IDW replacement for force-anchored islands ──
            // Force-anchored vertices got pinned to body-surface projected weights (wrong).
            // Replace with spatial IDW average from nearby naturally-anchored vertices
            // whose weights are correct (e.g. shirt hem → ruffle).
            {
                int forceCount = 0;
                for (int i = 0; i < tgtWeldedCount; i++)
                    if (forceAnchoredMask[i]) forceCount++;

                if (forceCount > 0)
                {
                    // Build spatial hash grid of non-force-anchored vertices
                    const int K = 8;
                    float idwRadius = autoAnchor * 10f; // generous search radius
                    float cellSize = idwRadius * 0.5f;
                    var grid = new Dictionary<long, List<int>>(tgtWeldedCount, new LongKeyComparer());

                    for (int i = 0; i < tgtWeldedCount; i++)
                    {
                        if (forceAnchoredMask[i]) continue;
                        Vector3 p = tgtWeldedPos[i];
                        long key = SpatialHash(p, cellSize);
                        if (!grid.TryGetValue(key, out var list))
                        {
                            list = new List<int>();
                            grid[key] = list;
                        }
                        list.Add(i);
                    }

                    int replacedCount = 0;
                    float idwRadiusSq = idwRadius * idwRadius;

                    for (int i = 0; i < tgtWeldedCount; i++)
                    {
                        if (!forceAnchoredMask[i]) continue;

                        Vector3 pos = tgtWeldedPos[i];

                        // Find K nearest non-force-anchored vertices via expanding grid search
                        var nearest = new (int idx, float distSq)[K];
                        for (int j = 0; j < K; j++) nearest[j] = (-1, float.MaxValue);
                        int found = 0;

                        int bx = Mathf.FloorToInt(pos.x / cellSize);
                        int by = Mathf.FloorToInt(pos.y / cellSize);
                        int bz = Mathf.FloorToInt(pos.z / cellSize);

                        for (int r = 0; r <= 20 && found < K; r++)
                        {
                            for (int dx = -r; dx <= r; dx++)
                            for (int dy = -r; dy <= r; dy++)
                            for (int dz = -r; dz <= r; dz++)
                            {
                                if (r > 0 && Mathf.Abs(dx) < r && Mathf.Abs(dy) < r && Mathf.Abs(dz) < r)
                                    continue;

                                long key = ((long)((bx + dx) & 0x1FFFFF))
                                         | ((long)((by + dy) & 0x1FFFFF) << 21)
                                         | ((long)((bz + dz) & 0x1FFFFF) << 42);
                                if (!grid.TryGetValue(key, out var cell)) continue;

                                for (int ci = 0; ci < cell.Count; ci++)
                                {
                                    int gi = cell[ci];
                                    float dSq = (tgtWeldedPos[gi] - pos).sqrMagnitude;
                                    if (dSq > idwRadiusSq) continue;

                                    int farthest = 0;
                                    for (int j = 1; j < K; j++)
                                        if (nearest[j].distSq > nearest[farthest].distSq)
                                            farthest = j;

                                    if (dSq < nearest[farthest].distSq)
                                    {
                                        nearest[farthest] = (gi, dSq);
                                        found = Mathf.Min(found + 1, K);
                                    }
                                }
                            }

                            if (found >= K) break;
                        }

                        if (found == 0) continue; // no neighbors found, keep solver result

                        // IDW weighting (1/d²)
                        float totalW = 0f;
                        int off = i * nSolveBones;
                        var tempWeights = new float[nSolveBones];

                        for (int j = 0; j < K; j++)
                        {
                            if (nearest[j].idx < 0) continue;
                            float w = (nearest[j].distSq > 1e-12f) ? 1f / nearest[j].distSq : 1e6f;
                            totalW += w;
                            int nOff = nearest[j].idx * nSolveBones;
                            for (int si = 0; si < nSolveBones; si++)
                                tempWeights[si] += w * tgtWeldedSolved[nOff + si];
                        }

                        if (totalW > 1e-12f)
                        {
                            float inv = 1f / totalW;
                            for (int si = 0; si < nSolveBones; si++)
                                tgtWeldedSolved[off + si] = Mathf.Max(0f, tempWeights[si] * inv);
                            replacedCount++;
                        }
                    }

                    if (verbose)
                        BaviLog.Detail($"[Weight Transfer] SP: IDW-replaced {replacedCount}/{forceCount} force-anchored island vertices from nearby solved weights");
                }
            }

            // ── Step 10: Normalize welded results per vertex ──
            // A row whose sum is below EmptyRow is empty (2.1.0, glove-finger build, page 45): where every bone the body weighs
            // there is locked, only float leftovers (denormals) remain, and 1 / sum was infinite, so the row became NaN and
            // Weight smoothing spread it. Empty, the post-process fills it from the vertex's own weights.
            int emptied = 0;
            for (int i = 0; i < tgtWeldedCount; i++)
            {
                float sum = 0f;
                int off = i * nSolveBones;
                for (int si = 0; si < nSolveBones; si++)
                    sum += tgtWeldedSolved[off + si];
                if (!(sum > WeightHeatSolver.EmptyRow))
                {
                    if (sum != 0f) emptied++;
                    for (int si = 0; si < nSolveBones; si++) tgtWeldedSolved[off + si] = 0f;
                }
                else if (Mathf.Abs(sum - 1f) > 1e-6f)
                {
                    float inv = 1f / sum;
                    for (int si = 0; si < nSolveBones; si++)
                        tgtWeldedSolved[off + si] *= inv;
                }
            }
            if (emptied > 0 && verbose)
                BaviLog.Detail($"[Weight Transfer] SP: {emptied} welded vertices with only float leftovers on the solved bones: treated as empty");

            // ── Weight smoothing ▸ Smooth filled-in vertices: the filled-in vertices and a band round them (the paper's optional smoothing) ──
            if (settings.SmoothFilledIn)
            {
                int smoothed = WeightExperiments.SmoothFilled(tgtWeldedSolved, nSolveBones, tgtWeldedPos, tgtWeldedTris, lambdas,
                    forceAnchoredMask, weldedMaskedOut, autoAnchor);
                if (verbose) BaviLog.Detail($"[Weight Transfer] SP experimental: smoothed {smoothed} filled-in and nearby vertices");
            }

            // ── Step 11: Shared post-processing (same as heat solver) ──
            // Proximity blend, smoothing, cross-side suppression, mirror smoothing,
            // unweld, PostProcess (preserved re-injection + normalization)

            // ── Cache visualization data (unweld from welded → original vertex space) ──
            {
                var vizDistances = new float[tgtVertCount];
                var vizLambdas = new float[tgtVertCount];
                var vizReasons = new byte[tgtVertCount];
                int[] vizOccluded = occluded != null ? new int[tgtVertCount] : null;
                for (int v = 0; v < tgtVertCount; v++)
                {
                    int wi = tgtWeld.OriginalToWelded[v];
                    vizDistances[v] = (float)System.Math.Sqrt(sqrDist[wi]);
                    vizLambdas[v] = (float)lambdas[wi];
                    vizReasons[v] = reasons[wi];
                    if (vizOccluded != null)
                        vizOccluded[v] = occluded[wi];
                }
                VisualizationData.Store(targetRendererInstanceId, new VisualizationData
                {
                    SurfaceDistances = vizDistances,
                    Lambdas = vizLambdas,
                    ForceAnchored = forceAnchoredVertices,
                    MatchReasons = vizReasons,
                    Occluded = vizOccluded,
                    AnchorDistanceThreshold = autoAnchor,
                    VertexCount = tgtVertCount
                });
            }

            return WeightPostProcessor.Apply(
                tgtWeldedSolved, tgtWeldedPos, tgtWeldedCount,
                tgtWeld, tgtVertCount,
                nSolveBones, solveBoneToTarget,
                targetBoneCount, preservedBones,
                targetExistingWeights, transferMask,
                settings, sourceWorldPositions, sourceTriangles,
                srcRemapped, srcWeldedWeights, srcWeldedPos, srcWeldedCount,
                targetTriangles, targetBindPoses, boneMapping, sourceWeights);
        }

        // ── Helpers ──

        private static float[] BuildLockedOnlyWeights(
            DenseWeightData existingWeights, int vertexCount, int boneCount)
        {
            var weights = new float[vertexCount * boneCount];
            if (existingWeights != null)
            {
                int existBoneCount = Mathf.Min(boneCount, existingWeights.BoneCount);
                for (int v = 0; v < vertexCount; v++)
                    for (int b = 0; b < existBoneCount; b++)
                        weights[v * boneCount + b] = existingWeights.GetWeight(v, b);
            }
            return weights;
        }

        private static int[] RemapTrianglesToWelded(int[] originalTris, WeldMap weldMap)
        {
            var weldedTris = new List<int>();
            for (int i = 0; i < originalTris.Length; i += 3)
            {
                int a = weldMap.OriginalToWelded[originalTris[i]];
                int b = weldMap.OriginalToWelded[originalTris[i + 1]];
                int c = weldMap.OriginalToWelded[originalTris[i + 2]];
                if (a == b || b == c || a == c) continue;
                weldedTris.Add(a);
                weldedTris.Add(b);
                weldedTris.Add(c);
            }
            return weldedTris.ToArray();
        }

        private static float ComputeAverageEdgeLength(Vector3[] verts, int[] tris)
        {
            int triCount = tris.Length / 3;
            if (triCount == 0) return 0.01f;

            double sum = 0;
            for (int t = 0; t < triCount; t++)
            {
                Vector3 v0 = verts[tris[t * 3]];
                Vector3 v1 = verts[tris[t * 3 + 1]];
                Vector3 v2 = verts[tris[t * 3 + 2]];
                sum += (v1 - v0).magnitude + (v2 - v1).magnitude + (v2 - v0).magnitude;
            }
            return (float)(sum / (triCount * 3));
        }

        private static long SpatialHash(Vector3 p, float cellSize)
        {
            int x = Mathf.FloorToInt(p.x / cellSize);
            int y = Mathf.FloorToInt(p.y / cellSize);
            int z = Mathf.FloorToInt(p.z / cellSize);
            return ((long)(x & 0x1FFFFF))
                 | ((long)(y & 0x1FFFFF) << 21)
                 | ((long)(z & 0x1FFFFF) << 42);
        }
    }
}
