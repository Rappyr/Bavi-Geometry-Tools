using BaviGeometry.Common;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// Shared post-processing pipeline for weight transfer solvers.
    /// Applies proximity blend, smoothing, cross-side suppression, mirror smoothing,
    /// unwelding, and preserved bone re-injection + normalization.
    /// Used by both WeightHeatSolver and SurfaceProjectionWeightSolver.
    /// </summary>
    public static class WeightPostProcessor
    {
        /// <summary>
        /// Apply the full post-processing chain to welded solved weights and return
        /// the final flat weight array [tgtVertCount × targetBoneCount].
        /// </summary>
        public static float[] Apply(
            float[] tgtWeldedSolved,
            Vector3[] tgtWeldedPos,
            int tgtWeldedCount,
            WeldMap tgtWeld,
            int tgtVertCount,
            int nSolveBones,
            int[] solveBoneToTarget,
            int targetBoneCount,
            PreservedBoneInfo preservedBones,
            DenseWeightData targetExistingWeights,
            float[] transferMask,
            WeightInpaintingSettings settings,
            Vector3[] sourceWorldPositions,
            int[] sourceTriangles,
            float[] srcRemapped,
            float[] srcWeldedWeights,
            Vector3[] srcWeldedPos,
            int srcWeldedCount,
            int[] targetTriangles,
            Matrix4x4[] targetBindPoses,
            BoneMappingResult boneMapping,
            DenseWeightData sourceWeights)
        {
            // ── Proximity blend ──
            if (settings.ProximityBlendEnabled)
            {
                if (settings.ProximityBlendMode == ProximityBlendMode.NearestFaceInterpolated
                    && sourceTriangles != null && sourceTriangles.Length >= 3)
                {
                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore1 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                    WeightHeatSolver.ProximityBlendFaceInterpolated(
                        tgtWeldedSolved, tgtWeldedPos, tgtWeldedCount,
                        srcRemapped, sourceWorldPositions, sourceTriangles,
                        targetBoneCount, solveBoneToTarget, nSolveBones,
                        settings.ProximityCloseThreshold, settings.ProximityFarThreshold);
                    settings.Steps?.Record(WeightStep.Proximity, stepBefore1, tgtWeldedSolved, nSolveBones, tgtWeld);
                }
                else
                {
                    // Convert srcWeldedWeights float[] to double[] for NearestVertex API
                    var srcWeldedWeightsD = new double[srcWeldedWeights.Length];
                    for (int i = 0; i < srcWeldedWeights.Length; i++)
                        srcWeldedWeightsD[i] = srcWeldedWeights[i];

                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore2 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                    WeightHeatSolver.ProximityBlendNearestVertex(
                        tgtWeldedSolved, tgtWeldedPos, tgtWeldedCount,
                        srcWeldedWeightsD, srcWeldedPos, srcWeldedCount,
                        nSolveBones, settings.ProximityCloseThreshold,
                        settings.ProximityFarThreshold);
                    settings.Steps?.Record(WeightStep.Proximity, stepBefore2, tgtWeldedSolved, nSolveBones, tgtWeld);
                }
            }

            // ── Compute per-vertex distance to source surface (for distance-limited smoothing, and since 2.1.0's twenty-first
            //    round for Center smoothing's second pass, the owner: "a distance limit to the second pass ... that falls off") ──
            float[] smoothingScalePerVertex = null;
            float[] sourceDistances = null;
            bool secondPassFalloff = settings.MirrorSmoothingEnabled && settings.CentrePassEnabled && settings.CentrePassDistanceLimit > 0f;
            if ((settings.SmoothingEnabled && settings.SmoothingDistanceLimit > 0f) || secondPassFalloff)
            {
                var distBvh = (sourceTriangles != null && sourceTriangles.Length >= 3)
                    ? new BVHTree(sourceWorldPositions, sourceTriangles) : null;
                var distances = new float[tgtWeldedCount];

                if (distBvh != null)
                {
                    Parallel.For(0, tgtWeldedCount, vi =>
                    {
                        BVHHit hit = distBvh.FindClosest(tgtWeldedPos[vi]);
                        distances[vi] = hit.Valid ? hit.Distance : float.MaxValue;
                    });
                }
                else
                {
                    Parallel.For(0, tgtWeldedCount, vi =>
                    {
                        float minDistSq = float.MaxValue;
                        for (int si = 0; si < srcWeldedCount; si++)
                        {
                            float d = (tgtWeldedPos[vi] - srcWeldedPos[si]).sqrMagnitude;
                            if (d < minDistSq) minDistSq = d;
                        }
                        distances[vi] = Mathf.Sqrt(minDistSq);
                    });
                }

                sourceDistances = distances;
                if (settings.SmoothingEnabled && settings.SmoothingDistanceLimit > 0f)
                {
                    float limit = settings.SmoothingDistanceLimit;
                    smoothingScalePerVertex = new float[tgtWeldedCount];
                    for (int vi = 0; vi < tgtWeldedCount; vi++)
                        smoothingScalePerVertex[vi] = Mathf.Clamp01(distances[vi] / limit);
                }
            }

            // ── Build welded target adjacency ──
            MeshAdjacency weldedAdjacency = null;
            bool needTopologyAdj = settings.CrossSideSuppressionEnabled
                || (settings.SmoothingEnabled && settings.SmoothingMode == SmoothingMode.Topology);
            if (needTopologyAdj && targetTriangles != null && targetTriangles.Length >= 3)
            {
                int[] weldedTris = new int[targetTriangles.Length];
                for (int i = 0; i < targetTriangles.Length; i++)
                    weldedTris[i] = tgtWeld.OriginalToWelded[targetTriangles[i]];
                weldedAdjacency = new MeshAdjacency(weldedTris, tgtWeldedCount);
            }

            // ── Smooth-across-mask pre-fill ──
            // When SmoothAcrossMask is enabled, pre-fill the masked-region welded
            // vertices in tgtWeldedSolved with the target's existing bone weights
            // (projected onto the solve-bone subset). Smoothing then averages real
            // values on both sides of the mask boundary instead of mixing real
            // solver output with zeros / noise from the masked side. The unweld
            // step still locks fully-masked verts to their existing weights, but
            // unmasked verts near the boundary inherit a softened transition.
            if (settings.SmoothAcrossMask
                && transferMask != null
                && targetExistingWeights != null
                && settings.SmoothingEnabled
                && settings.SmoothingIterations > 0)
            {
                // Compute average mask per welded vertex.
                var weldedMaskAvg = new float[tgtWeldedCount];
                var weldedGroupCount = new int[tgtWeldedCount];
                for (int v = 0; v < tgtVertCount; v++)
                {
                    int wi = tgtWeld.OriginalToWelded[v];
                    weldedMaskAvg[wi] += transferMask[v];
                    weldedGroupCount[wi]++;
                }
                int existBoneCount = Mathf.Min(targetBoneCount, targetExistingWeights.BoneCount);
                int prefilled = 0;
                for (int wi = 0; wi < tgtWeldedCount; wi++)
                {
                    if (weldedGroupCount[wi] <= 0) continue;
                    float avg = weldedMaskAvg[wi] / weldedGroupCount[wi];
                    if (avg >= 0.5f) continue; // mostly transferable — leave solver output

                    // Find a representative original vertex for this welded group
                    // and use its existing weights. (All members share weld position;
                    // their existing weights typically agree, so any member works.)
                    int[] originals = tgtWeld.WeldedToOriginal[wi];
                    if (originals == null || originals.Length == 0) continue;
                    int v = originals[0];

                    int wOff = wi * nSolveBones;
                    for (int si = 0; si < nSolveBones; si++)
                    {
                        int tgtBone = solveBoneToTarget[si];
                        tgtWeldedSolved[wOff + si] = (tgtBone < existBoneCount)
                            ? targetExistingWeights.GetWeight(v, tgtBone) : 0f;
                    }
                    prefilled++;
                }
                if (prefilled > 0)
                    BaviLog.Detail($"[Weight Transfer] SmoothAcrossMask: pre-filled {prefilled}/{tgtWeldedCount} welded verts from existing weights before smoothing.");
            }

            // ── Weight smoothing ──
            if (settings.SmoothingEnabled && settings.SmoothingIterations > 0)
            {
                if (settings.SmoothingMode == SmoothingMode.Spatial)
                {
                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore3 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                    WeightHeatSolver.SmoothWeightsSpatial(
                        tgtWeldedSolved, tgtWeldedPos, tgtWeldedCount, nSolveBones,
                        settings.SpatialSmoothRadius, settings.SmoothingIterations,
                        settings.SmoothingStrength, smoothingScalePerVertex);
                    settings.Steps?.Record(WeightStep.Smoothing, stepBefore3, tgtWeldedSolved, nSolveBones, tgtWeld);
                }
                else if (weldedAdjacency != null)
                {
                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore4 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                    WeightHeatSolver.SmoothWeights(
                        tgtWeldedSolved, tgtWeldedCount, nSolveBones,
                        weldedAdjacency, settings.SmoothingIterations,
                        settings.SmoothingStrength, smoothingScalePerVertex);
                    settings.Steps?.Record(WeightStep.Smoothing, stepBefore4, tgtWeldedSolved, nSolveBones, tgtWeld);
                }
            }

            // ── Cross-side suppression ──
            BoneSide[] allBoneSides = null;
            float[] neighborhoodX = null;
            float[] sideShare = null;   // W-9: the part of each vertex's surround on its side
            if (settings.CrossSideSuppressionEnabled && weldedAdjacency != null && targetBindPoses != null)
            {
                allBoneSides = WeightHeatSolver.ClassifyBoneSides(
                    targetBindPoses, targetBoneCount, settings.CrossSideBoneCenterThreshold, settings.SideScaleX);

                var solveBoneSides = new BoneSide[nSolveBones];
                for (int si = 0; si < nSolveBones; si++)
                    solveBoneSides[si] = allBoneSides[solveBoneToTarget[si]];

                // Left and right are asked in the mesh's own space, as the bones' sides are (2.1.0).
                sideShare = new float[tgtWeldedCount];
                neighborhoodX = WeightHeatSolver.ComputeNeighborhoodXGeodesic(
                    WeightHeatSolver.WeldedSidePositions(settings, tgtWeldedPos, tgtWeld), tgtWeldedCount, weldedAdjacency,
                    settings.CrossSideSampleRadius, sideShare);

                // The viewer's record of what this step changed (2.1.0): it only reads.
                float[] stepBefore5 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                WeightHeatSolver.SuppressCrossSideWeights(
                    tgtWeldedSolved, neighborhoodX, tgtWeldedCount,
                    nSolveBones, solveBoneSides, settings.CrossSideCenterWidth,
                    boneMapping, targetExistingWeights, solveBoneToTarget, sideShare);
                settings.Steps?.Record(WeightStep.CrossSide, stepBefore5, tgtWeldedSolved, nSolveBones, tgtWeld);
            }

            // ── Center smoothing, its first pass (code: mirror smoothing) ──
            if (settings.MirrorSmoothingEnabled && settings.MirrorSmoothingStrength > 0f)
            {
                if (allBoneSides == null && targetBindPoses != null)
                    allBoneSides = WeightHeatSolver.ClassifyBoneSides(
                        targetBindPoses, targetBoneCount, settings.CrossSideBoneCenterThreshold, settings.SideScaleX);

                var mirrorSolveSides = new BoneSide[nSolveBones];
                if (allBoneSides != null)
                    for (int si = 0; si < nSolveBones; si++)
                        mirrorSolveSides[si] = allBoneSides[solveBoneToTarget[si]];

                var solveBoneNames = new string[nSolveBones];
                for (int si = 0; si < nSolveBones; si++)
                {
                    int tgtBone = solveBoneToTarget[si];
                    if (targetExistingWeights != null && targetExistingWeights.BoneNames != null
                        && tgtBone < targetExistingWeights.BoneNames.Length)
                        solveBoneNames[si] = targetExistingWeights.BoneNames[tgtBone];
                    else
                        solveBoneNames[si] = $"bone{tgtBone}";
                }
                var solveBoneMirrorMap = WeightHeatSolver.BuildBoneMirrorMap(solveBoneNames);

                // The viewer's record of what this step changed (2.1.0): it only reads.
                float[] stepBefore6 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                WeightHeatSolver.MirrorSmoothWeights(
                    tgtWeldedSolved, WeightHeatSolver.WeldedSidePositions(settings, tgtWeldedPos, tgtWeld), tgtWeldedCount,
                    nSolveBones, allBoneSides != null ? mirrorSolveSides : null, solveBoneMirrorMap,
                    settings.MirrorTolerance, settings.MirrorSmoothingStrength, settings.MirrorReach);
                settings.Steps?.Record(WeightStep.Mirror, stepBefore6, tgtWeldedSolved, nSolveBones, tgtWeld);

                // Re-apply cross-side suppression after mirror smoothing
                if (settings.CrossSideSuppressionEnabled && neighborhoodX != null)
                {
                    var solveBoneSides = new BoneSide[nSolveBones];
                    for (int si = 0; si < nSolveBones; si++)
                        solveBoneSides[si] = allBoneSides[solveBoneToTarget[si]];

                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore7 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                    WeightHeatSolver.SuppressCrossSideWeights(
                        tgtWeldedSolved, neighborhoodX, tgtWeldedCount,
                        nSolveBones, solveBoneSides, settings.CrossSideCenterWidth,
                        boneMapping, targetExistingWeights, solveBoneToTarget, sideShare);
                    settings.Steps?.Record(WeightStep.CrossSide, stepBefore7, tgtWeldedSolved, nSolveBones, tgtWeld);
                }
            }

            // ── Center smoothing ▸ Second pass in a region (2.1.0; code: centre pass): after the cross-side suppression that follows the first pass, which
            //    would take back the weight it lets cross the centre ──
            if (settings.MirrorSmoothingEnabled && settings.CentrePassEnabled)
            {
                Vector3[] centreSide = WeightHeatSolver.WeldedSidePositions(settings, tgtWeldedPos, tgtWeld);
                float[] centreRegion = WeightHeatSolver.CentrePassRegionOf(settings, tgtWeldedSolved, centreSide, tgtWeldedCount, nSolveBones,
                    solveBoneToTarget, targetExistingWeights, tgtWeld);
                float[] stepBeforeCentre = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                int centreMoved = WeightHeatSolver.CentreSmoothWeights(tgtWeldedSolved, centreSide, tgtWeldedCount, nSolveBones, centreRegion,
                    settings.CentrePassReach, settings.CentrePassRadius, settings.CentrePassPasses, settings.CentrePassStrength, out settings.CentrePassAmount,
                    WeightHeatSolver.DistanceFalloff(sourceDistances, settings.CentrePassDistanceLimit));
                settings.Steps?.Record(WeightStep.CentrePass, stepBeforeCentre, tgtWeldedSolved, nSolveBones, tgtWeld);
                if (centreRegion == null)
                    BaviLog.Detail($"[Weight Transfer] Center smoothing's second pass found no region on '{settings.TargetName}': " +
                                     (settings.CentrePassRegion == CentreRegion.VertexGroup ? "it has no such mask group" : "no bone with those words has weight on it") +
                                     "; nothing smoothed there (expected on most meshes: shoes, a hat).");
                else BaviLog.Detail($"[Weight Transfer] Center smoothing, second pass: {centreMoved} welded vertices within {settings.CentrePassReach:0.###} m of the center.");
            }

            // ── Unweld — scatter welded results to all target vertices ──
            var fullWeights = new float[tgtVertCount * targetBoneCount];

            PreservedBoneInfo lockInfo = (settings.PreservedBoneMode == PreservedBoneMode.PreserveAllWeights)
                ? preservedBones : new PreservedBoneInfo();
            bool[] isLocked = WeightHeatSolver.ClassifyLockedVertices(
                tgtVertCount, targetBoneCount, targetExistingWeights,
                lockInfo, transferMask);

            for (int v = 0; v < tgtVertCount; v++)
            {
                int offset = v * targetBoneCount;

                if (isLocked[v])
                {
                    if (targetExistingWeights != null)
                    {
                        int existBoneCount = Mathf.Min(targetBoneCount, targetExistingWeights.BoneCount);
                        for (int b = 0; b < existBoneCount; b++)
                            fullWeights[offset + b] = targetExistingWeights.GetWeight(v, b);
                    }
                    continue;
                }

                int wi = tgtWeld.OriginalToWelded[v];

                // Soft-mask blend: when transferMask[v] is in (0, 1), lerp between
                // the target's existing weights (preserve) and the freshly solved
                // weights (transfer). mask=1 → pure solved, mask=0 already handled
                // above as "isLocked". Without a mask we treat every non-locked
                // vertex as a full transfer (t = 1).
                float t = 1f;
                if (transferMask != null)
                    t = Mathf.Clamp01(transferMask[v]);
                bool useBlend = transferMask != null && t < 0.999f && targetExistingWeights != null;

                if (useBlend)
                {
                    int existBoneCount = Mathf.Min(targetBoneCount, targetExistingWeights.BoneCount);
                    for (int b = 0; b < existBoneCount; b++)
                        fullWeights[offset + b] = targetExistingWeights.GetWeight(v, b) * (1f - t);
                    for (int si = 0; si < nSolveBones; si++)
                    {
                        int tgtBone = solveBoneToTarget[si];
                        fullWeights[offset + tgtBone] += tgtWeldedSolved[wi * nSolveBones + si] * t;
                    }
                }
                else
                {
                    for (int si = 0; si < nSolveBones; si++)
                    {
                        int tgtBone = solveBoneToTarget[si];
                        fullWeights[offset + tgtBone] = tgtWeldedSolved[wi * nSolveBones + si];
                    }
                }
            }

            // ── PostProcess: re-inject preserved bone weights + normalize ──
            PreservedBoneInfo postProcessInfo = (settings.PreservedBoneMode == PreservedBoneMode.Disabled)
                ? new PreservedBoneInfo() : preservedBones;
            WeightHeatSolver.PostProcess(fullWeights, targetExistingWeights, postProcessInfo,
                tgtVertCount, targetBoneCount, isLocked, settings.MinWeight);

            // ── Post-solve smoothing including preserved bones ──
            if (settings.SmoothPreservedBones && settings.SmoothingEnabled && settings.SmoothingIterations > 0)
            {
                var weldedFull = new float[tgtWeldedCount * targetBoneCount];
                var weldGroupCounts = new int[tgtWeldedCount];
                for (int v = 0; v < tgtVertCount; v++)
                {
                    if (isLocked[v]) continue;
                    int wi = tgtWeld.OriginalToWelded[v];
                    int srcOff = v * targetBoneCount;
                    int dstOff = wi * targetBoneCount;
                    for (int b = 0; b < targetBoneCount; b++)
                        weldedFull[dstOff + b] += fullWeights[srcOff + b];
                    weldGroupCounts[wi]++;
                }
                for (int wi = 0; wi < tgtWeldedCount; wi++)
                {
                    if (weldGroupCounts[wi] <= 0) continue;
                    float inv = 1f / weldGroupCounts[wi];
                    int off = wi * targetBoneCount;
                    for (int b = 0; b < targetBoneCount; b++)
                        weldedFull[off + b] *= inv;
                }

                if (settings.SmoothingMode == SmoothingMode.Spatial)
                {
                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore8 = settings.Steps != null ? WeightStepRecord.Before(weldedFull) : null;
                    WeightHeatSolver.SmoothWeightsSpatialPreserved(
                        weldedFull, tgtWeldedPos, tgtWeldedCount, targetBoneCount,
                        settings.SpatialSmoothRadius, settings.SmoothingIterations,
                        settings.SmoothingStrength, preservedBones.LockedBoneIndices,
                        smoothingScalePerVertex);
                    settings.Steps?.Record(WeightStep.Smoothing, stepBefore8, weldedFull, targetBoneCount, tgtWeld);
                }
                else
                {
                    if (weldedAdjacency == null && targetTriangles != null && targetTriangles.Length >= 3)
                    {
                        int[] weldedTris2 = new int[targetTriangles.Length];
                        for (int i = 0; i < targetTriangles.Length; i++)
                            weldedTris2[i] = tgtWeld.OriginalToWelded[targetTriangles[i]];
                        weldedAdjacency = new MeshAdjacency(weldedTris2, tgtWeldedCount);
                    }
                    if (weldedAdjacency != null)
                    {
                        // The viewer's record of what this step changed (2.1.0): it only reads.
                        float[] stepBefore9 = settings.Steps != null ? WeightStepRecord.Before(weldedFull) : null;
                        WeightHeatSolver.SmoothWeightsPreserved(
                            weldedFull, tgtWeldedCount, targetBoneCount,
                            weldedAdjacency, settings.SmoothingIterations,
                            settings.SmoothingStrength, preservedBones.LockedBoneIndices,
                            smoothingScalePerVertex);
                        settings.Steps?.Record(WeightStep.Smoothing, stepBefore9, weldedFull, targetBoneCount, tgtWeld);
                    }
                }

                // Apply cross-side suppression to smoothed full weights
                if (settings.CrossSideSuppressionEnabled && neighborhoodX != null && allBoneSides != null)
                {
                    var identityMap = new int[targetBoneCount];
                    for (int i = 0; i < targetBoneCount; i++) identityMap[i] = i;
                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore10 = settings.Steps != null ? WeightStepRecord.Before(weldedFull) : null;
                    float[] beforeCentreKeep = settings.CentrePassAmount != null ? (float[])weldedFull.Clone() : null;
                    WeightHeatSolver.SuppressCrossSideWeights(
                        weldedFull, neighborhoodX, tgtWeldedCount,
                        targetBoneCount, allBoneSides, settings.CrossSideCenterWidth,
                        boneMapping, targetExistingWeights, identityMap, sideShare);
                    // What the centre pass moved stays moved (a review: this suppression took its work back).
                    WeightHeatSolver.KeepCentrePass(weldedFull, beforeCentreKeep, settings.CentrePassAmount, tgtWeldedCount, targetBoneCount);
                    settings.Steps?.Record(WeightStep.CrossSide, stepBefore10, weldedFull, targetBoneCount, tgtWeld);
                }

                // Scatter smoothed welded weights back
                for (int v = 0; v < tgtVertCount; v++)
                {
                    if (isLocked[v]) continue;
                    int wi = tgtWeld.OriginalToWelded[v];
                    System.Array.Copy(weldedFull, wi * targetBoneCount, fullWeights, v * targetBoneCount, targetBoneCount);
                }

                // Re-normalize
                for (int v = 0; v < tgtVertCount; v++)
                {
                    if (isLocked[v]) continue;
                    int off = v * targetBoneCount;
                    float sum = 0f;
                    for (int b = 0; b < targetBoneCount; b++)
                    {
                        if (fullWeights[off + b] < 0f) fullWeights[off + b] = 0f;
                        sum += fullWeights[off + b];
                    }
                    if (sum > WeightHeatSolver.EmptyRow && Mathf.Abs(sum - 1f) > 1e-6f)
                    {
                        float inv = 1f / sum;
                        for (int b = 0; b < targetBoneCount; b++)
                            fullWeights[off + b] *= inv;
                    }
                }

                // Matching ▸ Lock's bones back as the outfit has them (this pass smoothed them with the unmatched ones).
                WeightHeatSolver.Relock(fullWeights, targetExistingWeights, preservedBones, tgtVertCount, targetBoneCount, isLocked, settings.MinWeight);
            }

            // ── The smooth four-bone limit (no row in the window since the twentieth round, page 44): the first dropped bone's weight taken off the kept ones ──
            if (settings.SmoothFourBoneLimit)
                WeightExperiments.ContinuousCut(fullWeights, tgtVertCount, targetBoneCount, preservedBones?.LockedBoneIndices, isLocked);

            return fullWeights;
        }
    }
}
