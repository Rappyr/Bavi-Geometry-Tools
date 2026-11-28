using BaviGeometry.Common;
using BaviGeometry.Native;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    public enum ProximityBlendMode
    {
        /// <summary>Copy weights from the single nearest source vertex. Fast but can produce jagged seams.</summary>
        NearestVertex,
        /// <summary>Project onto nearest source triangle and interpolate weights via barycentric coords. Smooth, matches Blender's "Nearest Face Interpolated".</summary>
        NearestFaceInterpolated
    }

    public enum BoneSide { Left, Center, Right }

    public enum SmoothingMode
    {
        /// <summary>Smooth along mesh topology edges only. Fast, good for single continuous meshes.</summary>
        Topology,
        /// <summary>Smooth using spatial proximity (3D hash grid). Works across disconnected/layered parts.</summary>
        Spatial
    }

    /// <summary>
    /// Settings for weight transfer using the heat solver.
    /// </summary>
    public class WeightInpaintingSettings
    {
        public int NNeighbors = 100;
        public double TCoef = 10.0;

        /// <summary>Minimum weight to keep per bone. Below this, weight is zeroed.</summary>
        public float MinWeight = 0.001f;

        // ── Proximity Blend ──
        /// <summary>Enable distance-based blending between nearest-source direct copy and heat-solved weights.</summary>
        public bool ProximityBlendEnabled = true;

        /// <summary>How to compute the "close" weights for proximity blending.</summary>
        public ProximityBlendMode ProximityBlendMode = ProximityBlendMode.NearestFaceInterpolated;

        /// <summary>Below this distance, use 100% nearest-source weights (direct copy).</summary>
        public float ProximityCloseThreshold = 0.005f;

        /// <summary>Above this distance, use 100% heat-solved weights. Between close and far, linearly blend.</summary>
        public float ProximityFarThreshold = 0.05f;

        // ── Cross-Side Suppression ──
        /// <summary>Suppress bone weights that bleed across the X=0 center plane.</summary>
        public bool CrossSideSuppressionEnabled = true;

        /// <summary>Half-width of the center safe zone (meters). Vertices within this distance of X=0 are not suppressed.</summary>
        public float CrossSideCenterWidth = 0.005f;

        /// <summary>Bone center threshold (meters). Bones with |X| below this are classified as Center and never suppressed.</summary>
        public float CrossSideBoneCenterThreshold = 0.01f;

        /// <summary>Geodesic sample radius (meters). Connected vertices within this surface distance are averaged to determine vertex side.</summary>
        public float CrossSideSampleRadius = 0.15f;

        /// <summary>
        /// WHERE LEFT AND RIGHT ARE ASKED (2.1.0). The target's vertices in its own mesh space, scaled to metres per axis
        /// (one per vertex of the mesh, not welded), for the left/right check and mirror smoothing. A bone's side is read
        /// from its bind pose, which is in mesh space; the vertices were read where the transfer matched them, which in
        /// Baked Pose is the scene. An avatar standing at x = -0.6 then had every vertex "right" of x = 0, and the left
        /// bones' weights were removed everywhere. Side is a question about the mesh, so both are asked in the mesh.
        /// Null: the matching positions (as before; a caller that passes mesh-space positions).
        /// </summary>
        public Vector3[] SidePositions;

        /// <summary>The length of the mesh's X axis in metres (the scale <see cref="SidePositions"/> was given), so a bone's side is read in the same units.</summary>
        public float SideScaleX = 1f;

        // ── Center smoothing ▸ Second pass in a region (2.1.0, fifteenth round as "Smooth across the center"; named in the
        //    twentieth round; CentreSmoothWeights). The window's and the request's defaults are on; these stay off, so a
        //    solver test sets what it measures. ──
        public bool CentrePassEnabled;
        public CentreRegion CentrePassRegion = CentreRegion.Bones;
        /// <summary>The words a region bone's name holds (Bones), any of them, capitals ignored.</summary>
        public string[] CentrePassBoneWords;
        /// <summary>The vertex group's amount per vertex of the mesh (Vertex group), or null when the mesh has no such group.</summary>
        public float[] CentrePassGroupWeights;
        public float CentrePassReach = 0.05f;
        public float CentrePassRadius = 0.03f;
        public float CentrePassStrength = 0.5f;
        public int CentrePassPasses = 2;
        public float CentrePassWiden = 0.03f;
        /// <summary>The second pass grows from none on the source to full at this distance from it (0: the same everywhere).</summary>
        public float CentrePassDistanceLimit;
        // The match checks and the fill smoothing (WeightExperiments; core settings since the twentieth round, each its own
        // switch), and the two with no row in the window (soft anchors, the four-bone limit).
        /// <summary>Auto's anchor distance is never below this (metres; 0: no floor). Surface Projection only.</summary>
        public float AnchorAutoFloor;
        public bool NormalCheck, TearCheck, SoftAnchors, SmoothFilledIn, SmoothFourBoneLimit;
        public float NormalMaxAngle = 60f, TearMaxStretch = 5f;
        /// <summary>Center smoothing's band: how far from the center its first (mirror) pass reaches (0: the whole mesh).</summary>
        public float MirrorReach;
        /// <summary>The mesh's name, for the Console when its centre pass finds no region.</summary>
        public string TargetName;
        /// <summary>
        /// Per welded vertex, how much the centre pass moved it (set by the pass): the last cross-side suppression of Smooth
        /// unmatched bones leaves those vertices by that much, so it does not take the pass's work back (a review).
        /// </summary>
        public float[] CentrePassAmount;

        /// <summary>
        /// A Generate's record of what each step after matching changed, for the viewer (2.1.0); null in a plain run. The
        /// steps read the weights before and after themselves into it and change nothing.
        /// </summary>
        public WeightStepRecord Steps;

        // ── Weight Smoothing ──
        /// <summary>Enable topology-aware Laplacian weight smoothing to reduce spiky/erratic weights.</summary>
        public bool SmoothingEnabled = true;

        /// <summary>Topology or Spatial smoothing mode.</summary>
        public SmoothingMode SmoothingMode = SmoothingMode.Spatial;

        /// <summary>Number of smoothing iterations. Higher = smoother.</summary>
        public int SmoothingIterations = 2;

        /// <summary>Smoothing strength per iteration (0..1). 1.0 = full neighbor average, 0.0 = no change.</summary>
        public float SmoothingStrength = 0.5f;

        /// <summary>Radius (meters) for spatial neighbor search. Only used in Spatial mode.</summary>
        public float SpatialSmoothRadius = 0.01f;

        /// <summary>Distance (meters) over which smoothing ramps from zero to full strength. 0 = disabled (uniform strength).</summary>
        public float SmoothingDistanceLimit = 0.05f;

        // ── Center smoothing, its first pass (code: Mirror; the window's "Mirror smoothing" until the twentieth round) ──
        /// <summary>Each vertex near the center evened out with its mirror vertex (left and right bones swapped), for left/right symmetry.</summary>
        public bool MirrorSmoothingEnabled = false;

        /// <summary>Blend strength for mirror smoothing (0..1). 1.0 = full mirror average.</summary>
        public float MirrorSmoothingStrength = 0.5f;

        /// <summary>Maximum position tolerance (meters) for matching mirror vertex pairs.</summary>
        public float MirrorTolerance = 0.001f;

        // ── Preserved Bones ──
        /// <summary>How to handle preserved (unmapped + physics) bones during transfer.</summary>
        public PreservedBoneMode PreservedBoneMode = PreservedBoneMode.PreserveUnmatched;

        /// <summary>When true, run an additional smoothing pass after transfer that includes preserved bone channels.</summary>
        public bool SmoothPreservedBones = false;

        /// <summary>
        /// When true, the welded smoothing pass operates across the mask boundary:
        /// before smoothing, masked-region welded vertices are pre-filled with the
        /// target's existing weights so the smoothing kernel averages across both
        /// sides of the boundary. The unweld step still locks fully-masked vertices
        /// to their existing weights, but unmasked vertices near the boundary inherit
        /// a smoothed transition. Default false (smoothing ignores the mask entirely
        /// and the boundary stays sharp).
        /// </summary>
        public bool SmoothAcrossMask = false;
    }

    /// <summary>
    /// Transfers bone weights from source to target using PointCloudExtendScalars.
    /// Merges source + target positions into one point cloud and diffuses weights
    /// via the heat equation. Preserved bone weights are locked and never modified.
    /// </summary>
    public static class WeightHeatSolver
    {
        /// <summary>Static verbose flag set by Solve; used by helper methods to gate logging.</summary>
        internal static bool Verbose;

        /// <summary>
        /// Transfer bone weights from source to target using the merge-and-solve heat approach.
        /// </summary>
        /// <param name="sourceWorldPositions">Source vertices in world space.</param>
        /// <param name="sourceWeights">Dense source weight data (source bone space).</param>
        /// <param name="targetWorldPositions">Target vertices in world space.</param>
        /// <param name="targetExistingWeights">Target's current weights (for preservation).</param>
        /// <param name="boneMapping">Source→target bone mapping.</param>
        /// <param name="targetBoneCount">Number of bones in the target skeleton.</param>
        /// <param name="preservedBones">Bones to lock (unmapped + physics).</param>
        /// <param name="settings">Heat solver settings.</param>
        /// <param name="transferMask">Optional per-target-vertex mask (0=skip, 1=transfer).</param>
        public static float[] Solve(
            Vector3[] sourceWorldPositions,
            DenseWeightData sourceWeights,
            Vector3[] targetWorldPositions,
            DenseWeightData targetExistingWeights,
            BoneMappingResult boneMapping,
            int targetBoneCount,
            PreservedBoneInfo preservedBones,
            WeightInpaintingSettings settings,
            int[] sourceTriangles = null,
            float[] transferMask = null,
            int[] targetTriangles = null,
            Matrix4x4[] targetBindPoses = null,
            bool verbose = false)
        {
            Verbose = verbose;

            int srcVertCount = sourceWorldPositions.Length;
            int tgtVertCount = targetWorldPositions.Length;

            // ── Step 1: Identify which target bones to solve ──
            // In Disabled mode, solve ALL bones (ignoring preserved set).
            // Otherwise, skip preserved bones so their weights come from the original data.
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
                Debug.LogWarning("[Weight Transfer] All target bones are locked — nothing to solve.");
                return BuildLockedOnlyWeights(targetExistingWeights, tgtVertCount, targetBoneCount);
            }

            // Map solve bone index ↔ target bone index for fast lookup
            var solveBoneToTarget = bonesToSolve.ToArray();
            var targetBoneToSolve = new int[targetBoneCount];
            for (int b = 0; b < targetBoneCount; b++) targetBoneToSolve[b] = -1;
            for (int si = 0; si < nSolveBones; si++) targetBoneToSolve[solveBoneToTarget[si]] = si;

            // ── Step 2: Remap source weights to target bone space ──
            // For each source vertex, produce a weight row in target bone space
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

                System.Array.Copy(tgtRow, 0, srcRemapped, v * targetBoneCount, targetBoneCount);
            }
            // Matching ▸ Lock (2.1.0): the body's weight on a locked bone goes to the solved bone above it (the hand, for a finger).
            if (usePreserved) BoneLock.RedirectLocked(srcRemapped, srcVertCount, targetBoneCount, preservedBones.Redirect);

            // ── Diagnostic: check remapped weight distribution ──
            if (verbose)
                LogRemapDiagnostics(srcRemapped, srcVertCount, targetBoneCount,
                    solveBoneToTarget, nSolveBones, sourceWeights.Bones, boneMapping,
                    targetBoneCount);

            // ── Step 3: Weld source and target positions ──
            WeldMap srcWeld = MeshDataExtractor.ComputeWeldMap(sourceWorldPositions);
            WeldMap tgtWeld = MeshDataExtractor.ComputeWeldMap(targetWorldPositions);

            int srcWeldedCount = srcWeld.WeldedCount;
            int tgtWeldedCount = tgtWeld.WeldedCount;

            // Average source remapped weights per weld group
            var srcWeldedWeights = new double[srcWeldedCount * nSolveBones];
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
                    double inv = 1.0 / srcWeldedCounts[wi];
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

            // ── Step 4: Merge into one point cloud ──
            int totalMerged = srcWeldedCount + tgtWeldedCount;
            var mergedPositions = new Vector3[totalMerged];
            System.Array.Copy(srcWeldedPos, 0, mergedPositions, 0, srcWeldedCount);
            System.Array.Copy(tgtWeldedPos, 0, mergedPositions, srcWeldedCount, tgtWeldedCount);

            // ── Diagnostic: position overlap check ──
            if (verbose)
                LogPositionDiagnostics(srcWeldedPos, tgtWeldedPos);

            // Source welded vertices are the "known" constraints
            var srcIndices = new int[srcWeldedCount];
            for (int i = 0; i < srcWeldedCount; i++) srcIndices[i] = i;

            // srcValues is row-major: [srcWeldedCount × nSolveBones]
            // (srcWeldedWeights is already in this layout)

            if (verbose)
                BaviLog.Detail($"[Weight Transfer] Heat weight solve: merged={totalMerged} " +
                          $"(src={srcWeldedCount}, tgt={tgtWeldedCount}), bones={nSolveBones}, " +
                          $"knn={settings.NNeighbors}, tCoef={settings.TCoef}");

            // ── Step 5: Solve via PointCloudExtendScalars ──
            double[] heatResult;
            try
            {
                heatResult = PointCloudHeat.ExtendScalars(
                    mergedPositions, srcIndices, srcWeldedWeights, nSolveBones,
                    settings.NNeighbors, settings.TCoef);
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[Weight Transfer] Heat weight solver failed: {e.Message}");
                return BuildLockedOnlyWeights(targetExistingWeights, tgtVertCount, targetBoneCount);
            }

            if (heatResult == null || heatResult.Length != totalMerged * nSolveBones)
            {
                Debug.LogError("[Weight Transfer] Heat solver returned unexpected result size.");
                return BuildLockedOnlyWeights(targetExistingWeights, tgtVertCount, targetBoneCount);
            }

            // ── Step 6: Extract target welded weights (column-major output) ──
            // Output layout: result[channel * totalMerged + pointIndex]
            int tgtOffset = srcWeldedCount;
            var tgtWeldedSolved = new float[tgtWeldedCount * nSolveBones];

            for (int wi = 0; wi < tgtWeldedCount; wi++)
            {
                for (int si = 0; si < nSolveBones; si++)
                {
                    double val = heatResult[si * totalMerged + tgtOffset + wi];
                    tgtWeldedSolved[wi * nSolveBones + si] = Mathf.Max(0f, (float)val);
                }
            }

            // ── Diagnostic: heat solver output distribution ──
            if (verbose)
                LogHeatResultDiagnostics(tgtWeldedSolved, tgtWeldedCount, nSolveBones,
                    solveBoneToTarget, targetBoneCount, boneMapping, sourceWeights);

            // ── Step 6b: Proximity blend ──
            if (settings.ProximityBlendEnabled)
            {
                if (settings.ProximityBlendMode == ProximityBlendMode.NearestFaceInterpolated
                    && sourceTriangles != null && sourceTriangles.Length >= 3)
                {
                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore1 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                    ProximityBlendFaceInterpolated(
                        tgtWeldedSolved, tgtWeldedPos, tgtWeldedCount,
                        srcRemapped, sourceWorldPositions, sourceTriangles,
                        targetBoneCount, solveBoneToTarget, nSolveBones,
                        settings.ProximityCloseThreshold, settings.ProximityFarThreshold);
                    settings.Steps?.Record(WeightStep.Proximity, stepBefore1, tgtWeldedSolved, nSolveBones, tgtWeld);
                }
                else
                {
                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore2 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                    ProximityBlendNearestVertex(
                        tgtWeldedSolved, tgtWeldedPos, tgtWeldedCount,
                        srcWeldedWeights, srcWeldedPos, srcWeldedCount,
                        nSolveBones, settings.ProximityCloseThreshold,
                        settings.ProximityFarThreshold);
                    settings.Steps?.Record(WeightStep.Proximity, stepBefore2, tgtWeldedSolved, nSolveBones, tgtWeld);
                }
            }

            // ── Compute per-vertex distance to source surface (for distance-limited smoothing, and since 2.1.0's twenty-first
            //    round for Center smoothing's second pass) ──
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
                    // Fallback: nearest source welded vertex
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

                    int zeroCount = 0, fullCount = 0;
                    for (int vi = 0; vi < tgtWeldedCount; vi++)
                    {
                        if (smoothingScalePerVertex[vi] < 0.01f) zeroCount++;
                        else if (smoothingScalePerVertex[vi] > 0.99f) fullCount++;
                    }
                    if (Verbose)
                        BaviLog.Detail($"[Weight Transfer] Smoothing distance scaling: limit={limit:F4}m, " +
                                  $"zero={zeroCount}, full={fullCount}, partial={tgtWeldedCount - zeroCount - fullCount}");
                }
            }

            // ── Build welded target adjacency (shared by 6c and 6d) ──
            MeshAdjacency weldedAdjacency = null;
            bool needTopologyAdj = settings.CrossSideSuppressionEnabled
                || (settings.SmoothingEnabled && settings.SmoothingMode == SmoothingMode.Topology);
            if (needTopologyAdj && targetTriangles != null && targetTriangles.Length >= 3)
            {
                // Remap target triangles through weld map
                int[] weldedTris = new int[targetTriangles.Length];
                for (int i = 0; i < targetTriangles.Length; i++)
                    weldedTris[i] = tgtWeld.OriginalToWelded[targetTriangles[i]];
                weldedAdjacency = new MeshAdjacency(weldedTris, tgtWeldedCount);
            }

            // ── Step 6c: Weight smoothing (BEFORE suppression so it doesn't undo it) ──
            if (settings.SmoothingEnabled && settings.SmoothingIterations > 0)
            {
                if (settings.SmoothingMode == SmoothingMode.Spatial)
                {
                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore3 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                    SmoothWeightsSpatial(tgtWeldedSolved, tgtWeldedPos, tgtWeldedCount, nSolveBones,
                        settings.SpatialSmoothRadius, settings.SmoothingIterations, settings.SmoothingStrength,
                        smoothingScalePerVertex);
                    settings.Steps?.Record(WeightStep.Smoothing, stepBefore3, tgtWeldedSolved, nSolveBones, tgtWeld);
                }
                else if (weldedAdjacency != null)
                {
                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore4 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                    SmoothWeights(tgtWeldedSolved, tgtWeldedCount, nSolveBones,
                        weldedAdjacency, settings.SmoothingIterations, settings.SmoothingStrength,
                        smoothingScalePerVertex);
                    settings.Steps?.Record(WeightStep.Smoothing, stepBefore4, tgtWeldedSolved, nSolveBones, tgtWeld);
                }
            }

            // ── Step 6d: Cross-side suppression (runs LAST so smoothing can't undo it) ──
            BoneSide[] allBoneSides = null;
            float[] neighborhoodX = null;
            float[] sideShare = null;   // W-9: the part of each vertex's surround on its side
            if (settings.CrossSideSuppressionEnabled && weldedAdjacency != null && targetBindPoses != null)
            {
                // Classify bones by their X in mesh space; vertices are asked in the same space (SidePositions)
                allBoneSides = ClassifyBoneSides(targetBindPoses, targetBoneCount,
                    settings.CrossSideBoneCenterThreshold, settings.SideScaleX);

                // Map to solve-bone space
                var solveBoneSides = new BoneSide[nSolveBones];
                for (int si = 0; si < nSolveBones; si++)
                    solveBoneSides[si] = allBoneSides[solveBoneToTarget[si]];

                // Log solve bone side assignments for key bones
                var sb = new System.Text.StringBuilder();
                sb.Append("[Weight Transfer] Solve bone sides: ");
                for (int si = 0; si < nSolveBones && si < 20; si++)
                {
                    int tgtBone = solveBoneToTarget[si];
                    string boneName = (boneMapping.TargetToSource != null && tgtBone < sourceWeights.BoneNames.Length)
                        ? sourceWeights.BoneNames[tgtBone]
                        : $"bone{tgtBone}";
                    // Try to get the target bone name from the existing weight data
                    if (targetExistingWeights != null && tgtBone < targetExistingWeights.BoneCount
                        && targetExistingWeights.BoneNames != null && tgtBone < targetExistingWeights.BoneNames.Length)
                        boneName = targetExistingWeights.BoneNames[tgtBone];
                    sb.Append($"{boneName}={solveBoneSides[si]}, ");
                }
                if (Verbose)
                    BaviLog.Detail(sb.ToString());

                // Compute topology-aware neighborhood X consensus via geodesic distance walk
                sideShare = new float[tgtWeldedCount];
                neighborhoodX = ComputeNeighborhoodXGeodesic(WeldedSidePositions(settings, tgtWeldedPos, tgtWeld), tgtWeldedCount,
                    weldedAdjacency, settings.CrossSideSampleRadius, sideShare);

                // Log neighborhoodX distribution
                int nxLeft = 0, nxRight = 0, nxCenter = 0;
                float nxMin = float.MaxValue, nxMax = float.MinValue;
                for (int v = 0; v < tgtWeldedCount; v++)
                {
                    float nx = neighborhoodX[v];
                    if (nx < nxMin) nxMin = nx;
                    if (nx > nxMax) nxMax = nx;
                    float absNx = Mathf.Abs(nx);
                    if (absNx <= settings.CrossSideCenterWidth) nxCenter++;
                    else if (nx > 0) nxLeft++;
                    else nxRight++;
                }
                if (Verbose)
                    BaviLog.Detail($"[Weight Transfer] NeighborhoodX (geodesic r={settings.CrossSideSampleRadius:F3}m): " +
                    $"range=[{nxMin:F4}, {nxMax:F4}], " +
                    $"left={nxLeft}, right={nxRight}, center={nxCenter} (threshold={settings.CrossSideCenterWidth:F4}m)");

                // The viewer's record of what this step changed (2.1.0): it only reads.
                float[] stepBefore5 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                SuppressCrossSideWeights(tgtWeldedSolved, neighborhoodX, tgtWeldedCount,
                    nSolveBones, solveBoneSides, settings.CrossSideCenterWidth,
                    boneMapping, targetExistingWeights, solveBoneToTarget, sideShare);
                settings.Steps?.Record(WeightStep.CrossSide, stepBefore5, tgtWeldedSolved, nSolveBones, tgtWeld);
            }

            // ── Step 6e: X-axis mirror smoothing ──
            if (settings.MirrorSmoothingEnabled && settings.MirrorSmoothingStrength > 0f)
            {
                // Need bone sides — compute if not already done
                if (allBoneSides == null && targetBindPoses != null)
                    allBoneSides = ClassifyBoneSides(targetBindPoses, targetBoneCount,
                        settings.CrossSideBoneCenterThreshold, settings.SideScaleX);

                // Build solve-bone side array
                var mirrorSolveSides = new BoneSide[nSolveBones];
                if (allBoneSides != null)
                    for (int si = 0; si < nSolveBones; si++)
                        mirrorSolveSides[si] = allBoneSides[solveBoneToTarget[si]];

                // Build bone mirror map in solve-bone space
                // First get names for solve bones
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
                var solveBoneMirrorMap = BuildBoneMirrorMap(solveBoneNames);

                // The viewer's record of what this step changed (2.1.0): it only reads.
                float[] stepBefore6 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                MirrorSmoothWeights(tgtWeldedSolved, WeldedSidePositions(settings, tgtWeldedPos, tgtWeld), tgtWeldedCount,
                    nSolveBones, allBoneSides != null ? mirrorSolveSides : null, solveBoneMirrorMap,
                    settings.MirrorTolerance, settings.MirrorSmoothingStrength, settings.MirrorReach);
                settings.Steps?.Record(WeightStep.Mirror, stepBefore6, tgtWeldedSolved, nSolveBones, tgtWeld);

                // ── Step 6f: Re-apply cross-side suppression after mirror smoothing ──
                if (settings.CrossSideSuppressionEnabled && neighborhoodX != null)
                {
                    var solveBoneSidesForMirror = new BoneSide[nSolveBones];
                    for (int si = 0; si < nSolveBones; si++)
                        solveBoneSidesForMirror[si] = allBoneSides[solveBoneToTarget[si]];

                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore7 = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                    SuppressCrossSideWeights(tgtWeldedSolved, neighborhoodX, tgtWeldedCount,
                        nSolveBones, solveBoneSidesForMirror, settings.CrossSideCenterWidth,
                        boneMapping, targetExistingWeights, solveBoneToTarget, sideShare);
                    settings.Steps?.Record(WeightStep.CrossSide, stepBefore7, tgtWeldedSolved, nSolveBones, tgtWeld);
                }
            }

            // ── Center smoothing ▸ Second pass in a region (2.1.0; code: centre pass): after the cross-side suppression that follows the first pass, which
            //    would take back the weight it lets cross the centre ──
            if (settings.MirrorSmoothingEnabled && settings.CentrePassEnabled)
            {
                Vector3[] centreSide = WeldedSidePositions(settings, tgtWeldedPos, tgtWeld);
                float[] centreRegion = CentrePassRegionOf(settings, tgtWeldedSolved, centreSide, tgtWeldedCount, nSolveBones,
                    solveBoneToTarget, targetExistingWeights, tgtWeld);
                float[] stepBeforeCentre = settings.Steps != null ? WeightStepRecord.Before(tgtWeldedSolved) : null;
                int centreMoved = CentreSmoothWeights(tgtWeldedSolved, centreSide, tgtWeldedCount, nSolveBones, centreRegion,
                    settings.CentrePassReach, settings.CentrePassRadius, settings.CentrePassPasses, settings.CentrePassStrength, out settings.CentrePassAmount,
                    DistanceFalloff(sourceDistances, settings.CentrePassDistanceLimit));
                settings.Steps?.Record(WeightStep.CentrePass, stepBeforeCentre, tgtWeldedSolved, nSolveBones, tgtWeld);
                if (centreRegion == null)
                    BaviLog.Detail($"[Weight Transfer] Center smoothing's second pass found no region on '{settings.TargetName}': " +
                                     (settings.CentrePassRegion == CentreRegion.VertexGroup ? "it has no such mask group" : "no bone with those words has weight on it") +
                                     "; nothing smoothed there (expected on most meshes: shoes, a hat).");
                else BaviLog.Detail($"[Weight Transfer] Center smoothing, second pass: {centreMoved} welded vertices within {settings.CentrePassReach:0.###} m of the center.");
            }

            // ── Step 7: Unweld — scatter welded results to all target vertices ──
            var fullWeights = new float[tgtVertCount * targetBoneCount];

            // Classify which target vertices are locked
            // In PreserveAllWeights mode, vertices dominated by unmatched bones are fully locked.
            // In PreserveUnmatched or Disabled mode, only the transfer mask locks vertices.
            PreservedBoneInfo lockInfo = (settings.PreservedBoneMode == PreservedBoneMode.PreserveAllWeights)
                ? preservedBones : new PreservedBoneInfo();
            bool[] isLocked = ClassifyLockedVertices(
                tgtVertCount, targetBoneCount, targetExistingWeights,
                lockInfo, transferMask);

            for (int v = 0; v < tgtVertCount; v++)
            {
                int offset = v * targetBoneCount;

                if (isLocked[v])
                {
                    // Fully locked — keep original weights
                    if (targetExistingWeights != null)
                    {
                        int existBoneCount = Mathf.Min(targetBoneCount, targetExistingWeights.BoneCount);
                        for (int b = 0; b < existBoneCount; b++)
                            fullWeights[offset + b] = targetExistingWeights.GetWeight(v, b);
                    }
                    continue;
                }

                // Write heat-solved weights for non-locked bones
                int wi = tgtWeld.OriginalToWelded[v];
                for (int si = 0; si < nSolveBones; si++)
                {
                    int tgtBone = solveBoneToTarget[si];
                    fullWeights[offset + tgtBone] = tgtWeldedSolved[wi * nSolveBones + si];
                }
            }

            // ── Step 8: Re-inject preserved bone weights + normalize ──
            // In PreserveUnmatched mode, re-inject preserved weights but all verts were solved.
            // In Disabled mode, skip preserved re-injection entirely.
            PreservedBoneInfo postProcessInfo = (settings.PreservedBoneMode == PreservedBoneMode.Disabled)
                ? new PreservedBoneInfo() : preservedBones;
            PostProcess(fullWeights, targetExistingWeights, postProcessInfo,
                tgtVertCount, targetBoneCount, isLocked, settings.MinWeight);

            // ── Step 9: Post-solve smoothing including preserved bones ──
            // Runs on the full weight array (all bone channels) so preserved bone
            // weights blend smoothly with their surroundings.
            if (settings.SmoothPreservedBones && settings.SmoothingEnabled && settings.SmoothingIterations > 0)
            {
                // Build welded full weights (all bones, averaged per weld group)
                var weldedFull = new float[tgtWeldedCount * targetBoneCount];
                var weldGroupCounts = new int[tgtWeldedCount];
                for (int v = 0; v < tgtVertCount; v++)
                {
                    if (isLocked[v]) continue; // don't blend mask-locked verts into weld groups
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

                // Smooth using preserved-gated methods with self-ratio gating
                // (prevents cross-region bleed without needing island detection)
                if (settings.SmoothingMode == SmoothingMode.Spatial)
                {
                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore8 = settings.Steps != null ? WeightStepRecord.Before(weldedFull) : null;
                    SmoothWeightsSpatialPreserved(weldedFull, tgtWeldedPos, tgtWeldedCount, targetBoneCount,
                        settings.SpatialSmoothRadius, settings.SmoothingIterations, settings.SmoothingStrength,
                        preservedBones.LockedBoneIndices, smoothingScalePerVertex);
                    settings.Steps?.Record(WeightStep.Smoothing, stepBefore8, weldedFull, targetBoneCount, tgtWeld);
                }
                else
                {
                    // Ensure topology adjacency exists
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
                        SmoothWeightsPreserved(weldedFull, tgtWeldedCount, targetBoneCount,
                            weldedAdjacency, settings.SmoothingIterations, settings.SmoothingStrength,
                            preservedBones.LockedBoneIndices, smoothingScalePerVertex);
                        settings.Steps?.Record(WeightStep.Smoothing, stepBefore9, weldedFull, targetBoneCount, tgtWeld);
                    }
                }

                // Apply cross-side suppression to the smoothed full weights
                if (settings.CrossSideSuppressionEnabled && neighborhoodX != null && allBoneSides != null)
                {
                    var identityMap = new int[targetBoneCount];
                    for (int i = 0; i < targetBoneCount; i++) identityMap[i] = i;
                    // The viewer's record of what this step changed (2.1.0): it only reads.
                    float[] stepBefore10 = settings.Steps != null ? WeightStepRecord.Before(weldedFull) : null;
                    float[] beforeCentreKeep = settings.CentrePassAmount != null ? (float[])weldedFull.Clone() : null;
                    SuppressCrossSideWeights(weldedFull, neighborhoodX, tgtWeldedCount,
                        targetBoneCount, allBoneSides, settings.CrossSideCenterWidth,
                        boneMapping, targetExistingWeights, identityMap, sideShare);
                    // What the centre pass moved stays moved (a review: this suppression took its work back).
                    KeepCentrePass(weldedFull, beforeCentreKeep, settings.CentrePassAmount, tgtWeldedCount, targetBoneCount);
                    settings.Steps?.Record(WeightStep.CrossSide, stepBefore10, weldedFull, targetBoneCount, tgtWeld);
                }

                // Scatter smoothed welded weights back to all original vertices
                for (int v = 0; v < tgtVertCount; v++)
                {
                    if (isLocked[v]) continue;
                    int wi = tgtWeld.OriginalToWelded[v];
                    System.Array.Copy(weldedFull, wi * targetBoneCount, fullWeights, v * targetBoneCount, targetBoneCount);
                }

                // Re-normalize after smoothing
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
                Relock(fullWeights, targetExistingWeights, preservedBones, tgtVertCount, targetBoneCount, isLocked, settings.MinWeight);

                if (Verbose)
                    BaviLog.Detail($"[Weight Transfer] Post-solve smoothing (unmatched bones included): " +
                          $"{settings.SmoothingIterations} iterations, {settings.SmoothingMode} mode" +
                          (settings.CrossSideSuppressionEnabled ? " + keep weights on their side" : ""));
            }

            return fullWeights;
        }

        /// <summary>
        /// Blend heat-solved weights with face-interpolated source weights based on distance.
        /// Projects each target vertex onto the nearest source triangle, interpolates source
        /// bone weights via barycentric coordinates (matching Blender's "Nearest Face Interpolated"),
        /// then blends with heat-solved weights by distance.
        /// </summary>
        internal static void ProximityBlendFaceInterpolated(
            float[] tgtWeldedSolved, Vector3[] tgtWeldedPos, int tgtWeldedCount,
            float[] srcRemapped, Vector3[] sourceWorldPositions, int[] sourceTriangles,
            int targetBoneCount, int[] solveBoneToTarget, int nSolveBones,
            float closeThreshold, float farThreshold)
        {
            if (closeThreshold >= farThreshold)
                farThreshold = closeThreshold + 0.001f;

            float closeSq = closeThreshold * closeThreshold;
            float farSq = farThreshold * farThreshold;
            float rangeSq = farSq - closeSq;

            // Build BVH from original unwelded source mesh for triangle queries
            var bvh = new BVHTree(sourceWorldPositions, sourceTriangles);

            int directCount = 0, blendCount = 0, heatCount = 0;

            Parallel.For(0, tgtWeldedCount, ti =>
            {
                BVHHit hit = bvh.FindClosest(tgtWeldedPos[ti]);
                if (!hit.Valid)
                {
                    Interlocked.Increment(ref heatCount);
                    return;
                }

                float distSq = hit.Distance * hit.Distance;

                float t;
                if (distSq <= closeSq)
                {
                    t = 0f;
                    Interlocked.Increment(ref directCount);
                }
                else if (distSq >= farSq)
                {
                    t = 1f;
                    Interlocked.Increment(ref heatCount);
                }
                else
                {
                    t = (distSq - closeSq) / rangeSq;
                    Interlocked.Increment(ref blendCount);
                }

                if (t >= 1f) return;

                int i0 = sourceTriangles[hit.TriangleIndex * 3];
                int i1 = sourceTriangles[hit.TriangleIndex * 3 + 1];
                int i2 = sourceTriangles[hit.TriangleIndex * 3 + 2];
                Vector3 bary = hit.Barycentric;

                int tgtBase = ti * nSolveBones;
                for (int si = 0; si < nSolveBones; si++)
                {
                    int tgtBone = solveBoneToTarget[si];
                    float w0 = srcRemapped[i0 * targetBoneCount + tgtBone];
                    float w1 = srcRemapped[i1 * targetBoneCount + tgtBone];
                    float w2 = srcRemapped[i2 * targetBoneCount + tgtBone];
                    float faceWeight = bary.x * w0 + bary.y * w1 + bary.z * w2;

                    float heatWeight = tgtWeldedSolved[tgtBase + si];
                    tgtWeldedSolved[tgtBase + si] = Mathf.Lerp(faceWeight, heatWeight, t);
                }
            });

            if (Verbose)
                BaviLog.Detail($"[Weight Transfer] Close-range copy (face interpolated): direct={directCount}, " +
                          $"blended={blendCount}, heat-only={heatCount} (close={closeThreshold:F4}, far={farThreshold:F4})");
        }

        /// <summary>
        /// Legacy: blend heat-solved weights with nearest-source-vertex direct-copy weights.
        /// Kept as fallback — use NearestFaceInterpolated for smoother results.
        /// </summary>
        internal static void ProximityBlendNearestVertex(
            float[] tgtWeldedSolved, Vector3[] tgtWeldedPos, int tgtWeldedCount,
            double[] srcWeldedWeights, Vector3[] srcWeldedPos, int srcWeldedCount,
            int nSolveBones, float closeThreshold, float farThreshold)
        {
            if (closeThreshold >= farThreshold)
                farThreshold = closeThreshold + 0.001f;

            float closeSq = closeThreshold * closeThreshold;
            float farSq = farThreshold * farThreshold;
            float rangeSq = farSq - closeSq;

            int directCount = 0, blendCount = 0, heatCount = 0;

            Parallel.For(0, tgtWeldedCount, ti =>
            {
                Vector3 tPos = tgtWeldedPos[ti];
                float bestDistSq = float.MaxValue;
                int bestSrc = 0;

                for (int si = 0; si < srcWeldedCount; si++)
                {
                    float dSq = (tPos - srcWeldedPos[si]).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestSrc = si;
                    }
                }

                float t;
                if (bestDistSq <= closeSq)
                {
                    t = 0f;
                    Interlocked.Increment(ref directCount);
                }
                else if (bestDistSq >= farSq)
                {
                    t = 1f;
                    Interlocked.Increment(ref heatCount);
                }
                else
                {
                    t = (bestDistSq - closeSq) / rangeSq;
                    Interlocked.Increment(ref blendCount);
                }

                if (t >= 1f) return;

                int tgtBase = ti * nSolveBones;
                int srcBase = bestSrc * nSolveBones;
                for (int si = 0; si < nSolveBones; si++)
                {
                    float directWeight = Mathf.Max(0f, (float)srcWeldedWeights[srcBase + si]);
                    float heatWeight = tgtWeldedSolved[tgtBase + si];
                    tgtWeldedSolved[tgtBase + si] = Mathf.Lerp(directWeight, heatWeight, t);
                }
            });

            if (Verbose)
                BaviLog.Detail($"[Weight Transfer] Close-range copy (nearest vertex): direct={directCount}, " +
                          $"blended={blendCount}, heat-only={heatCount} (close={closeThreshold:F4}, far={farThreshold:F4})");
        }

        // ════════════════════════════════════════════════════════════════
        // Cross-Side Suppression
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// The welded vertices where left and right are asked: <see cref="WeightInpaintingSettings.SidePositions"/> when the
        /// caller gave them for this mesh, else the matching positions.
        /// </summary>
        internal static Vector3[] WeldedSidePositions(WeightInpaintingSettings settings, Vector3[] tgtWeldedPos, WeldMap tgtWeld)
        {
            Vector3[] side = settings?.SidePositions;
            if (side == null || tgtWeld == null || side.Length != tgtWeld.OriginalToWelded.Length) return tgtWeldedPos;
            var welded = new Vector3[tgtWeld.WeldedCount];
            for (int w = 0; w < welded.Length; w++) welded[w] = side[tgtWeld.WeldedToOriginal[w][0]];
            return welded;
        }

        /// <summary>
        /// Classify bones as Left/Right/Center by their X in the mesh's own space, times <paramref name="xScale"/> (the
        /// mesh X axis in metres). bindPoses[i] is the bone's inverse world matrix times the renderer's world matrix, both
        /// at bind time, so bindPoses[i].inverse is the bone in mesh space; column 3 is its position there. It is not a
        /// world position (it was called one): the vertices it is compared with must be in mesh space too
        /// (<see cref="WeightInpaintingSettings.SidePositions"/>).
        /// </summary>
        internal static BoneSide[] ClassifyBoneSides(Matrix4x4[] bindPoses, int boneCount, float centerThreshold, float xScale = 1f)
        {
            var sides = new BoneSide[boneCount];
            int leftCount = 0, rightCount = 0, centerCount = 0;

            for (int i = 0; i < boneCount; i++)
            {
                if (i >= bindPoses.Length)
                {
                    sides[i] = BoneSide.Center;
                    centerCount++;
                    continue;
                }

                float boneX = bindPoses[i].inverse.GetColumn(3).x * xScale;

                if (boneX > centerThreshold)
                {
                    sides[i] = BoneSide.Left;
                    leftCount++;
                }
                else if (boneX < -centerThreshold)
                {
                    sides[i] = BoneSide.Right;
                    rightCount++;
                }
                else
                {
                    sides[i] = BoneSide.Center;
                    centerCount++;
                }
            }

            if (Verbose)
                BaviLog.Detail($"[Weight Transfer] Bone side classification: {leftCount} Left, {rightCount} Right, " +
                          $"{centerCount} Center (threshold={centerThreshold:F4}m)");
            return sides;
        }

        /// <summary>
        /// Compute topology-aware neighborhood X consensus for each vertex using geodesic distance.
        /// Runs a Dijkstra-like walk along mesh edges up to sampleRadius meters of surface distance.
        /// Returns the average X coordinate of all vertices within that geodesic neighborhood.
        /// This captures enough of the connected geometry (e.g. a pant leg) to determine
        /// which side of the body it belongs to, even when vertices spatially overlap at X≈0.
        ///
        /// Performance: uses thread-local reusable buffers (float[] + binary min-heap) to avoid
        /// per-vertex GC allocations. Only visited vertices are reset between runs.
        ///
        /// <paramref name="sideShare"/> (2.1.0, W-9; filled when given, one per vertex): the part of the same vertices that lie
        /// on the average's side of x = 0, a vertex exactly on it counting half. The average alone leans to one side where the
        /// surface spans both (a crotch: 0.53 to 0.59 on the owner's outfits), and a leg tube reads near 1 (0.98).
        /// </summary>
        internal static float[] ComputeNeighborhoodXGeodesic(Vector3[] positions, int vertexCount,
            MeshAdjacency adjacency, float sampleRadius, float[] sideShare = null)
        {
            var result = new float[vertexCount];

            // Thread-local working buffers — allocated once per thread, reused across all vertices
            var tlDist = new ThreadLocal<float[]>(() =>
            {
                var d = new float[vertexCount];
                for (int i = 0; i < vertexCount; i++) d[i] = float.MaxValue;
                return d;
            });
            var tlHeap = new ThreadLocal<List<(float dist, int vertex)>>(() => new List<(float, int)>(256));
            var tlVisited = new ThreadLocal<List<int>>(() => new List<int>(256));

            Parallel.For(0, vertexCount, v =>
            {
                if (v >= adjacency.VertexCount)
                {
                    result[v] = positions[v].x;
                    if (sideShare != null) sideShare[v] = 1f;
                    return;
                }

                float[] dist = tlDist.Value;
                var heap = tlHeap.Value;
                var visited = tlVisited.Value;

                // Initialize for this vertex
                heap.Clear();
                visited.Clear();
                dist[v] = 0f;
                visited.Add(v);
                HeapPush(heap, 0f, v);

                float sumX = 0f;
                int count = 0, above = 0, below = 0;

                while (heap.Count > 0)
                {
                    var (currentDist, current) = HeapPop(heap);

                    // Skip stale entries
                    if (currentDist > dist[current]) continue;

                    float cx = positions[current].x;
                    sumX += cx;
                    count++;
                    if (cx > 0f) above++;
                    else if (cx < 0f) below++;

                    if (current >= adjacency.VertexCount) continue;
                    int[] neighbors = adjacency.Neighbors[current];
                    for (int ni = 0; ni < neighbors.Length; ni++)
                    {
                        int n = neighbors[ni];
                        float dx = positions[current].x - positions[n].x;
                        float dy = positions[current].y - positions[n].y;
                        float dz = positions[current].z - positions[n].z;
                        float edgeLen = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                        float newDist = currentDist + edgeLen;

                        if (newDist > sampleRadius) continue;

                        if (newDist < dist[n])
                        {
                            if (dist[n] == float.MaxValue)
                                visited.Add(n); // first time touching this vertex
                            dist[n] = newDist;
                            HeapPush(heap, newDist, n);
                        }
                    }
                }

                result[v] = count > 0 ? sumX / count : positions[v].x;
                if (sideShare != null)
                {
                    int onSide = result[v] >= 0f ? above : below;
                    sideShare[v] = count > 0 ? (onSide + 0.5f * (count - above - below)) / count : 1f;
                }

                // Reset only the vertices we touched
                for (int i = 0; i < visited.Count; i++)
                    dist[visited[i]] = float.MaxValue;
            });

            tlDist.Dispose();
            tlHeap.Dispose();
            tlVisited.Dispose();

            return result;
        }

        // ── Binary min-heap helpers for geodesic Dijkstra ──

        private static void HeapPush(List<(float dist, int vertex)> heap, float dist, int vertex)
        {
            heap.Add((dist, vertex));
            int i = heap.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (heap[parent].dist <= heap[i].dist) break;
                var tmp = heap[parent];
                heap[parent] = heap[i];
                heap[i] = tmp;
                i = parent;
            }
        }

        private static (float dist, int vertex) HeapPop(List<(float dist, int vertex)> heap)
        {
            var top = heap[0];
            int last = heap.Count - 1;
            heap[0] = heap[last];
            heap.RemoveAt(last);
            last--;

            int i = 0;
            while (true)
            {
                int left = (i << 1) + 1;
                int right = left + 1;
                int smallest = i;
                if (left <= last && heap[left].dist < heap[smallest].dist) smallest = left;
                if (right <= last && heap[right].dist < heap[smallest].dist) smallest = right;
                if (smallest == i) break;
                var tmp = heap[smallest];
                heap[smallest] = heap[i];
                heap[i] = tmp;
                i = smallest;
            }

            return top;
        }

        /// <summary>
        /// The part of a vertex's surround (<see cref="ComputeNeighborhoodXGeodesic"/>'s sideShare) that must lie on one side
        /// before Keep weights on their side removes the other side's weights there (2.1.0, W-9, the owner's pick). Measured on
        /// Milltina: every Trousers vertex the step must fix reads 0.95 or more; every crotch vertex it harmed (NEO Panda's
        /// Panty, AgentKrash's Underwear_Legs) under 0.7.
        /// </summary>
        internal const float CrossSideShareNeeded = 0.9f;

        /// <summary>
        /// Suppress bone weights that bleed across the X=0 center plane.
        /// For each vertex, if its neighborhood consensus places it clearly on one side,
        /// attenuate weights from bones on the opposite side using a smoothstep falloff.
        /// With <paramref name="sideShare"/> (2.1.0, W-9) a vertex is left alone unless at least
        /// <see cref="CrossSideShareNeeded"/> of its neighborhood lies on its side: near the crotch the average leaned one way
        /// and took a vertex's own side's weights, or weight the body itself has across the center.
        /// </summary>
        internal static void SuppressCrossSideWeights(float[] weldedWeights, float[] neighborhoodX,
            int weldedCount, int nSolveBones, BoneSide[] solveBoneSides, float centerWidth,
            BoneMappingResult boneMapping, DenseWeightData targetExistingWeights, int[] solveBoneToTarget,
            float[] sideShare = null)
        {
            float outerEdge = centerWidth + 0.005f;  // fixed 5mm transition band — much steeper than proportional
            int suppressedVerts = 0, spanningVerts = 0;
            float totalWeightRemoved = 0f;

            // Collect per-vertex before snapshots for file logging (thread-safe collection)
            var logEntries = new System.Collections.Concurrent.ConcurrentBag<string>();
            int maxLogEntries = 200;
            int loggedCount = 0;

            Parallel.For(0, weldedCount, v =>
            {
                float nx = neighborhoodX[v];
                float absNx = Mathf.Abs(nx);

                // Inside center safe zone — no suppression
                if (absNx <= centerWidth) return;

                // The surround spans both sides (a crotch, the back between the legs): its side is not known (W-9)
                if (sideShare != null && v < sideShare.Length && sideShare[v] < CrossSideShareNeeded)
                {
                    Interlocked.Increment(ref spanningVerts);
                    return;
                }

                // Compute suppression factor via smoothstep
                float suppressFactor;
                if (absNx >= outerEdge)
                    suppressFactor = 1f;
                else
                {
                    float t = (absNx - centerWidth) / (outerEdge - centerWidth);
                    suppressFactor = t * t * (3f - 2f * t); // smoothstep
                }

                bool isLeftVertex = nx > 0f;
                BoneSide oppositeSide = isLeftVertex ? BoneSide.Right : BoneSide.Left;

                int baseIdx = v * nSolveBones;
                float removedWeight = 0f;

                // Snapshot before for file log
                float[] beforeWeights = null;
                bool shouldLog = Interlocked.Increment(ref loggedCount) <= maxLogEntries;
                if (shouldLog)
                {
                    beforeWeights = new float[nSolveBones];
                    System.Array.Copy(weldedWeights, baseIdx, beforeWeights, 0, nSolveBones);
                }

                for (int si = 0; si < nSolveBones; si++)
                {
                    if (solveBoneSides[si] == oppositeSide)
                    {
                        float before = weldedWeights[baseIdx + si];
                        weldedWeights[baseIdx + si] *= (1f - suppressFactor);
                        removedWeight += before - weldedWeights[baseIdx + si];
                    }
                }

                if (removedWeight > 1e-7f)
                {
                    Interlocked.Increment(ref suppressedVerts);

                    // Renormalize remaining weights so they sum to ~1.0
                    float sum = 0f;
                    for (int si = 0; si < nSolveBones; si++)
                        sum += weldedWeights[baseIdx + si];
                    if (sum > 1e-7f)
                    {
                        float inv = 1f / sum;
                        for (int si = 0; si < nSolveBones; si++)
                            weldedWeights[baseIdx + si] *= inv;
                    }

                    // Track removed weight for diagnostics (approximate, not thread-safe but OK for logging)
                    totalWeightRemoved += removedWeight;
                }

                // Write file log entry for this vertex
                if (shouldLog && removedWeight > 1e-7f)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.Append($"v{v} nx={nx:F4} suppress={suppressFactor:F3} side={(isLeftVertex ? "L" : "R")} | BEFORE=");
                    for (int si = 0; si < nSolveBones; si++)
                        if (beforeWeights[si] > 0.001f)
                        {
                            string boneName = GetSolveBoneName(si, solveBoneToTarget, boneMapping, targetExistingWeights);
                            sb.Append($"{boneName}={beforeWeights[si]:F4} ");
                        }
                    sb.Append("| AFTER=");
                    for (int si = 0; si < nSolveBones; si++)
                    {
                        float aw = weldedWeights[baseIdx + si];
                        if (aw > 0.001f)
                        {
                            string boneName = GetSolveBoneName(si, solveBoneToTarget, boneMapping, targetExistingWeights);
                            sb.Append($"{boneName}={aw:F4} ");
                        }
                    }
                    logEntries.Add(sb.ToString());
                }
            });

            // Write detailed log to file
            string logPath = null;
            if (Verbose)
                logPath = WriteSuppressionLog(logEntries, suppressedVerts, totalWeightRemoved, centerWidth, outerEdge);

            if (Verbose)
                BaviLog.Detail($"[Weight Transfer] Keep weights on their side: {suppressedVerts} vertices affected, " +
                          $"{spanningVerts} left alone with their surround on both sides " +
                          $"(centerWidth={centerWidth:F4}m, outerEdge={outerEdge:F4}m, totalRemoved≈{totalWeightRemoved:F1}). " +
                          (logPath != null ? $"Detail log: {logPath}" : "Detail log not written."));
        }

        private static string GetSolveBoneName(int solveIdx, int[] solveBoneToTarget,
            BoneMappingResult boneMapping, DenseWeightData targetExistingWeights)
        {
            int tgtBone = solveBoneToTarget[solveIdx];
            if (targetExistingWeights != null && targetExistingWeights.BoneNames != null
                && tgtBone < targetExistingWeights.BoneNames.Length)
                return targetExistingWeights.BoneNames[tgtBone];
            return $"bone{tgtBone}";
        }

        /// <summary>
        /// Writes the per-vertex suppression detail to Logs/Bavi-Geometry/WeightTransfer/ in the
        /// project folder, next to the run logs. Not in Assets/: Unity would import the file.
        /// The name ends in .txt so the run-log cleanup, which counts *.log files, neither deletes
        /// it nor counts it against the run logs it keeps. Returns the path, or null on failure.
        /// </summary>
        private static string WriteSuppressionLog(
            System.Collections.Concurrent.ConcurrentBag<string> entries,
            int suppressedVerts, float totalWeightRemoved,
            float centerWidth, float outerEdge)
        {
            try
            {
                string folder = Path.Combine(RunLog.RootFolder, "WeightTransfer");
                Directory.CreateDirectory(folder);
                string logPath = Path.Combine(folder, "CrossSideSuppression.txt");
                using (var writer = new StreamWriter(logPath, false, System.Text.Encoding.UTF8))
                {
                    writer.WriteLine($"Cross-Side Suppression Log — {System.DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                    writer.WriteLine($"centerWidth={centerWidth:F4}m, outerEdge={outerEdge:F4}m");
                    writer.WriteLine($"Total suppressed vertices: {suppressedVerts}");
                    writer.WriteLine($"Total weight removed: {totalWeightRemoved:F2}");
                    writer.WriteLine(new string('─', 80));
                    foreach (var entry in entries)
                        writer.WriteLine(entry);
                }
                return logPath;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Weight Transfer] Failed to write suppression log: {e.Message}");
                return null;
            }
        }

        // ════════════════════════════════════════════════════════════════
        // Laplacian Weight Smoothing
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// Smooth weights via iterative neighbor-averaging along mesh edges.
        /// Uses double-buffering so each iteration reads from the previous state.
        /// </summary>
        internal static void SmoothWeights(float[] weldedWeights, int weldedCount, int nSolveBones,
            MeshAdjacency adjacency, int iterations, float strength, float[] perVertexScale = null)
        {
            int totalFloats = weldedCount * nSolveBones;
            var buffer = new float[totalFloats];

            for (int iter = 0; iter < iterations; iter++)
            {
                Parallel.For(0, weldedCount, v =>
                {
                    int baseIdx = v * nSolveBones;

                    if (v >= adjacency.VertexCount || adjacency.Neighbors[v].Length == 0)
                    {
                        // No neighbors — keep current value
                        System.Array.Copy(weldedWeights, baseIdx, buffer, baseIdx, nSolveBones);
                        return;
                    }

                    float effectiveStrength = strength * (perVertexScale != null ? perVertexScale[v] : 1f);

                    int[] neighbors = adjacency.Neighbors[v];
                    int nCount = neighbors.Length;
                    float invN = 1f / nCount;

                    for (int si = 0; si < nSolveBones; si++)
                    {
                        float avg = 0f;
                        for (int ni = 0; ni < nCount; ni++)
                            avg += weldedWeights[neighbors[ni] * nSolveBones + si];
                        avg *= invN;

                        float current = weldedWeights[baseIdx + si];
                        buffer[baseIdx + si] = current + (avg - current) * effectiveStrength;
                    }
                });

                // Swap: copy buffer back to weldedWeights
                System.Array.Copy(buffer, weldedWeights, totalFloats);
            }

            if (Verbose)
                BaviLog.Detail($"[Weight Transfer] Weight smoothing (topology): {iterations} iterations, strength={strength:F2}");
        }

        // ════════════════════════════════════════════════════════════════
        // Spatial Weight Smoothing (hash-grid based)
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// Smooth weights via spatial proximity using a 3D hash grid.
        /// Finds all vertices within a radius in 3D space (not topology) and averages
        /// their weights with Gaussian falloff. Works across disconnected/layered parts.
        /// </summary>
        internal static void SmoothWeightsSpatial(float[] weldedWeights, Vector3[] positions,
            int weldedCount, int nSolveBones, float radius, int iterations, float strength,
            float[] perVertexScale = null)
        {
            if (radius <= 0f || weldedCount == 0) return;

            int totalFloats = weldedCount * nSolveBones;
            float radiusSq = radius * radius;
            float sigma = radius * 0.33f;
            float invTwoSigmaSq = 1f / (2f * sigma * sigma);
            float cellSize = radius;

            var buffer = new float[totalFloats];

            for (int iter = 0; iter < iterations; iter++)
            {
                // Build spatial hash grid (single-threaded)
                var grid = new Dictionary<long, List<int>>(weldedCount, new LongKeyComparer());
                for (int i = 0; i < weldedCount; i++)
                {
                    long key = SpatialHashCell(positions[i], cellSize);
                    if (!grid.TryGetValue(key, out var list))
                    {
                        list = new List<int>(8);
                        grid[key] = list;
                    }
                    list.Add(i);
                }

                // Gaussian-weighted spatial average (parallel — grid is read-only)
                Parallel.For(0, weldedCount, v =>
                {
                    Vector3 pos = positions[v];
                    int baseIdx = v * nSolveBones;

                    int cx = Mathf.FloorToInt(pos.x / cellSize);
                    int cy = Mathf.FloorToInt(pos.y / cellSize);
                    int cz = Mathf.FloorToInt(pos.z / cellSize);

                    // Accumulate weighted bone weights from all spatial neighbors
                    float totalWeight = 0f;
                    // Use a local accumulator per bone
                    float[] acc = new float[nSolveBones];

                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        long key = PackSpatialKey(cx + dx, cy + dy, cz + dz);
                        if (!grid.TryGetValue(key, out var cell)) continue;

                        for (int ci = 0; ci < cell.Count; ci++)
                        {
                            int j = cell[ci];
                            float distSq = (positions[j] - pos).sqrMagnitude;
                            if (distSq > radiusSq) continue;

                            float w = Mathf.Exp(-distSq * invTwoSigmaSq);
                            totalWeight += w;

                            int jBase = j * nSolveBones;
                            for (int si = 0; si < nSolveBones; si++)
                                acc[si] += weldedWeights[jBase + si] * w;
                        }
                    }

                    if (totalWeight > 1e-7f)
                    {
                        float effectiveStrength = strength * (perVertexScale != null ? perVertexScale[v] : 1f);
                        float invW = 1f / totalWeight;
                        for (int si = 0; si < nSolveBones; si++)
                        {
                            float avg = acc[si] * invW;
                            float current = weldedWeights[baseIdx + si];
                            buffer[baseIdx + si] = current + (avg - current) * effectiveStrength;
                        }
                    }
                    else
                    {
                        System.Array.Copy(weldedWeights, baseIdx, buffer, baseIdx, nSolveBones);
                    }
                });

                // Swap: copy buffer back
                System.Array.Copy(buffer, weldedWeights, totalFloats);
            }

            if (Verbose)
                BaviLog.Detail($"[Weight Transfer] Weight smoothing (spatial): {iterations} iterations, " +
                          $"radius={radius:F4}m, strength={strength:F2}");
        }

        // ════════════════════════════════════════════════════════════════
        // Preserved-Gated Smoothing (Spatial)
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// Spatial smoothing with preserved-weight gating. Preserved bone channels only
        /// receive contributions from vertices that carry preserved weight, and vice versa.
        /// Self-ratio gating: each vertex's blend strength is scaled by its own preserved ratio
        /// for preserved channels (and by 1-ratio for non-preserved channels), preventing
        /// preserved weights from bleeding onto non-physics regions.
        /// </summary>
        internal static void SmoothWeightsSpatialPreserved(float[] weldedWeights, Vector3[] positions,
            int weldedCount, int boneCount, float radius, int iterations, float strength,
            HashSet<int> preservedBoneIndices, float[] perVertexScale = null)
        {
            if (radius <= 0f || weldedCount == 0) return;

            int totalFloats = weldedCount * boneCount;
            float radiusSq = radius * radius;
            float sigma = radius * 0.33f;
            float invTwoSigmaSq = 1f / (2f * sigma * sigma);
            float cellSize = radius;

            var buffer = new float[totalFloats];

            for (int iter = 0; iter < iterations; iter++)
            {
                // Compute per-vertex preserved weight ratio (refreshed each iteration)
                var preservedRatio = new float[weldedCount];
                for (int v = 0; v < weldedCount; v++)
                {
                    int off = v * boneCount;
                    float pTotal = 0f;
                    foreach (int pb in preservedBoneIndices)
                        if (pb < boneCount) pTotal += weldedWeights[off + pb];
                    preservedRatio[v] = Mathf.Clamp01(pTotal);
                }

                // Build spatial hash grid
                var grid = new Dictionary<long, List<int>>(weldedCount, new LongKeyComparer());
                for (int i = 0; i < weldedCount; i++)
                {
                    long key = SpatialHashCell(positions[i], cellSize);
                    if (!grid.TryGetValue(key, out var list))
                    {
                        list = new List<int>(8);
                        grid[key] = list;
                    }
                    list.Add(i);
                }

                Parallel.For(0, weldedCount, v =>
                {
                    Vector3 pos = positions[v];
                    int baseIdx = v * boneCount;
                    float effectiveStrength = strength * (perVertexScale != null ? perVertexScale[v] : 1f);

                    int cx = Mathf.FloorToInt(pos.x / cellSize);
                    int cy = Mathf.FloorToInt(pos.y / cellSize);
                    int cz = Mathf.FloorToInt(pos.z / cellSize);

                    // Accumulate preserved channels only (non-preserved already smoothed in Step 6c)
                    float totalPreservedW = 0f;
                    float[] accPreserved = new float[boneCount];

                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        long key = PackSpatialKey(cx + dx, cy + dy, cz + dz);
                        if (!grid.TryGetValue(key, out var cell)) continue;

                        for (int ci = 0; ci < cell.Count; ci++)
                        {
                            int j = cell[ci];
                            float distSq = (positions[j] - pos).sqrMagnitude;
                            if (distSq > radiusSq) continue;

                            float gaussW = Mathf.Exp(-distSq * invTwoSigmaSq);
                            float pRatio = preservedRatio[j];

                            // Preserved channels weighted by neighbor's preserved ratio
                            if (pRatio > 1e-6f)
                            {
                                float pw = gaussW * pRatio;
                                totalPreservedW += pw;
                                int jBase = j * boneCount;
                                foreach (int pb in preservedBoneIndices)
                                    if (pb < boneCount) accPreserved[pb] += weldedWeights[jBase + pb] * pw;
                            }
                        }
                    }

                    // Self-ratio gating: scale blend strength by vertex's own preserved ratio
                    // so non-preserved vertices don't receive preserved weight contamination.
                    float selfPRatio = preservedRatio[v];

                    // Blend preserved channels (gated by self preserved ratio)
                    if (totalPreservedW > 1e-7f && selfPRatio > 1e-6f)
                    {
                        float pBlend = effectiveStrength * selfPRatio;
                        float invW = 1f / totalPreservedW;
                        foreach (int pb in preservedBoneIndices)
                        {
                            if (pb >= boneCount) continue;
                            float avg = accPreserved[pb] * invW;
                            float current = weldedWeights[baseIdx + pb];
                            buffer[baseIdx + pb] = current + (avg - current) * pBlend;
                        }
                    }
                    else
                    {
                        foreach (int pb in preservedBoneIndices)
                            if (pb < boneCount)
                                buffer[baseIdx + pb] = weldedWeights[baseIdx + pb];
                    }

                    // Non-preserved channels: copy straight through (already smoothed in Step 6c)
                    for (int b = 0; b < boneCount; b++)
                        if (!preservedBoneIndices.Contains(b))
                            buffer[baseIdx + b] = weldedWeights[baseIdx + b];
                });

                System.Array.Copy(buffer, weldedWeights, totalFloats);
            }

            if (Verbose)
                BaviLog.Detail($"[Weight Transfer] Weight smoothing (spatial, preserved-only): {iterations} iterations, " +
                          $"radius={radius:F4}m, strength={strength:F2}, preserved bones={preservedBoneIndices.Count}");
        }

        // ════════════════════════════════════════════════════════════════
        // Preserved-Gated Smoothing (Topology)
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// Topology-based smoothing with preserved-weight gating. Same self-ratio gating
        /// logic as SmoothWeightsSpatialPreserved but uses mesh edge adjacency instead of
        /// spatial proximity.
        /// </summary>
        internal static void SmoothWeightsPreserved(float[] weldedWeights, int weldedCount, int boneCount,
            MeshAdjacency adjacency, int iterations, float strength,
            HashSet<int> preservedBoneIndices, float[] perVertexScale = null)
        {
            int totalFloats = weldedCount * boneCount;
            var buffer = new float[totalFloats];

            for (int iter = 0; iter < iterations; iter++)
            {
                // Compute per-vertex preserved weight ratio (refreshed each iteration)
                var preservedRatio = new float[weldedCount];
                for (int v = 0; v < weldedCount; v++)
                {
                    int off = v * boneCount;
                    float pTotal = 0f;
                    foreach (int pb in preservedBoneIndices)
                        if (pb < boneCount) pTotal += weldedWeights[off + pb];
                    preservedRatio[v] = Mathf.Clamp01(pTotal);
                }

                Parallel.For(0, weldedCount, v =>
                {
                    int baseIdx = v * boneCount;

                    if (v >= adjacency.VertexCount || adjacency.Neighbors[v].Length == 0)
                    {
                        System.Array.Copy(weldedWeights, baseIdx, buffer, baseIdx, boneCount);
                        return;
                    }

                    float effectiveStrength = strength * (perVertexScale != null ? perVertexScale[v] : 1f);
                    int[] neighbors = adjacency.Neighbors[v];

                    // Accumulate preserved channels only (non-preserved already smoothed in Step 6c)
                    float totalPreservedW = 0f;
                    float[] accPreserved = new float[boneCount];

                    for (int ni = 0; ni < neighbors.Length; ni++)
                    {
                        int j = neighbors[ni];
                        float pRatio = preservedRatio[j];

                        if (pRatio > 1e-6f)
                        {
                            totalPreservedW += pRatio;
                            int jBase = j * boneCount;
                            foreach (int pb in preservedBoneIndices)
                                if (pb < boneCount) accPreserved[pb] += weldedWeights[jBase + pb] * pRatio;
                        }
                    }

                    // Self-ratio gating: scale blend strength by vertex's own preserved ratio
                    float selfPRatio = preservedRatio[v];

                    // Blend preserved channels (gated by self preserved ratio)
                    if (totalPreservedW > 1e-7f && selfPRatio > 1e-6f)
                    {
                        float pBlend = effectiveStrength * selfPRatio;
                        float invW = 1f / totalPreservedW;
                        foreach (int pb in preservedBoneIndices)
                        {
                            if (pb >= boneCount) continue;
                            float avg = accPreserved[pb] * invW;
                            float current = weldedWeights[baseIdx + pb];
                            buffer[baseIdx + pb] = current + (avg - current) * pBlend;
                        }
                    }
                    else
                    {
                        foreach (int pb in preservedBoneIndices)
                            if (pb < boneCount)
                                buffer[baseIdx + pb] = weldedWeights[baseIdx + pb];
                    }

                    // Non-preserved channels: copy straight through (already smoothed in Step 6c)
                    for (int b = 0; b < boneCount; b++)
                        if (!preservedBoneIndices.Contains(b))
                            buffer[baseIdx + b] = weldedWeights[baseIdx + b];
                });

                System.Array.Copy(buffer, weldedWeights, totalFloats);
            }

            if (Verbose)
                BaviLog.Detail($"[Weight Transfer] Weight smoothing (topology, preserved-only): {iterations} iterations, " +
                          $"strength={strength:F2}, preserved bones={preservedBoneIndices.Count}");
        }

        private static long SpatialHashCell(Vector3 pos, float cellSize)
        {
            int x = Mathf.FloorToInt(pos.x / cellSize);
            int y = Mathf.FloorToInt(pos.y / cellSize);
            int z = Mathf.FloorToInt(pos.z / cellSize);
            return PackSpatialKey(x, y, z);
        }

        private static long PackSpatialKey(int x, int y, int z)
        {
            return ((long)(x & 0x1FFFFF)) | ((long)(y & 0x1FFFFF) << 21) | ((long)(z & 0x1FFFFF) << 42);
        }

        // ════════════════════════════════════════════════════════════════
        // X-Axis Mirror Smoothing
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// A bone name's other side, by Blender's rules for flipping a name (2.1.0, fifteenth round; it was Left, .L and _L
        /// as a suffix only, capitals as written, so Thigh_l, L_Thigh or "Left Thigh" found no pair):
        ///
        /// | Where | Flips |
        /// |---|---|
        /// | The end, after a separator (. _ - or a space), before any ".001"-like number | L ↔ R, l ↔ r (Thigh.L, Thigh_r, Thigh-L 001) |
        /// | The start, before a separator | L ↔ R, l ↔ r (L_Thigh, r.thigh) |
        /// | Anywhere, as a word | Left ↔ Right, left ↔ right, LEFT ↔ RIGHT (LeftUpperLeg, Breast_left) |
        ///
        /// Null when the name has no side.
        /// </summary>
        internal static string FlipSideName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            // A number at the end (".001", "_01") is kept as it is and looked past.
            var number = System.Text.RegularExpressions.Regex.Match(name, @"([._ -]\d+)$");
            string stem = number.Success ? name.Substring(0, number.Index) : name;
            string tail = number.Success ? number.Value : "";
            static bool Sep(char c) => c == '.' || c == '_' || c == '-' || c == ' ';
            static char Flip(char c) => c == 'L' ? 'R' : c == 'R' ? 'L' : c == 'l' ? 'r' : 'l';
            static bool Side(char c) => c == 'L' || c == 'R' || c == 'l' || c == 'r';
            if (stem.Length >= 2 && Side(stem[stem.Length - 1]) && Sep(stem[stem.Length - 2]))
                return stem.Substring(0, stem.Length - 1) + Flip(stem[stem.Length - 1]) + tail;
            if (stem.Length >= 2 && Side(stem[0]) && Sep(stem[1]))
                return Flip(stem[0]) + stem.Substring(1) + tail;
            foreach (var (a, b) in new[] { ("Left", "Right"), ("left", "right"), ("LEFT", "RIGHT"), ("Right", "Left"), ("right", "left"), ("RIGHT", "LEFT") })
            {
                int at = stem.IndexOf(a, System.StringComparison.Ordinal);
                if (at >= 0) return stem.Substring(0, at) + b + stem.Substring(at + a.Length) + tail;
            }
            return null;
        }

        /// <summary>
        /// Build a bone mirror mapping: for each bone index, returns the index of its L/R counterpart (by
        /// <see cref="FlipSideName"/>, else the same flipped name with capitals ignored). -1 means no mirror found.
        /// </summary>
        internal static int[] BuildBoneMirrorMap(string[] boneNames)
        {
            int count = boneNames.Length;
            var mirrorMap = new int[count];
            for (int i = 0; i < count; i++) mirrorMap[i] = -1;
            var exact = new Dictionary<string, int>(count);
            var folded = new Dictionary<string, int>(count, System.StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < count; i++)
                if (boneNames[i] != null)
                {
                    if (!exact.ContainsKey(boneNames[i])) exact[boneNames[i]] = i;
                    if (!folded.ContainsKey(boneNames[i])) folded[boneNames[i]] = i;
                }
            for (int i = 0; i < count; i++)
            {
                if (mirrorMap[i] >= 0) continue;
                string mirrored = FlipSideName(boneNames[i]);
                if (mirrored == null) continue;
                if ((exact.TryGetValue(mirrored, out int mi) || folded.TryGetValue(mirrored, out mi)) && mi != i && mirrorMap[mi] < 0)
                {
                    mirrorMap[i] = mi;
                    mirrorMap[mi] = i;
                }
            }
            int paired = 0;
            for (int i = 0; i < count; i++) if (mirrorMap[i] >= 0) paired++;
            if (Verbose)
                BaviLog.Detail($"[Weight Transfer] Bone mirror map: {paired / 2} L/R pairs found out of {count} bones");
            return mirrorMap;
        }

        /// <summary>
        /// MIRROR SMOOTHING: each vertex's weights averaged with those of the vertex nearest its mirror image (-x, y, z),
        /// within <paramref name="tolerance"/>; a left bone's weight with the mirror's right bone's, a centre bone's with the
        /// same bone's.
        ///
        /// | Case | Done (2.1.0, fifteenth round, after a review) |
        /// |---|---|
        /// | Finding the mirror | Each vertex on its own, the nearest to its mirror image, itself included (at 2·|x| from it), so a vertex on the centre line takes itself and its left and right bones are balanced. Until then the grid was keyed by the mirrored positions and searched round the mirror image again, so a pair formed only within half the tolerance of x = 0; and the pairing was greedy, so a pair could be taken over |
        /// | A left or right bone with no pair by name | Kept as it was (it was averaged as a centre bone, putting a left leg's weight on the right one); the vertex's weights are summed to what they were |
        /// | <paramref name="reach"/> | 0: the whole mesh. Else the strength fades to none at that distance from x = 0, (1 − (|x| / reach)²)², so the pass keeps to the centre |
        /// </summary>
        internal static void MirrorSmoothWeights(float[] weldedWeights, Vector3[] positions,
            int weldedCount, int boneCount, BoneSide[] boneSides, int[] boneMirrorMap,
            float tolerance, float strength, float reach = 0f)
        {
            if (weldedCount == 0 || tolerance <= 0f) return;

            float toleranceSq = tolerance * tolerance;
            float cellSize = tolerance * 2f;
            var grid = new Dictionary<long, List<int>>(weldedCount, new LongKeyComparer());
            for (int i = 0; i < weldedCount; i++)
            {
                long key = SpatialHashCell(positions[i], cellSize);
                if (!grid.TryGetValue(key, out var list))
                {
                    list = new List<int>(4);
                    grid[key] = list;
                }
                list.Add(i);
            }

            // Each vertex's mirror, found on its own (nothing written to another vertex's entry).
            var partner = new int[weldedCount];
            Parallel.For(0, weldedCount, v =>
            {
                Vector3 pos = positions[v];
                var mirrored = new Vector3(-pos.x, pos.y, pos.z);
                int best = -1;
                float bestSq = toleranceSq;
                float selfSq = 4f * pos.x * pos.x;
                if (selfSq < bestSq) { best = v; bestSq = selfSq; }
                int cx = Mathf.FloorToInt(mirrored.x / cellSize), cy = Mathf.FloorToInt(mirrored.y / cellSize), cz = Mathf.FloorToInt(mirrored.z / cellSize);
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!grid.TryGetValue(PackSpatialKey(cx + dx, cy + dy, cz + dz), out var cell)) continue;
                    foreach (int j in cell)
                    {
                        if (j == v) continue;
                        float dSq = (positions[j] - mirrored).sqrMagnitude;
                        if (dSq < bestSq) { bestSq = dSq; best = j; }
                    }
                }
                partner[v] = best;
            });

            if (Verbose)
            {
                int found = 0, self = 0;
                for (int v = 0; v < weldedCount; v++) { if (partner[v] == v) self++; else if (partner[v] >= 0) found++; }
                BaviLog.Detail($"[Weight Transfer] Mirror: {found} vertices with a mirror, {self} on the center line, {weldedCount - found - self} without");
            }

            var original = new float[weldedWeights.Length];
            System.Array.Copy(weldedWeights, original, weldedWeights.Length);

            Parallel.For(0, weldedCount, v =>
            {
                int m = partner[v];
                if (m < 0) return;
                float s = strength;
                if (reach > 0f)
                {
                    float ax = Mathf.Abs(positions[v].x);
                    if (ax >= reach) return;
                    float f = 1f - (ax / reach) * (ax / reach);
                    s *= f * f;
                }
                if (s <= 0f) return;
                int vBase = v * boneCount, mBase = m * boneCount;
                float sumBefore = 0f, sumAfter = 0f;
                for (int b = 0; b < boneCount; b++)
                {
                    sumBefore += original[vBase + b];
                    int mb = boneMirrorMap != null && b < boneMirrorMap.Length ? boneMirrorMap[b] : -1;
                    float mirrorWeight;
                    if (mb >= 0 && mb < boneCount) mirrorWeight = original[mBase + mb];           // a left/right pair: the mirror's other side
                    else if (boneSides != null && b < boneSides.Length && boneSides[b] != BoneSide.Center)
                    {
                        weldedWeights[vBase + b] = original[vBase + b];                          // a side bone with no pair: kept
                        sumAfter += weldedWeights[vBase + b];
                        continue;
                    }
                    else mirrorWeight = original[mBase + b];                                       // a centre bone: the same bone
                    float avg = (original[vBase + b] + mirrorWeight) * 0.5f;
                    weldedWeights[vBase + b] = Mathf.Lerp(original[vBase + b], avg, s);
                    sumAfter += weldedWeights[vBase + b];
                }
                // Summed to what it was (a kept side bone leaves the average short or over).
                if (sumAfter > 1e-8f && Mathf.Abs(sumAfter - sumBefore) > 1e-6f)
                {
                    float k = sumBefore / sumAfter;
                    for (int b = 0; b < boneCount; b++) weldedWeights[vBase + b] *= k;
                }
            });

            if (Verbose)
                BaviLog.Detail($"[Weight Transfer] Center smoothing applied: strength={strength:F2}, tolerance={tolerance:F4}m, reach={reach:F3}m");
        }

        /// <summary>
        /// MIRROR SMOOTHING ▸ CENTRE PASS (2.1.0, fifteenth round; the owner: "a pass targeted at the breasts or possibly other
        /// vertex groups/bones in which a additional smoothing pass across the center is applied at a larger radius", "constrained
        /// by distance for the affected region"). A spatial smoothing at its own radius of the vertices of a region near x = 0
        /// (in the mesh's own space, <see cref="WeldedSidePositions"/>), whose neighbours are every vertex within the radius, on
        /// both sides of the centre:
        ///
        /// | Part | Rule |
        /// |---|---|
        /// | How much a vertex moves | Strength × its region amount × (1 − (|x| / reach)²)²: full at the centre, none at the reach and past it |
        /// | Its neighbours | Every vertex within the radius, weighted (1 − d² / r²)², so the nearest count most |
        /// | Passes | Each from the weights the last one left |
        ///
        /// The weights of a vertex stay summed to 1 (an average of rows that are). A mirrored mesh stays mirrored. Returns the
        /// number of vertices it moved (any amount). The caller runs it after the cross-side suppression that follows mirror
        /// smoothing, which would otherwise take back the weight it lets cross the centre.
        /// </summary>
        internal static int CentreSmoothWeights(float[] weights, Vector3[] positions, int weldedCount, int boneCount,
            float[] region, float reach, float radius, int passes, float strength) =>
            CentreSmoothWeights(weights, positions, weldedCount, boneCount, region, reach, radius, passes, strength, out _);

        /// <summary>
        /// Per welded vertex, its distance to the source over <paramref name="limit"/>, at most 1: none on the source, full at
        /// the limit and past it, as Weight smoothing's Full strength at (2.1.0, twenty-first round: Center smoothing's second
        /// pass, so clothing on the skin keeps the body's weights between the breasts). Null when there is no limit.
        /// </summary>
        internal static float[] DistanceFalloff(float[] distances, float limit)
        {
            if (distances == null || limit <= 0f) return null;
            var scale = new float[distances.Length];
            for (int v = 0; v < scale.Length; v++) scale[v] = Mathf.Clamp01(distances[v] / limit);
            return scale;
        }

        /// <param name="distanceScale">Per welded vertex, how much of the pass it takes by its distance to the source (<see cref="DistanceFalloff"/>); null: all of it.</param>
        internal static int CentreSmoothWeights(float[] weights, Vector3[] positions, int weldedCount, int boneCount,
            float[] region, float reach, float radius, int passes, float strength, out float[] amount, float[] distanceScale = null)
        {
            amount = null;
            if (weights == null || positions == null || region == null || weldedCount == 0 || boneCount <= 0
                || reach <= 0f || radius <= 0f || passes <= 0 || strength <= 0f) return 0;
            amount = new float[weldedCount];
            var targets = new List<int>();
            for (int v = 0; v < weldedCount && v < region.Length; v++)
            {
                float ax = Mathf.Abs(positions[v].x);
                if (ax >= reach) continue;
                float f = 1f - (ax / reach) * (ax / reach);
                // Where it reaches (region × falloff × the distance falloff); the move itself is Strength times this.
                float a = Mathf.Clamp01(region[v]) * f * f;
                if (distanceScale != null && v < distanceScale.Length) a *= distanceScale[v];
                if (a * strength <= 1e-4f) continue;
                amount[v] = a;
                targets.Add(v);
            }
            if (targets.Count == 0) return 0;
            float[] amounts = amount;

            // The only vertices a target can reach: within reach + radius of the centre, in cells of the radius.
            float cell = radius;
            var grid = new Dictionary<long, List<int>>(1024, new LongKeyComparer());
            var bones = new bool[boneCount];
            for (int v = 0; v < weldedCount; v++)
            {
                if (Mathf.Abs(positions[v].x) >= reach + radius) continue;
                long key = SpatialHashCell(positions[v], cell);
                if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>(8);
                list.Add(v);
                int o = v * boneCount;
                for (int b = 0; b < boneCount; b++) if (weights[o + b] != 0f) bones[b] = true;
            }
            var used = new List<int>();
            for (int b = 0; b < boneCount; b++) if (bones[b]) used.Add(b);
            int[] usedBones = used.ToArray();
            float rSq = radius * radius;

            for (int pass = 0; pass < passes; pass++)
            {
                var before = (float[])weights.Clone();
                Parallel.For(0, targets.Count, t =>
                {
                    int v = targets[t];
                    Vector3 p = positions[v];
                    int cx = Mathf.FloorToInt(p.x / cell), cy = Mathf.FloorToInt(p.y / cell), cz = Mathf.FloorToInt(p.z / cell);
                    var sum = new float[usedBones.Length];
                    float total = 0f;
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (!grid.TryGetValue(PackSpatialKey(cx + dx, cy + dy, cz + dz), out var list)) continue;
                        foreach (int j in list)
                        {
                            float dSq = (positions[j] - p).sqrMagnitude;
                            if (dSq >= rSq) continue;
                            float k = 1f - dSq / rSq;
                            k *= k;
                            total += k;
                            int oj = j * boneCount;
                            for (int i = 0; i < usedBones.Length; i++) sum[i] += k * before[oj + usedBones[i]];
                        }
                    }
                    if (total <= 0f) return;
                    int ov = v * boneCount;
                    float a = Mathf.Clamp01(strength) * amounts[v];
                    for (int i = 0; i < usedBones.Length; i++)
                    {
                        int b = usedBones[i];
                        weights[ov + b] = Mathf.Lerp(before[ov + b], sum[i] / total, a);
                    }
                });
            }
            return targets.Count;
        }

        /// <summary>Puts back, by each vertex's centre-pass amount, the weights a later step changed (rows of <paramref name="stride"/>).</summary>
        internal static void KeepCentrePass(float[] weights, float[] before, float[] amount, int weldedCount, int stride)
        {
            if (weights == null || before == null || amount == null) return;
            for (int v = 0; v < weldedCount && v < amount.Length; v++)
            {
                float a = amount[v];
                if (a <= 0f) continue;
                int o = v * stride;
                for (int b = 0; b < stride; b++) weights[o + b] = Mathf.Lerp(weights[o + b], before[o + b], a);
            }
        }

        /// <summary>
        /// The centre pass's region per welded vertex: Vertex group, its painted amount (the most over a weld group); Bones,
        /// twice the weight on the bones whose names hold one of the words (capped at 1), then widened by
        /// <see cref="WeightInpaintingSettings.CentrePassWiden"/>, fading as (1 − d / widen)², so the vertices between two
        /// breasts count though their own weight is on the chest. Null when the region is empty.
        /// </summary>
        internal static float[] CentrePassRegionOf(WeightInpaintingSettings settings, float[] weldedWeights, Vector3[] positions,
            int weldedCount, int nSolveBones, int[] solveBoneToTarget, DenseWeightData targetExistingWeights, WeldMap tgtWeld)
        {
            var region = new float[weldedCount];
            if (settings.CentrePassRegion == CentreRegion.VertexGroup)
            {
                float[] group = settings.CentrePassGroupWeights;
                if (group == null || tgtWeld == null) return null;
                bool any = false;
                for (int v = 0; v < group.Length && v < tgtWeld.OriginalToWelded.Length; v++)
                {
                    int w = tgtWeld.OriginalToWelded[v];
                    if (w < 0 || w >= weldedCount) continue;
                    region[w] = Mathf.Max(region[w], Mathf.Clamp01(group[v]));
                    if (group[v] > 0f) any = true;
                }
                return any ? region : null;
            }
            string[] words = settings.CentrePassBoneWords;
            if (words == null || words.Length == 0) return null;
            var inRegion = new bool[nSolveBones];
            bool anyBone = false;
            for (int si = 0; si < nSolveBones; si++)
            {
                int tb = solveBoneToTarget[si];
                string name = targetExistingWeights?.BoneNames != null && tb < targetExistingWeights.BoneNames.Length ? targetExistingWeights.BoneNames[tb] : null;
                if (string.IsNullOrEmpty(name)) continue;
                foreach (string word in words)
                    if (!string.IsNullOrEmpty(word) && name.IndexOf(word, System.StringComparison.OrdinalIgnoreCase) >= 0) { inRegion[si] = anyBone = true; break; }
            }
            if (!anyBone) return null;
            var seed = new float[weldedCount];
            bool seeded = false;
            for (int v = 0; v < weldedCount; v++)
            {
                float s = 0f;
                int o = v * nSolveBones;
                for (int si = 0; si < nSolveBones; si++) if (inRegion[si]) s += weldedWeights[o + si];
                seed[v] = Mathf.Clamp01(2f * s);
                if (seed[v] > 0f) seeded = true;
            }
            if (!seeded) return null;
            // Widened by its own distance, fading to none there, near the centre only (the pass reaches no further).
            float radius = Mathf.Max(settings.CentrePassWiden, 1e-4f), reach = settings.CentrePassReach;
            var grid = new Dictionary<long, List<int>>(1024, new LongKeyComparer());
            for (int v = 0; v < weldedCount; v++)
            {
                if (seed[v] <= 0f || Mathf.Abs(positions[v].x) >= reach + radius) continue;
                long key = SpatialHashCell(positions[v], radius);
                if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>(8);
                list.Add(v);
            }
            float rSq = radius * radius;
            for (int v = 0; v < weldedCount; v++)
            {
                if (Mathf.Abs(positions[v].x) >= reach) continue;
                Vector3 p = positions[v];
                int cx = Mathf.FloorToInt(p.x / radius), cy = Mathf.FloorToInt(p.y / radius), cz = Mathf.FloorToInt(p.z / radius);
                float most = seed[v];
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!grid.TryGetValue(PackSpatialKey(cx + dx, cy + dy, cz + dz), out var list)) continue;
                    foreach (int j in list)
                    {
                        float dSq = (positions[j] - p).sqrMagnitude;
                        if (dSq >= rSq || seed[j] <= most) continue;
                        float f = 1f - Mathf.Sqrt(dSq) / radius;
                        most = Mathf.Max(most, seed[j] * f * f);
                    }
                }
                region[v] = most;
            }
            return region;
        }

        /// <summary>
        /// Classify target vertices as locked (preserve original weights entirely).
        /// A vertex is locked if: mask is 0, or its preserved bone weights dominate.
        /// </summary>
        internal static bool[] ClassifyLockedVertices(
            int vertexCount, int boneCount,
            DenseWeightData existingWeights,
            PreservedBoneInfo preserved, float[] mask)
        {
            var locked = new bool[vertexCount];
            for (int v = 0; v < vertexCount; v++)
            {
                if (mask != null && mask[v] <= 0f)
                {
                    locked[v] = true;
                    continue;
                }

                if (existingWeights == null || !preserved.HasLockedBones)
                    continue;

                float preservedWeight = 0f;
                float nonPreservedWeight = 0f;
                int existBoneCount = existingWeights.BoneCount;
                for (int b = 0; b < existBoneCount; b++)
                {
                    float w = existingWeights.GetWeight(v, b);
                    if (preserved.LockedBoneIndices.Contains(b))
                        preservedWeight += w;
                    else
                        nonPreservedWeight += w;
                }

                if (preservedWeight >= 0.999f)
                    locked[v] = true;
                else if (preservedWeight > 0.001f && nonPreservedWeight < 0.01f)
                    locked[v] = true;
            }
            return locked;
        }

        /// <summary>
        /// Build a weight array that only contains the target's existing locked weights.
        /// Used as fallback when the solver cannot run.
        /// </summary>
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

        /// <summary>
        /// A row of weights whose sum is at most this is empty (2.1.0, glove-finger build, page 45). Where every bone the body
        /// weighs at a point is locked, only float leftovers (denormals, about 1e-40) remain on the solved bones; 1 / sum was
        /// infinite and the row became NaN (a vertex skinned with NaN flies off). No real weight is this small.
        /// </summary>
        internal const float EmptyRow = 1e-30f;

        /// <summary>
        /// Matching ▸ Lock's bones put back after Smooth unmatched bones, which smooths every kept bone (2.1.0): a locked
        /// finger would otherwise take its neighbours' weights within the smoothing radius, the very thing the Lock prevents.
        /// The other bones of each vertex are scaled to fill the rest, as the post-process does.
        /// </summary>
        internal static void Relock(float[] fullWeights, DenseWeightData existingWeights, PreservedBoneInfo preserved,
            int vertexCount, int boneCount, bool[] isLocked, float minWeight)
        {
            if (preserved?.UserLocked == null || preserved.UserLocked.Count == 0 || existingWeights == null) return;
            var info = new PreservedBoneInfo { LockedBoneIndices = preserved.UserLocked, UserLocked = preserved.UserLocked };
            for (int v = 0; v < vertexCount; v++)
                if (isLocked == null || !isLocked[v])
                    PostProcessVertex(fullWeights, existingWeights, info, v, boneCount, false, minWeight);
        }

        internal static void PostProcess(
            float[] fullWeights, DenseWeightData existingWeights,
            PreservedBoneInfo preserved, int vertexCount, int boneCount,
            bool[] isLocked, float minWeight)
        {
            for (int v = 0; v < vertexCount; v++)
                PostProcessVertex(fullWeights, existingWeights, preserved, v, boneCount, isLocked[v], minWeight);
        }

        /// <summary>
        /// <see cref="PostProcess"/> for one vertex: a locked vertex is normalized; any other gets its preserved bones'
        /// weights back from <paramref name="existingWeights"/>, the rest scaled to fill what is left, tiny weights pruned.
        /// Also run on a vertex replaced after the post-process (the cross-target fix-up, 2.1.0).
        /// </summary>
        internal static void PostProcessVertex(
            float[] fullWeights, DenseWeightData existingWeights,
            PreservedBoneInfo preserved, int v, int boneCount, bool locked, float minWeight)
        {
            int offset = v * boneCount;

            if (locked)
            {
                // Normalize locked vertex weights to sum = 1
                float lockTotal = 0f;
                for (int b = 0; b < boneCount; b++)
                    lockTotal += fullWeights[offset + b];
                if (lockTotal > EmptyRow && Mathf.Abs(lockTotal - 1f) > 1e-6f)
                {
                    float inv = 1f / lockTotal;
                    for (int b = 0; b < boneCount; b++)
                        fullWeights[offset + b] *= inv;
                }
                return;
            }

            // Clamp negatives (and a NaN, which no comparison passes: 2.1.0, page 45)
            for (int b = 0; b < boneCount; b++)
                if (!(fullWeights[offset + b] >= 0f) || float.IsInfinity(fullWeights[offset + b]))
                    fullWeights[offset + b] = 0f;

            // Re-inject preserved weights from original data
            float preservedTotal = 0f;
            if (existingWeights != null && preserved.HasLockedBones)
            {
                foreach (int pb in preserved.LockedBoneIndices)
                {
                    if (pb >= boneCount) continue;
                    float pw = (pb < existingWeights.BoneCount)
                        ? existingWeights.GetWeight(v, pb) : 0f;
                    fullWeights[offset + pb] = pw;
                    preservedTotal += pw;
                }
            }

            // Scale non-preserved weights to fill remaining budget
            float nonPreservedTotal = 0f;
            for (int b = 0; b < boneCount; b++)
            {
                if (preserved.LockedBoneIndices.Contains(b)) continue;
                nonPreservedTotal += fullWeights[offset + b];
            }

            float availableBudget = 1f - preservedTotal;
            // Nothing solved here (an empty row: every bone the body weighs at this point is locked) while the locked bones leave
            // room: with Matching ▸ Lock, the vertex's own weights on the other bones fill it, as they were (2.1.0, page 45).
            // Without a Lock (the unmatched and PhysBone locks), as before: the locked weights are scaled up to 1 when written
            // (a review: an exactly empty row was never NaN, and changing it would change Default results; owner's call, W-8).
            if (!(nonPreservedTotal > EmptyRow) && availableBudget > 1e-4f && existingWeights != null && preserved.HasLockedBones
                && preserved.UserLocked != null && preserved.UserLocked.Count > 0)
            {
                int existBones = Mathf.Min(boneCount, existingWeights.BoneCount);
                for (int b = 0; b < existBones; b++)
                {
                    if (preserved.LockedBoneIndices.Contains(b)) continue;
                    fullWeights[offset + b] = existingWeights.GetWeight(v, b);
                    nonPreservedTotal += fullWeights[offset + b];
                }
            }
            if (nonPreservedTotal > EmptyRow && availableBudget > 0f)
            {
                float scale = availableBudget / nonPreservedTotal;
                for (int b = 0; b < boneCount; b++)
                {
                    if (preserved.LockedBoneIndices.Contains(b)) continue;
                    fullWeights[offset + b] *= scale;
                }
            }
            else if (availableBudget <= 0f)
            {
                for (int b = 0; b < boneCount; b++)
                    if (!preserved.LockedBoneIndices.Contains(b))
                        fullWeights[offset + b] = 0f;
            }

            // Prune tiny weights
            for (int b = 0; b < boneCount; b++)
            {
                if (preserved.LockedBoneIndices.Contains(b)) continue;
                if (fullWeights[offset + b] < minWeight)
                    fullWeights[offset + b] = 0f;
            }

            // Final normalization
            float finalNonPreserved = 0f;
            for (int b = 0; b < boneCount; b++)
            {
                if (preserved.LockedBoneIndices.Contains(b)) continue;
                finalNonPreserved += fullWeights[offset + b];
            }

            float finalBudget = 1f - preservedTotal;
            if (finalNonPreserved > EmptyRow && finalBudget > 0f
                && Mathf.Abs(finalNonPreserved - finalBudget) > 1e-6f)
            {
                float invSum = finalBudget / finalNonPreserved;
                for (int b = 0; b < boneCount; b++)
                {
                    if (preserved.LockedBoneIndices.Contains(b)) continue;
                    fullWeights[offset + b] *= invSum;
                }
            }
            else if (!preserved.HasLockedBones)
            {
                float finalSum = 0f;
                for (int b = 0; b < boneCount; b++)
                    finalSum += fullWeights[offset + b];
                if (finalSum > EmptyRow && Mathf.Abs(finalSum - 1f) > 1e-6f)
                {
                    float invSum = 1f / finalSum;
                    for (int b = 0; b < boneCount; b++)
                        fullWeights[offset + b] *= invSum;
                }
            }
        }

        // ════════════════════════════════════════════════════════════════
        // Diagnostics (temporary — remove once weight transfer is confirmed working)
        // ════════════════════════════════════════════════════════════════

        private static void LogRemapDiagnostics(
            float[] srcRemapped, int srcVertCount, int targetBoneCount,
            int[] solveBoneToTarget, int nSolveBones,
            Transform[] sourceBones, BoneMappingResult boneMapping,
            int tgtBoneCount)
        {
            // Accumulate total weight per target bone across all source vertices
            var totalPerBone = new double[targetBoneCount];
            for (int v = 0; v < srcVertCount; v++)
                for (int b = 0; b < targetBoneCount; b++)
                    totalPerBone[b] += srcRemapped[v * targetBoneCount + b];

            // Find top 5 bones by total remapped weight
            var ranked = new List<(int bone, double total)>();
            for (int b = 0; b < targetBoneCount; b++)
                if (totalPerBone[b] > 0.001)
                    ranked.Add((b, totalPerBone[b]));
            ranked.Sort((a, b) => b.total.CompareTo(a.total));

            var sb = new System.Text.StringBuilder();
            sb.Append("[Weight Transfer] DIAG remap: top bones by total remapped weight: ");
            for (int i = 0; i < Mathf.Min(8, ranked.Count); i++)
            {
                int boneIdx = ranked[i].bone;
                // Find bone name via reverse lookup
                string name = $"bone{boneIdx}";
                if (boneMapping.TargetToSource != null && boneIdx < boneMapping.TargetToSource.Length)
                {
                    int srcIdx = boneMapping.TargetToSource[boneIdx];
                    if (srcIdx >= 0 && srcIdx < sourceBones.Length && sourceBones[srcIdx] != null)
                        name = sourceBones[srcIdx].name;
                }
                sb.Append($"{name}={ranked[i].total:F1} ");
            }
            BaviLog.Detail(sb.ToString());

            // Check how many source verts have >90% weight on a single bone
            int singleDominant = 0;
            for (int v = 0; v < srcVertCount; v++)
            {
                float max = 0f;
                for (int b = 0; b < targetBoneCount; b++)
                {
                    float w = srcRemapped[v * targetBoneCount + b];
                    if (w > max) max = w;
                }
                if (max > 0.9f) singleDominant++;
            }
            BaviLog.Detail($"[Weight Transfer] DIAG remap: {singleDominant}/{srcVertCount} source verts have >90% on single bone");
        }

        private static void LogPositionDiagnostics(Vector3[] srcWeldedPos, Vector3[] tgtWeldedPos)
        {
            Vector3 srcMin = srcWeldedPos[0], srcMax = srcWeldedPos[0];
            for (int i = 1; i < srcWeldedPos.Length; i++)
            {
                srcMin = Vector3.Min(srcMin, srcWeldedPos[i]);
                srcMax = Vector3.Max(srcMax, srcWeldedPos[i]);
            }

            Vector3 tgtMin = tgtWeldedPos[0], tgtMax = tgtWeldedPos[0];
            for (int i = 1; i < tgtWeldedPos.Length; i++)
            {
                tgtMin = Vector3.Min(tgtMin, tgtWeldedPos[i]);
                tgtMax = Vector3.Max(tgtMax, tgtWeldedPos[i]);
            }

            // Check AABB overlap
            Vector3 overlapMin = Vector3.Max(srcMin, tgtMin);
            Vector3 overlapMax = Vector3.Min(srcMax, tgtMax);
            bool overlaps = overlapMin.x < overlapMax.x && overlapMin.y < overlapMax.y && overlapMin.z < overlapMax.z;

            // Find average nearest-neighbor distance from target to source
            float totalDist = 0f;
            int sampleCount = Mathf.Min(100, tgtWeldedPos.Length);
            int step = Mathf.Max(1, tgtWeldedPos.Length / sampleCount);
            for (int ti = 0; ti < tgtWeldedPos.Length; ti += step)
            {
                float minDist = float.MaxValue;
                for (int si = 0; si < srcWeldedPos.Length; si++)
                {
                    float d = (tgtWeldedPos[ti] - srcWeldedPos[si]).sqrMagnitude;
                    if (d < minDist) minDist = d;
                }
                totalDist += Mathf.Sqrt(minDist);
            }
            float avgDist = totalDist / (tgtWeldedPos.Length / step);

            BaviLog.Detail($"[Weight Transfer] DIAG positions: src AABB=[{srcMin}, {srcMax}], tgt AABB=[{tgtMin}, {tgtMax}]");
            BaviLog.Detail($"[Weight Transfer] DIAG positions: overlap={overlaps}, avg nearest tgt→src dist={avgDist:F4}");
        }

        private static void LogHeatResultDiagnostics(
            float[] tgtWeldedSolved, int tgtWeldedCount, int nSolveBones,
            int[] solveBoneToTarget, int targetBoneCount,
            BoneMappingResult boneMapping, DenseWeightData sourceWeights)
        {
            // Total weight per solve bone across all target welded verts
            var totalPerBone = new double[nSolveBones];
            for (int wi = 0; wi < tgtWeldedCount; wi++)
                for (int si = 0; si < nSolveBones; si++)
                    totalPerBone[si] += tgtWeldedSolved[wi * nSolveBones + si];

            var ranked = new List<(int si, double total)>();
            for (int si = 0; si < nSolveBones; si++)
                if (totalPerBone[si] > 0.001)
                    ranked.Add((si, totalPerBone[si]));
            ranked.Sort((a, b) => b.total.CompareTo(a.total));

            var sb = new System.Text.StringBuilder();
            sb.Append("[Weight Transfer] DIAG heat output: top bones by total solved weight: ");
            for (int i = 0; i < Mathf.Min(8, ranked.Count); i++)
            {
                int si = ranked[i].si;
                int tgtBone = solveBoneToTarget[si];
                string name = $"tgtBone{tgtBone}";
                if (boneMapping.TargetToSource != null && tgtBone < boneMapping.TargetToSource.Length)
                {
                    int srcIdx = boneMapping.TargetToSource[tgtBone];
                    if (srcIdx >= 0 && srcIdx < sourceWeights.Bones.Length && sourceWeights.Bones[srcIdx] != null)
                        name = sourceWeights.Bones[srcIdx].name;
                }
                sb.Append($"{name}={ranked[i].total:F1} ");
            }
            BaviLog.Detail(sb.ToString());

            // Sample a few target welded verts at different positions
            int[] samples = { 0, tgtWeldedCount / 4, tgtWeldedCount / 2, 3 * tgtWeldedCount / 4, tgtWeldedCount - 1 };
            foreach (int wi in samples)
            {
                if (wi < 0 || wi >= tgtWeldedCount) continue;
                var top = new List<(int si, float w)>();
                for (int si = 0; si < nSolveBones; si++)
                {
                    float w = tgtWeldedSolved[wi * nSolveBones + si];
                    if (w > 0.001f) top.Add((si, w));
                }
                top.Sort((a, b) => b.w.CompareTo(a.w));
                var vsb = new System.Text.StringBuilder();
                vsb.Append($"[Weight Transfer] DIAG heat v{wi}: ");
                for (int i = 0; i < Mathf.Min(4, top.Count); i++)
                {
                    int tgtBone = solveBoneToTarget[top[i].si];
                    string name = $"tgtBone{tgtBone}";
                    if (boneMapping.TargetToSource != null && tgtBone < boneMapping.TargetToSource.Length)
                    {
                        int srcIdx = boneMapping.TargetToSource[tgtBone];
                        if (srcIdx >= 0 && srcIdx < sourceWeights.Bones.Length && sourceWeights.Bones[srcIdx] != null)
                            name = sourceWeights.Bones[srcIdx].name;
                    }
                    vsb.Append($"{name}={top[i].w:F4} ");
                }
                BaviLog.Detail(vsb.ToString());
            }
        }
    }
}
