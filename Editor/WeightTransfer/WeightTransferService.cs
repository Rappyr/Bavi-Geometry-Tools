using System.Globalization;
using System;
using BaviGeometry.Native;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using BaviGeometry.Common;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.WeightTransfer
{

    /// <summary>
    /// Resolves to a per-target mask via <see cref="TransferMaskResolver"/>.
    /// When <see cref="MaskName"/> is null/empty no mask is applied (default).
    /// </summary>

    /// <summary>
    /// Core weight transfer service using the heat solver for inpainting.
    /// </summary>
    public static class WeightTransferService
    {
        /// <summary>
        /// Run one weight transfer request. Every call writes a run log under Logs/Bavi-Geometry/
        /// WeightTransfer (settings, this run's Console lines, per-bone numbers, timings); see
        /// Docs/11-run-logs.md. The work itself is in <see cref="ExecuteCore"/>.
        /// </summary>
        public static WeightTransferResult Execute(
            WeightTransferRequest request,
            Dictionary<int, Mesh> originalMeshes = null)
        {
            string subject = request?.SourceRenderer != null ? request.SourceRenderer.name : "no-source";
            using (RunLog log = RunLog.Begin("WeightTransfer", subject, "[Weight Transfer]"))
            {
                WeightTransferResult result = null;
                try
                {
                    result = ExecuteCore(request, originalMeshes, log);
                }
                catch (Exception e)
                {
                    log.Error("Unhandled exception: " + e);
                    throw;
                }
                finally
                {
                    log.End(result != null && result.Success);
                }
                return result;
            }
        }

        static WeightTransferResult ExecuteCore(
            WeightTransferRequest request,
            Dictionary<int, Mesh> originalMeshes,
            RunLog log)
        {
            var result = new WeightTransferResult();
            var totalTimer = Stopwatch.StartNew();

            // Clear previous visualization data
            VisualizationData.Clear();

            if (request.SourceRenderer == null || request.SourceRenderer.sharedMesh == null)
            {
                Debug.LogWarning("[Weight Transfer] Source renderer or mesh is null.");
                result.Success = false;
                return result;
            }

            if (request.Targets == null || request.Targets.Count == 0)
            {
                Debug.LogWarning("[Weight Transfer] No targets specified.");
                result.Success = false;
                return result;
            }

            // Both methods solve in the native DLL; without it nothing correct can be written (2.0.110:
            // it used to say "Point Cloud Heat runs instead" and then write mostly-zero weights).
            if (!NativeSolvers.IsAvailable)
            {
                Debug.LogError("[Weight Transfer] Weight Transfer needs GeometrySolvers.dll, which did not load. Nothing was changed. " + NativeSolvers.UnavailableReason);
                result.Success = false;
                return result;
            }

            // A mesh that is open in the Mesh Editor is a working copy carrying preview state:
            // refuse to read it as a source or replace it as a target.
            if (EditSessionLock.IsLocked(request.SourceRenderer) || EditSessionLock.IsLocked(request.SourceRenderer.sharedMesh))
            {
                Debug.LogError("[Weight Transfer] Source is open in the Mesh Editor. " + EditSessionLock.RefusalMessage);
                result.Success = false;
                return result;
            }
            for (int t = 0; t < request.Targets.Count; t++)
            {
                SkinnedMeshRenderer lockedTarget = request.Targets[t].Renderer;
                if (EditSessionLock.IsLocked(lockedTarget) || (lockedTarget != null && EditSessionLock.IsLocked(lockedTarget.sharedMesh)))
                {
                    Debug.LogError($"[Weight Transfer] Target '{lockedTarget.name}' is open in the Mesh Editor. " + EditSessionLock.RefusalMessage);
                    result.Success = false;
                    return result;
                }
            }

            bool verbose = request.VerboseLogging;

            log.Section("Request");
            log.Setting("source", request.SourceRenderer.name + " / mesh " + request.SourceRenderer.sharedMesh.name);
            log.Setting("sourceVertices", request.SourceRenderer.sharedMesh.vertexCount);
            log.Setting("sourceBones", request.SourceRenderer.bones != null ? request.SourceRenderer.bones.Length : 0);
            log.Setting("targets", request.Targets.Count);
            log.Section("Settings");
            log.Settings(request);

            // The source's weighted bones the targets lack or name differently (2.1.0, twenty-third round): always in the log,
            // the problems (renamed, humanoid missing) in the Console too; before, only with Verbose logging, as names alone.
            var checkTargets = new List<SkinnedMeshRenderer>();
            foreach (WeightTransferTarget t in request.Targets) if (t?.Renderer != null) checkTargets.Add(t.Renderer);
            BoneNameCheck.Report boneCheck = BoneNameCheck.Check(request.SourceRenderer, checkTargets, BoneNameCheck.HumanoidBones(request.SourceRenderer),
                BoneNameCheck.Feet(request.SourceRenderer));
            if (boneCheck.Findings.Count > 0)
            {
                log.Section("Bone names");
                List<string> lines = BoneNameCheck.LogLines(boneCheck);
                // A warning line for each bone warned of; the toes (twenty-fifth round: usually fine) as plain lines.
                for (int i = 0; i < lines.Count; i++)
                {
                    if (boneCheck.Findings[i].Toe) log.Line(lines[i]);
                    else log.Warning(lines[i]);
                }
                if (boneCheck.HasProblem)
                    Debug.LogWarning("[Weight Transfer] " + string.Join(" ", BoneNameCheck.Sentences(boneCheck, int.MaxValue)).Replace('\u00A0', ' '));
            }
            log.Section("Run");

            // Extract source weights
            var phaseTimer = Stopwatch.StartNew();
            DenseWeightData sourceWeights = BoneWeightExtractor.Extract(request.SourceRenderer);
            if (verbose)
                BaviLog.Detail($"[Weight Transfer] Source weights extracted: {sourceWeights.VertexCount} vertices, " +
                          $"{sourceWeights.BoneCount} bones ({phaseTimer.ElapsedMilliseconds}ms)");

            // Extract source world-space positions, with the source's held shapes (2.1.0; the request's field was never
            // read before: the window's Blendshape Activation section did nothing and went in 2.0.90).
            // 2.1.0, Active shapes: every shape at 0 except the active ones, in both position modes (the owner: "by default
            // they are set to 0"); shrink keys never on.
            var heldMissing = new List<string>();
            var heldShrink = new List<string>();
            List<BlendShapeActivation> held = ActiveShapes.Source(request.SourceRenderer.sharedMesh, request.SourceBlendShapes, heldMissing, heldShrink, request.ShrinkByName);
            if (heldMissing.Count > 0)
                Debug.LogWarning($"[Weight Transfer] Active on the source but not on its mesh, so not on: {string.Join(", ", heldMissing)}.");
            if (heldShrink.Count > 0)
                Debug.LogWarning($"[Weight Transfer] Shrink keys are never on while measuring: {string.Join(", ", heldShrink)}.");
            if (held != null)
            {
                var parts = new List<string>();
                foreach (BlendShapeActivation h in held) parts.Add($"{h.Name} {h.Weight:0.##}");
                log.Setting("sourceShapesHeld", string.Join(", ", parts));
            }
            // 2.1.0, thirteenth round: Default pose or Legs spread measure every mesh on a hidden copy of the skeleton; Scene
            // (the default) leaves this path as it was.
            SkeletonCopy posed = null;
            if (request.PositionMode == PositionMode.BakedPose && request.TransferPose != TransferPose.Scene)
            {
                var all = new List<SkinnedMeshRenderer> { request.SourceRenderer };
                foreach (WeightTransferTarget t in request.Targets) if (t != null && t.Renderer != null) all.Add(t.Renderer);
                posed = SkeletonCopy.Of(all);
                posed.SetDefaultPose(request.SourceRenderer);
                if (request.TransferPose == TransferPose.LegsSpread) posed.SpreadLegs(request.LegSpreadDegrees);
                log.Setting("transferPose", request.TransferPose + (request.TransferPose == TransferPose.LegsSpread ? $" {request.LegSpreadDegrees:0.#}°" : ""));
            }
            try
            {
            Vector3[] sourceWorldPositions = posed != null ? posed.Bake(request.SourceRenderer, held)
                : ExtractPositions(request.SourceRenderer, request.PositionMode, held);
            int[] sourceTriangles = request.SourceRenderer.sharedMesh.triangles;
            result.PreviewOnly = request.PreviewOnly;
            result.SourcePositions = sourceWorldPositions;
            result.SourceTriangles = sourceTriangles;
            if (verbose)
                BaviLog.Detail($"[Weight Transfer] Source mesh: {sourceWorldPositions.Length} vertices, " +
                          $"{sourceTriangles.Length / 3} triangles (mode={request.PositionMode})");

            // ── Pending SP results for cross-target fixup ──
            var pendingSP = new List<PendingSPResult>();
            bool usingSP = request.Method == WeightTransferMethod.SurfaceProjection
                && NativeSolvers.IsAvailable
                && sourceTriangles != null && sourceTriangles.Length >= 3;
            // Matching ▸ Lock (2.1.0, glove-finger build): the groups and the picked bones, resolved on each target below.
            BoneLock boneLock = request.Lock != null && !request.Lock.IsEmpty ? request.Lock : null;
            if (boneLock != null)
            {
                log.Setting("lock", boneLock.Describe() + (boneLock.Bones != null && boneLock.Bones.Count > 0 ? " (" + string.Join(", ", boneLock.Bones) + ")" : ""));
                // A run-log line, not a Console warning: Hands and fingers is on by default, and a source without a humanoid Animator
                // is not a mistake.
                if ((boneLock.Fingers || boneLock.Hands || boneLock.Toes) && BoneLock.HumanoidAnimator(request.SourceRenderer) == null)
                    log.Line("Lock: the source has no humanoid Animator, so Fingers, Hands and Toes lock nothing (bones picked by name still do).");
            }
            int lockedTargets = 0;
            log.Metric("source.vertices", sourceWeights.VertexCount);
            log.Metric("source.bones", sourceWeights.BoneCount);
            log.Metric("methodUsed", usingSP ? "SurfaceProjection" : "HeatDiffusion");

            foreach (var target in request.Targets)
            {
                if (!target.IsEnabled || target.Renderer == null) continue;

                Mesh baseMesh = target.Renderer.sharedMesh;
                if (baseMesh == null || !baseMesh.isReadable)
                {
                    if (baseMesh != null && MeshReadWrite.TryEnable(baseMesh))
                    {
                        baseMesh = target.Renderer.sharedMesh;
                    }
                    else
                    {
                        Debug.LogWarning($"[Weight Transfer] Skipping '{target.Name}': mesh is null or not readable.");
                        continue;
                    }
                }

                if (!request.IsBuildMode && !request.PreviewOnly && originalMeshes != null)
                {
                    int renderId = target.Renderer.GetInstanceID();
                    if (!originalMeshes.ContainsKey(renderId))
                        originalMeshes[renderId] = target.Renderer.sharedMesh;
                    baseMesh = target.Renderer.sharedMesh;
                }

                phaseTimer.Restart();

                // Extract target's existing weights
                DenseWeightData targetExisting = BoneWeightExtractor.Extract(target.Renderer);

                // Build bone mapping
                BoneMappingResult boneMapping = BoneMapper.BuildMapping(
                    sourceWeights.Bones, target.Renderer.bones);

                // Build preserved bone set
                var preserved = new PreservedBoneInfo();
                int autoLockedCount = 0;
                if (boneMapping.TargetToSource != null)
                {
                    Transform[] targetBones = target.Renderer.bones;
                    for (int b = 0; b < boneMapping.TargetToSource.Length; b++)
                    {
                        if (boneMapping.TargetToSource[b] < 0)
                        {
                            preserved.LockedBoneIndices.Add(b);
                            if (targetBones != null && b < targetBones.Length && targetBones[b] != null)
                                preserved.LockedBoneNames.Add(targetBones[b].name);
                            autoLockedCount++;
                        }
                    }
                }

                if (autoLockedCount > 0 && verbose)
                {
                    BaviLog.Detail($"[Weight Transfer] {target.Name}: {autoLockedCount} unmapped target bones auto-locked " +
                              "(no source equivalent — weights preserved).");
                }

                // Augment with VRCPhysBone detection
                if (request.AvatarRoot != null)
                {
                    var detected = PhysBoneDetector.Detect(request.AvatarRoot, target.Renderer);
                    if (detected.HasLockedBones)
                    {
                        int before = preserved.LockedBoneIndices.Count;
                        preserved.LockedBoneIndices.UnionWith(detected.LockedBoneIndices);
                        preserved.LockedBoneNames.AddRange(detected.LockedBoneNames);
                        int added = preserved.LockedBoneIndices.Count - before;
                        if (added > 0 && verbose)
                        {
                            BaviLog.Detail($"[Weight Transfer] {target.Name}: {added} additional bones locked " +
                                      $"via VRCPhysBone detection (chains: {string.Join(", ", detected.LockedBoneNames)})");
                        }
                    }

                    if (request.AdditionalPhysBoneNames != null)
                    {
                        var manual = PhysBoneDetector.FromBoneNames(
                            request.AdditionalPhysBoneNames, target.Renderer);
                        preserved.LockedBoneIndices.UnionWith(manual.LockedBoneIndices);
                        preserved.LockedBoneNames.AddRange(manual.LockedBoneNames);
                    }
                }

                // Matching ▸ Lock (2.1.0, glove-finger build; page 45, idea 1): its bones keep the outfit's own weights whatever
                // Unmatched bones says. With Solve them too only the Lock's bones stay kept (the unmatched ones are solved).
                PreservedBoneMode preservedMode = request.PreservedBoneMode;
                bool[] lockedVertices = null;
                if (boneLock != null)
                {
                    HashSet<int> userLocked = boneLock.Resolve(request.SourceRenderer, sourceWeights.Bones, target.Renderer.bones, boneMapping);
                    if (userLocked.Count > 0)
                    {
                        if (preservedMode == PreservedBoneMode.Disabled)
                        {
                            preserved = new PreservedBoneInfo();
                            preservedMode = PreservedBoneMode.PreserveUnmatched;
                        }
                        Transform[] targetBones = target.Renderer.bones;
                        foreach (int b in userLocked)
                            if (preserved.LockedBoneIndices.Add(b) && targetBones[b] != null) preserved.LockedBoneNames.Add(targetBones[b].name);
                        preserved.UserLocked = userLocked;
                        preserved.Redirect = BoneLock.Redirects(userLocked, preserved.LockedBoneIndices, targetBones);
                        lockedVertices = LockedVertices(targetExisting, userLocked, out int whole, out int some);
                        lockedTargets++;
                        log.Line($"Lock on '{target.Name}': {userLocked.Count} bones; {some} vertices carry their weight, {whole} of them all of it.");
                        if (verbose)
                            BaviLog.Detail($"[Weight Transfer] {target.Name}: Lock keeps {userLocked.Count} bones' weights " +
                                           $"({some} vertices carry them, {whole} wholly); the body's weight on them goes to: " +
                                           string.Join(", ", RedirectNames(preserved.Redirect, targetBones)));
                    }
                    else log.Line($"Lock on '{target.Name}': none of its bones.");
                }

                if (verbose)
                {
                    BaviLog.Detail($"[Weight Transfer] {target.Name}: {boneMapping.MappedCount}/{sourceWeights.BoneCount} bones mapped, " +
                              $"{preserved.LockedBoneIndices.Count} bones preserved (unmapped + physics)");

                    if (preserved.LockedBoneNames.Count > 0)
                    {
                        BaviLog.Detail($"[Weight Transfer] {target.Name}: preserved bone names: " +
                                  string.Join(", ", preserved.LockedBoneNames));
                    }
                }

                if (verbose && boneMapping.UnmappedSourceNames.Count > 0)
                {
                    Debug.LogWarning($"[Weight Transfer] {target.Name}: unmapped source bones: " +
                                     string.Join(", ", boneMapping.UnmappedSourceNames));
                }

                // ── Resolve per-target mask ──
                // Falls back to legacy single TransferMask when MaskSpec is null
                // or the named mask is missing on this target.
                float[] effectiveMask = request.TransferMask;
                if (request.MaskSpec != null && !string.IsNullOrEmpty(request.MaskSpec.MaskName))
                {
                    var resolved = TransferMaskResolver.Resolve(target.Renderer, request.MaskSpec, verbose);
                    if (resolved != null)
                    {
                        effectiveMask = resolved;
                        if (verbose)
                            BaviLog.Detail($"[Weight Transfer] {target.Name}: using mask '{request.MaskSpec.MaskName}'" +
                                      (request.MaskSpec.Invert ? " (inverted)" : "") + ".");
                    }
                    else if (request.MaskSpec.SkipTargetsMissingMask)
                    {
                        Debug.LogWarning($"[Weight Transfer] Skipping '{target.Name}': mask '{request.MaskSpec.MaskName}' not available.");
                        continue;
                    }
                    else if (verbose)
                    {
                        Debug.LogWarning($"[Weight Transfer] {target.Name}: mask '{request.MaskSpec.MaskName}' missing — transferring unmasked.");
                    }
                }

                // Extract target world-space positions
                List<BlendShapeActivation> targetActive = ActiveShapes.Target(target.Renderer, request.TargetShapesActive, byName: request.ShrinkByName);
                if (targetActive != null) log.Setting($"targetShapesActive.{target.Name}", ActiveShapes.Describe(targetActive));
                Vector3[] targetWorldPositions = posed != null ? posed.Bake(target.Renderer, targetActive)
                    : ExtractPositions(target.Renderer, request.PositionMode, targetActive);

                if (verbose)
                    BaviLog.Detail($"[Weight Transfer] {target.Name}: {targetWorldPositions.Length} target vertices ({phaseTimer.ElapsedMilliseconds}ms)");
                phaseTimer.Restart();

                // Solve weights via merge-and-solve heat diffusion
                int targetBoneCount = target.Renderer.bones.Length;
                var inpaintSettings = new WeightInpaintingSettings
                {
                    NNeighbors = request.NNeighbors,
                    TCoef = request.TCoef,
                    MinWeight = request.MinWeight,
                    ProximityBlendEnabled = request.ProximityBlendEnabled,
                    ProximityBlendMode = request.ProximityBlendMode,
                    ProximityCloseThreshold = request.ProximityCloseThreshold,
                    ProximityFarThreshold = request.ProximityFarThreshold,
                    CrossSideSuppressionEnabled = request.CrossSideSuppressionEnabled,
                    CrossSideCenterWidth = request.CrossSideCenterWidth,
                    CrossSideBoneCenterThreshold = request.CrossSideBoneCenterThreshold,
                    CrossSideSampleRadius = request.CrossSideSampleRadius,
                    SmoothingEnabled = request.SmoothingEnabled,
                    SmoothingMode = request.SmoothingMode,
                    SmoothingIterations = request.SmoothingIterations,
                    SmoothingStrength = request.SmoothingStrength,
                    SpatialSmoothRadius = request.SpatialSmoothRadius,
                    SmoothingDistanceLimit = request.SmoothingDistanceLimit,
                    MirrorSmoothingEnabled = request.MirrorSmoothingEnabled,
                    MirrorSmoothingStrength = request.MirrorSmoothingStrength,
                    MirrorTolerance = request.MirrorTolerance,
                    CentrePassEnabled = request.CentrePassEnabled,
                    CentrePassRegion = request.CentrePassRegion,
                    CentrePassBoneWords = CentreWords(request.CentrePassBones),
                    CentrePassGroupWeights = request.CentrePassEnabled && request.MirrorSmoothingEnabled
                        && request.CentrePassRegion == CentreRegion.VertexGroup && !string.IsNullOrEmpty(request.CentrePassGroup)
                        ? TransferMaskResolver.Resolve(target.Renderer, new TransferMaskSpec { MaskName = request.CentrePassGroup }, verbose)
                        : null,
                    CentrePassReach = request.CentrePassReach,
                    CentrePassRadius = request.CentrePassRadius,
                    CentrePassStrength = request.CentrePassStrength,
                    CentrePassPasses = request.CentrePassPasses,
                    CentrePassWiden = request.CentrePassWiden,
                    CentrePassDistanceLimit = request.CentrePassDistanceLimit,
                    // The checks and the fill smoothing (2.1.0, twentieth round: core settings, each its own switch; until then
                    // behind Settings ▸ Smoothing ▸ Experimental). Soft anchors and the four-bone limit have no row (page 44).
                    AnchorAutoFloor = request.AnchorAutoFloor,
                    NormalCheck = request.NormalCheck,
                    NormalMaxAngle = request.NormalMaxAngle,
                    TearCheck = request.TearCheck,
                    TearMaxStretch = request.TearMaxStretch,
                    SoftAnchors = request.SoftAnchors,
                    SmoothFilledIn = request.SmoothFilledIn,
                    SmoothFourBoneLimit = request.SmoothFourBoneLimit,
                    MirrorReach = request.MirrorReach,
                    TargetName = target.Name,
                    PreservedBoneMode = preservedMode,
                    SmoothPreservedBones = request.SmoothPreservedBones,
                    SmoothAcrossMask = request.SmoothAcrossMask
                };
                // A Generate records what each step after matching changed, for the viewer (2.1.0); a plain run records nothing.
                if (request.PreviewOnly) inpaintSettings.Steps = new WeightStepRecord { Mask = effectiveMask };
                // Left and right are asked in the target's own mesh space, where its bones' sides are read (2.1.0).
                inpaintSettings.SidePositions = SidePositions(target.Renderer, out inpaintSettings.SideScaleX);

                int[] targetTriangles = baseMesh.triangles;
                Matrix4x4[] targetBindPoses = baseMesh.bindposes;

                float[] fullWeights;
                bool[] forceAnchoredVertices = null;
                // The vertices the post-process keeps as they were (masked out, or on preserved bones only): the SP
                // cross-target fixup's rule, and the viewer's "kept" colour (2.1.0).
                bool[] keptVertices = WeightHeatSolver.ClassifyLockedVertices(targetWorldPositions.Length, targetBoneCount, targetExisting,
                    preservedMode == PreservedBoneMode.PreserveAllWeights ? preserved : new PreservedBoneInfo(), effectiveMask);
                if (usingSP)
                {
                    fullWeights = SurfaceProjectionWeightSolver.Solve(
                        sourceWorldPositions, sourceWeights,
                        targetWorldPositions, targetExisting,
                        boneMapping, targetBoneCount,
                        preserved, inpaintSettings, sourceTriangles, effectiveMask,
                        targetTriangles, targetBindPoses,
                        request.AnchorDistance, request.AnchorAutoMultiplier,
                        request.VisibilityFiltering,
                        out forceAnchoredVertices,
                        verbose,
                        target.Renderer.GetInstanceID());
                }
                else
                {
                    if (request.Method == WeightTransferMethod.SurfaceProjection)
                        Debug.LogWarning("[Weight Transfer] Surface Projection unavailable (DLL missing or no source triangles). Falling back to Heat Diffusion.");

                    fullWeights = WeightHeatSolver.Solve(
                        sourceWorldPositions, sourceWeights,
                        targetWorldPositions, targetExisting,
                        boneMapping, targetBoneCount,
                        preserved, inpaintSettings, sourceTriangles, effectiveMask,
                        targetTriangles, targetBindPoses,
                        verbose);

                    // Cache minimal visualization data for heat solver (surface distance only)
                    CacheHeatVisualizationData(target.Renderer.GetInstanceID(),
                        targetWorldPositions, sourceWorldPositions, sourceTriangles);
                }

                long solveMs = phaseTimer.ElapsedMilliseconds;
                if (verbose)
                    BaviLog.Detail($"[Weight Transfer] {target.Name}: weight solve completed ({solveMs}ms)");
                phaseTimer.Restart();

                // For SP: defer output so we can do cross-target fixup first
                if (usingSP && forceAnchoredVertices != null)
                {
                    pendingSP.Add(new PendingSPResult
                    {
                        Target = target,
                        BaseMesh = baseMesh,
                        FullWeights = fullWeights,
                        WorldPositions = targetWorldPositions,
                        ForceAnchoredVertices = forceAnchoredVertices,
                        TargetBoneCount = targetBoneCount,
                        Preserved = preserved,
                        BoneMapping = boneMapping,
                        TargetBones = target.Renderer.bones,
                        Existing = targetExisting,
                        Mask = effectiveMask,
                        // The vertices the post-process kept as they were (masked out, or on preserved bones only).
                        Locked = keptVertices,
                        LockedVertices = lockedVertices,
                        Mode = preservedMode,
                        Steps = inpaintSettings.Steps
                    });
                    continue;
                }

                // Write output (heat solver path — immediate)
                WriteTargetOutput(target, baseMesh, fullWeights, targetBoneCount,
                    preserved, boneMapping, request, result, ref phaseTimer, verbose, log, keptVertices, targetWorldPositions, inpaintSettings.Steps, lockedVertices);
            }

            // Warned only when bones picked by name are found nowhere: the groups (on by default) find nothing on a skirt or shoes.
            if (boneLock != null && lockedTargets == 0 && boneLock.Bones != null && boneLock.Bones.Count > 0)
                Debug.LogWarning($"[Weight Transfer] Lock ({boneLock.Describe()}): none of the meshes has these bones, so nothing was locked.");

            // ── Cross-target IDW fixup for SP targets ──
            if (pendingSP.Count > 0)
            {
                // The viewer's record of what the fix-up changed (Generate only; it only reads).
                var fixupBefore = new Dictionary<PendingSPResult, float[]>();
                foreach (var sp in pendingSP)
                    if (sp.Steps != null && System.Array.IndexOf(sp.ForceAnchoredVertices, true) >= 0)
                        fixupBefore[sp] = WeightStepRecord.Before(sp.FullWeights);
                CrossTargetForceAnchorFixup(pendingSP, request.MinWeight, verbose);
                foreach (var pair in fixupBefore)
                    pair.Key.Steps.RecordUnwelded(WeightStep.Islands, pair.Value, pair.Key.FullWeights, pair.Key.TargetBoneCount);

                foreach (var sp in pendingSP)
                {
                    phaseTimer.Restart();
                    WriteTargetOutput(sp.Target, sp.BaseMesh, sp.FullWeights, sp.TargetBoneCount,
                        sp.Preserved, sp.BoneMapping, request, result, ref phaseTimer, verbose, log, sp.Locked, sp.WorldPositions, sp.Steps, sp.LockedVertices);
                }
            }

            }
            finally
            {
                posed?.Dispose();
            }

            totalTimer.Stop();
            result.ElapsedMs = totalTimer.ElapsedMilliseconds;
            log.Metric("targetsWritten", result.Results.Count);
            Debug.Log($"[Weight Transfer] Weight transfer complete: {result.Results.Count} targets in {result.ElapsedMs}ms " +
                      $"| Bavi-Geometry {BaviGeometryVersion.Package}.{log.ConsoleReference}");

            return result;
        }

        /// <summary>
        /// Apply (2.1.0, fourteenth round): write what <paramref name="generated"/> (a Generate) holds, the same weights through
        /// the same writer a direct run uses (<see cref="BoneWeightWriter.WriteWeights"/>), so Apply after Generate writes what
        /// a single run would. A target whose renderer no longer shows the mesh it was generated from is not written (its
        /// weights were solved for another mesh): the log says so, and Generate runs again.
        /// </summary>
        public static WeightTransferResult Apply(WeightTransferResult generated, string outputFolder,
            Dictionary<int, Mesh> originalMeshes = null)
        {
            var result = new WeightTransferResult();
            if (generated == null || !generated.PreviewOnly)
            {
                result.Success = false;
                return result;
            }
            foreach (WeightTransferTargetResult g in generated.Results)
            {
                if (g?.Renderer == null || g.FullWeights == null) continue;
                if (g.Renderer.sharedMesh != g.OriginalMesh)
                {
                    Debug.LogWarning($"[Weight Transfer] '{g.Renderer.name}' was not written: it shows another mesh than when it " +
                                     "was generated. Generate again.");
                    continue;
                }
                if (EditSessionLock.IsLocked(g.Renderer) || EditSessionLock.IsLocked(g.OriginalMesh))
                {
                    Debug.LogError($"[Weight Transfer] '{g.Renderer.name}' is open in the Mesh Editor. " + EditSessionLock.RefusalMessage);
                    continue;
                }
                if (originalMeshes != null)
                {
                    int id = g.Renderer.GetInstanceID();
                    if (!originalMeshes.ContainsKey(id)) originalMeshes[id] = g.OriginalMesh;
                }
                WeightMeshAssetMapping mapping = BoneWeightWriter.WriteWeights(g.Renderer, g.FullWeights, g.OriginalMesh.vertexCount,
                    g.BoneCount, g.LockedBones, outputFolder, g.OriginalMesh);
                if (mapping == null) continue;
                result.AssetMappings.Add(mapping);
                result.Results.Add(new WeightTransferTargetResult
                {
                    Renderer = g.Renderer,
                    OriginalMesh = mapping.OriginalMesh,
                    GeneratedMesh = mapping.GeneratedMesh,
                    AssetPath = mapping.GeneratedAssetPath,
                    MappedBones = g.MappedBones,
                    UnmappedBones = g.UnmappedBones,
                    PreservedBoneCount = g.PreservedBoneCount,
                    MatchedVertices = g.MatchedVertices,
                    TotalVertices = g.TotalVertices,
                });
            }
            result.Success = result.Results.Count > 0;
            Debug.Log($"[Weight Transfer] Applied: {result.Results.Count} target(s) written.");
            return result;
        }

        /// <summary>The centre pass's bone words: the field split at commas, trimmed, empty ones dropped.</summary>
        internal static string[] CentreWords(string field)
        {
            var words = new List<string>();
            if (!string.IsNullOrEmpty(field))
                foreach (string w in field.Split(','))
                    if (w.Trim().Length > 0) words.Add(w.Trim());
            return words.ToArray();
        }

        // ── SP deferred result for cross-target fixup ──

        private class PendingSPResult
        {
            public WeightTransferTarget Target;
            public Mesh BaseMesh;
            public float[] FullWeights;
            public Vector3[] WorldPositions;
            public bool[] ForceAnchoredVertices;
            public int TargetBoneCount;
            public PreservedBoneInfo Preserved;
            public BoneMappingResult BoneMapping;
            public Transform[] TargetBones;
            /// <summary>The target's weights before the transfer, its mask, and the vertices the post-process kept (2.1.0).</summary>
            public DenseWeightData Existing;
            public float[] Mask;
            public bool[] Locked;
            /// <summary>The vertices whose weight is all on bones Matching ▸ Lock keeps (null without a Lock), for the viewer.</summary>
            public bool[] LockedVertices;
            /// <summary>Unmatched bones as this target ran it (Solve them too runs as Keep their weights when the Lock keeps bones here).</summary>
            public PreservedBoneMode Mode;
            /// <summary>A Generate's record of what each step changed (null in a plain run).</summary>
            public WeightStepRecord Steps;
        }

        /// <summary>
        /// The vertices whose weight is all (0.999 or more) on <paramref name="locked"/> bones, which the Lock keeps exactly; null
        /// when none. <paramref name="some"/>: how many carry any weight on them.
        /// </summary>
        internal static bool[] LockedVertices(DenseWeightData existing, HashSet<int> locked, out int whole, out int some)
        {
            whole = some = 0;
            if (existing == null || locked == null || locked.Count == 0) return null;
            var all = new bool[existing.VertexCount];
            for (int v = 0; v < existing.VertexCount; v++)
            {
                float w = 0f;
                foreach (int b in locked) if (b < existing.BoneCount) w += existing.GetWeight(v, b);
                if (w > 0.001f) some++;
                if (w >= 0.999f) { all[v] = true; whole++; }
            }
            return whole > 0 ? all : null;
        }

        /// <summary>"Index_Proximal_L → Hand_L", one per locked bone whose body weight goes elsewhere.</summary>
        static IEnumerable<string> RedirectNames(Dictionary<int, int> redirect, Transform[] bones)
        {
            foreach (KeyValuePair<int, int> pair in redirect)
                yield return $"{(bones[pair.Key] != null ? bones[pair.Key].name : "bone" + pair.Key)} → {(bones[pair.Value] != null ? bones[pair.Value].name : "bone" + pair.Value)}";
        }

        /// <summary>
        /// For force-anchored vertices in each SP target, replace their weights with
        /// spatial IDW from non-force-anchored vertices across ALL targets.
        /// This handles the case where a separate mesh (e.g. ruffle) is entirely
        /// far from the source body but close to another target (e.g. shirt hem).
        ///
        /// What the post-process kept stays kept (2.1.0, a test; Docs/06's first rule): a masked-out vertex and a vertex on
        /// preserved bones only are not replaced; a replaced vertex is blended with its weights before by the mask, and gets
        /// its preserved bones' weights back (<see cref="WeightHeatSolver.PostProcessVertex"/>). Until 2.1.0 a ribbon on an
        /// unmatched or PhysBone bone was glued to the body, and a masked-out strap was weighted again.
        /// </summary>
        private static void CrossTargetForceAnchorFixup(List<PendingSPResult> targets, float minWeight, bool verbose)
        {
            // Check if any target has force-anchored vertices
            int totalForceAnchored = 0;
            foreach (var t in targets)
                for (int v = 0; v < t.ForceAnchoredVertices.Length; v++)
                    if (t.ForceAnchoredVertices[v]) totalForceAnchored++;

            if (totalForceAnchored == 0) return;

            // Count total non-force-anchored donor vertices across all targets
            int totalDonors = 0;
            foreach (var t in targets)
                for (int v = 0; v < t.ForceAnchoredVertices.Length; v++)
                    if (!t.ForceAnchoredVertices[v]) totalDonors++;

            if (totalDonors == 0)
            {
                Debug.LogWarning("[Weight Transfer] Cross-target fixup: no donor vertices available across any target.");
                return;
            }

            if (verbose)
                BaviLog.Detail($"[Weight Transfer] Cross-target fixup: {totalForceAnchored} force-anchored vertices, " +
                          $"{totalDonors} donor vertices across {targets.Count} targets");

            // Precompute bone name→index maps for each target (for cross-target remapping)
            var boneNameMaps = new Dictionary<string, int>[targets.Count];
            for (int ti = 0; ti < targets.Count; ti++)
            {
                boneNameMaps[ti] = new Dictionary<string, int>();
                var bones = targets[ti].TargetBones;
                if (bones != null)
                    for (int b = 0; b < bones.Length; b++)
                        if (bones[b] != null && !boneNameMaps[ti].ContainsKey(bones[b].name))
                            boneNameMaps[ti][bones[b].name] = b;
            }

            // Build spatial hash grid of ALL non-force-anchored donor vertices
            const int K = 12;
            float cellSize = 0.02f; // 2cm cells — reasonable for clothing
            var grid = new Dictionary<long, List<(int targetIdx, int vertIdx)>>(1024, new LongKeyComparer());

            for (int ti = 0; ti < targets.Count; ti++)
            {
                var t = targets[ti];
                for (int v = 0; v < t.WorldPositions.Length; v++)
                {
                    if (t.ForceAnchoredVertices[v]) continue;
                    Vector3 p = t.WorldPositions[v];
                    long key = SpatialHash(p, cellSize);
                    if (!grid.TryGetValue(key, out var list))
                    {
                        list = new List<(int, int)>();
                        grid[key] = list;
                    }
                    list.Add((ti, v));
                }
            }

            // For each target, fix up force-anchored vertices
            for (int ti = 0; ti < targets.Count; ti++)
            {
                var t = targets[ti];
                int boneCount = t.TargetBoneCount;
                int replacedCount = 0;
                int forceCount = 0;

                PreservedBoneInfo reinject = t.Mode == PreservedBoneMode.Disabled || t.Preserved == null ? new PreservedBoneInfo() : t.Preserved;
                for (int v = 0; v < t.WorldPositions.Length; v++)
                {
                    if (!t.ForceAnchoredVertices[v]) continue;
                    forceCount++;
                    if (t.Locked != null && t.Locked[v]) continue;   // kept as it was by the post-process

                    Vector3 pos = t.WorldPositions[v];

                    // Find K nearest donors via expanding grid search
                    var nearest = new (int targetIdx, int vertIdx, float distSq)[K];
                    for (int j = 0; j < K; j++) nearest[j] = (-1, -1, float.MaxValue);
                    int found = 0;

                    int bx = Mathf.FloorToInt(pos.x / cellSize);
                    int by = Mathf.FloorToInt(pos.y / cellSize);
                    int bz = Mathf.FloorToInt(pos.z / cellSize);

                    for (int r = 0; r <= 30 && found < K; r++)
                    {
                        for (int dx = -r; dx <= r; dx++)
                        for (int dy = -r; dy <= r; dy++)
                        for (int dz = -r; dz <= r; dz++)
                        {
                            if (r > 0 && Mathf.Abs(dx) < r && Mathf.Abs(dy) < r && Mathf.Abs(dz) < r)
                                continue;

                            // By the cell's whole numbers (2.1.0, W-2 bug 3): turning them into a position and back read the cell
                            // beside it on a rounding error, so one cell was skipped and another read twice.
                            long key = CellKey(bx + dx, by + dy, bz + dz);
                            if (!grid.TryGetValue(key, out var cell)) continue;

                            for (int ci = 0; ci < cell.Count; ci++)
                            {
                                var (dti, dvi) = cell[ci];
                                float dSq = (targets[dti].WorldPositions[dvi] - pos).sqrMagnitude;

                                int farthest = 0;
                                for (int j = 1; j < K; j++)
                                    if (nearest[j].distSq > nearest[farthest].distSq)
                                        farthest = j;

                                if (dSq < nearest[farthest].distSq)
                                {
                                    nearest[farthest] = (dti, dvi, dSq);
                                    found = Mathf.Min(found + 1, K);
                                }
                            }
                        }

                        if (found >= K) break;
                    }

                    if (found == 0) continue;

                    // IDW weighting (1/d²) with cross-target bone remapping
                    float totalW = 0f;
                    var blended = new float[boneCount];

                    for (int j = 0; j < K; j++)
                    {
                        if (nearest[j].targetIdx < 0) continue;

                        float w = (nearest[j].distSq > 1e-12f) ? 1f / nearest[j].distSq : 1e6f;
                        totalW += w;

                        var donor = targets[nearest[j].targetIdx];
                        int donorVert = nearest[j].vertIdx;
                        int donorBoneCount = donor.TargetBoneCount;

                        if (nearest[j].targetIdx == ti)
                        {
                            // Same target — direct copy
                            int dOff = donorVert * boneCount;
                            for (int b = 0; b < boneCount; b++)
                                blended[b] += w * donor.FullWeights[dOff + b];
                        }
                        else
                        {
                            // Cross-target — remap by bone name
                            int dOff = donorVert * donorBoneCount;
                            var donorBones = donor.TargetBones;
                            var recipientMap = boneNameMaps[ti];

                            for (int db = 0; db < donorBoneCount; db++)
                            {
                                float bw = donor.FullWeights[dOff + db];
                                if (bw <= 0f) continue;
                                if (donorBones != null && db < donorBones.Length && donorBones[db] != null
                                    && recipientMap.TryGetValue(donorBones[db].name, out int recipientBone))
                                {
                                    blended[recipientBone] += w * bw;
                                }
                            }
                        }
                    }

                    if (totalW > 1e-12f)
                    {
                        float inv = 1f / totalW;
                        int off = v * boneCount;
                        float sum = 0f;
                        for (int b = 0; b < boneCount; b++)
                        {
                            float val = Mathf.Max(0f, blended[b] * inv);
                            t.FullWeights[off + b] = val;
                            sum += val;
                        }
                        // Normalize
                        if (sum > WeightHeatSolver.EmptyRow && Mathf.Abs(sum - 1f) > 1e-6f)
                        {
                            float normInv = 1f / sum;
                            for (int b = 0; b < boneCount; b++)
                                t.FullWeights[off + b] *= normInv;
                        }
                        // What the post-process does: the mask's blend with the weights before, then the preserved bones.
                        float m = t.Mask != null ? Mathf.Clamp01(t.Mask[v]) : 1f;
                        if (t.Mask != null && m < 0.999f && t.Existing != null)
                        {
                            for (int b = 0; b < boneCount; b++) t.FullWeights[off + b] *= m;
                            int existBones = Mathf.Min(boneCount, t.Existing.BoneCount);
                            for (int b = 0; b < existBones; b++) t.FullWeights[off + b] += t.Existing.GetWeight(v, b) * (1f - m);
                        }
                        WeightHeatSolver.PostProcessVertex(t.FullWeights, t.Existing, reinject, v, boneCount, false, minWeight);
                        replacedCount++;
                    }
                }

                if (replacedCount > 0 && verbose)
                    BaviLog.Detail($"[Weight Transfer] {t.Target.Name}: cross-target IDW replaced " +
                              $"{replacedCount}/{forceCount} force-anchored vertices");
            }
        }

        /// <summary>The grid key of the cell a position falls in: <see cref="CellKey"/> of its cell's whole numbers.</summary>
        internal static long SpatialHash(Vector3 p, float cellSize)
        {
            return CellKey(Mathf.FloorToInt(p.x / cellSize), Mathf.FloorToInt(p.y / cellSize), Mathf.FloorToInt(p.z / cellSize));
        }

        /// <summary>The grid key of cell (x, y, z), the one the cross-target fix-up files and searches by.</summary>
        internal static long CellKey(int x, int y, int z)
        {
            return ((long)(x & 0x1FFFFF))
                 | ((long)(y & 0x1FFFFF) << 21)
                 | ((long)(z & 0x1FFFFF) << 42);
        }

        /// <summary>
        /// Run log Summary for one target: bone counts, then one row per bone that received
        /// weight (vertices influenced, total weight, largest weight). Diff two logs' Summary
        /// blocks to see what a change in the solver did.
        /// </summary>
        private static void LogTargetSummary(
            RunLog log, WeightTransferTarget target, float[] fullWeights, int vertexCount,
            int targetBoneCount, PreservedBoneInfo preserved, BoneMappingResult boneMapping)
        {
            if (log == null || !log.IsWriting) return;
            log.Summary("");
            log.Summary($"target {target.Name}: vertices={vertexCount} bones={targetBoneCount} " +
                        $"mapped={(boneMapping != null ? boneMapping.MappedCount : 0)} " +
                        $"unmappedSource={(boneMapping != null ? boneMapping.UnmappedSourceNames.Count : 0)} " +
                        $"locked={(preserved != null ? preserved.LockedBoneIndices.Count : 0)}");
            if (fullWeights == null || targetBoneCount <= 0 || fullWeights.Length < vertexCount * targetBoneCount) return;

            Transform[] bones = target.Renderer != null ? target.Renderer.bones : null;
            var rows = new List<string[]>();
            for (int b = 0; b < targetBoneCount; b++)
            {
                int influenced = 0;
                double sum = 0;
                float max = 0f;
                for (int v = 0; v < vertexCount; v++)
                {
                    float w = fullWeights[v * targetBoneCount + b];
                    if (w <= 0.001f) continue;
                    influenced++;
                    sum += w;
                    if (w > max) max = w;
                }
                if (influenced == 0) continue;
                string name = bones != null && b < bones.Length && bones[b] != null ? bones[b].name : "bone" + b;
                string state = preserved != null && preserved.LockedBoneIndices.Contains(b) ? "locked" : "";
                rows.Add(new[] { name, influenced.ToString(), sum.ToString("F2", CultureInfo.InvariantCulture),
                                 max.ToString("F3", CultureInfo.InvariantCulture), state });
            }
            log.SummaryTable(new[] { "bone", "vertices", "weightSum", "max", "state" }, rows);
        }

        private static void WriteTargetOutput(
            WeightTransferTarget target, Mesh baseMesh, float[] fullWeights,
            int targetBoneCount, PreservedBoneInfo preserved, BoneMappingResult boneMapping,
            WeightTransferRequest request, WeightTransferResult result,
            ref Stopwatch phaseTimer, bool verbose = false, RunLog log = null,
            bool[] keptVertices = null, Vector3[] measuredPositions = null, WeightStepRecord steps = null, bool[] lockedVertices = null)
        {
            int vertexCount = baseMesh.vertexCount;
            LogTargetSummary(log, target, fullWeights, vertexCount, targetBoneCount, preserved, boneMapping);
            VisualizationData.TryGet(target.Renderer.GetInstanceID(), out VisualizationData measures);

            if (request.PreviewOnly)
            {
                // Generate (2.1.0, fourteenth round): the mesh in memory for the viewer, the renderer and the files untouched;
                // Apply writes these same weights (WriteWeights) when the owner presses it.
                Mesh preview = BoneWeightWriter.WriteWeightsInMemory(baseMesh, fullWeights, vertexCount, targetBoneCount, preserved.LockedBoneIndices);
                preview.hideFlags = HideFlags.DontSave;
                result.Results.Add(new WeightTransferTargetResult
                {
                    Renderer = target.Renderer,
                    OriginalMesh = baseMesh,
                    GeneratedMesh = preview,
                    MappedBones = boneMapping.MappedCount,
                    UnmappedBones = boneMapping.UnmappedSourceNames.Count,
                    PreservedBoneCount = preserved.LockedBoneIndices.Count,
                    MatchedVertices = vertexCount,
                    TotalVertices = vertexCount,
                    FullWeights = fullWeights,
                    BoneCount = targetBoneCount,
                    LockedBones = new HashSet<int>(preserved.LockedBoneIndices),
                    KeptVertices = keptVertices,
                    LockedVertices = lockedVertices,
                    MeasuredPositions = measuredPositions,
                    Measures = measures,
                    Steps = steps,
                });
            }
            else if (request.IsBuildMode)
            {
                Mesh newMesh = BoneWeightWriter.WriteWeightsInMemory(
                    baseMesh, fullWeights, vertexCount, targetBoneCount,
                    preserved.LockedBoneIndices);
                target.Renderer.sharedMesh = newMesh;

                result.Results.Add(new WeightTransferTargetResult
                {
                    Renderer = target.Renderer,
                    OriginalMesh = baseMesh,
                    GeneratedMesh = newMesh,
                    MappedBones = boneMapping.MappedCount,
                    UnmappedBones = boneMapping.UnmappedSourceNames.Count,
                    PreservedBoneCount = preserved.LockedBoneIndices.Count,
                    MatchedVertices = vertexCount,
                    TotalVertices = vertexCount
                });
            }
            else
            {
                WeightMeshAssetMapping mapping = BoneWeightWriter.WriteWeights(
                    target.Renderer, fullWeights, vertexCount, targetBoneCount,
                    preserved.LockedBoneIndices, request.OutputFolder, baseMesh);

                if (mapping != null)
                {
                    result.AssetMappings.Add(mapping);
                    result.Results.Add(new WeightTransferTargetResult
                    {
                        Renderer = target.Renderer,
                        OriginalMesh = mapping.OriginalMesh,
                        GeneratedMesh = mapping.GeneratedMesh,
                        AssetPath = mapping.GeneratedAssetPath,
                        MappedBones = boneMapping.MappedCount,
                        UnmappedBones = boneMapping.UnmappedSourceNames.Count,
                        PreservedBoneCount = preserved.LockedBoneIndices.Count,
                        MatchedVertices = vertexCount,
                        TotalVertices = vertexCount
                    });
                }
            }

            if (verbose)
                BaviLog.Detail($"[Weight Transfer] {target.Name}: output written ({phaseTimer.ElapsedMilliseconds}ms)");
        }

        /// <summary>
        /// A renderer's positions in <paramref name="mode"/> with <paramref name="active"/> on (its active shapes, 2.1.0) and
        /// every other shape at 0 (the owner: "by default they are set to 0"):
        ///
        /// | Mode | Measured as |
        /// |---|---|
        /// | Rest Pose | The mesh's vertices plus the active shapes (<see cref="MeshDataExtractor.LocalVertices"/>) |
        /// | Baked Pose | The renderer in its pose, baked with the active shapes at their weights and every other shape at 0 (the Inspector's weights are put back after) |
        ///
        /// Until 2.1.0's Active shapes, Baked Pose baked the weights set in the Inspector (the owner chose 0, one rule for
        /// both transfers: Docs/43, question 4).
        /// </summary>
        internal static Vector3[] ExtractPositions(SkinnedMeshRenderer renderer, PositionMode mode, IReadOnlyList<BlendShapeActivation> active = null)
        {
            switch (mode)
            {
                case PositionMode.RestPose:
                    return active == null || active.Count == 0 ? ExtractRestPosePositions(renderer) : MeshDataExtractor.LocalVertices(renderer.sharedMesh, active);
                case PositionMode.BakedPose:
                default:
                    Mesh mesh = renderer.sharedMesh;
                    int count = mesh != null ? mesh.blendShapeCount : 0;
                    var before = new float[count];
                    for (int i = 0; i < count; i++) before[i] = renderer.GetBlendShapeWeight(i);
                    try
                    {
                        for (int i = 0; i < count; i++) if (before[i] != 0f) renderer.SetBlendShapeWeight(i, 0f);
                        if (active != null)
                            foreach (BlendShapeActivation a in active)
                            {
                                int index = mesh.GetBlendShapeIndex(a.Name);
                                if (index >= 0) renderer.SetBlendShapeWeight(index, a.Weight);
                            }
                        return ExtractBakedPositions(renderer);
                    }
                    finally
                    {
                        for (int i = 0; i < count; i++) if (renderer.GetBlendShapeWeight(i) != before[i]) renderer.SetBlendShapeWeight(i, before[i]);
                    }
            }
        }

        /// <summary>
        /// The target's own vertices, each axis scaled to metres by the mesh's placement (its first bone's skin frame,
        /// as Bind Pose places it), for the left/right check and mirror smoothing. Its bones' sides come from their bind
        /// poses, which are in this space. The positions the transfer matches are in the scene in Baked Pose, so an
        /// avatar standing away from x = 0 had every vertex on one side (2.1.0, measured on the owner's scene:
        /// Liloumois at x = -0.594). <paramref name="scaleX"/>: the X axis's length, for the bones.
        /// </summary>
        internal static Vector3[] SidePositions(SkinnedMeshRenderer renderer, out float scaleX)
        {
            Matrix4x4 frame = MeshDataExtractor.MeshToWorld(renderer, BaviGeometry.ShapeTransfer.VertexTransformMode.BindPose);
            var scale = new Vector3(((Vector3)frame.GetColumn(0)).magnitude, ((Vector3)frame.GetColumn(1)).magnitude,
                ((Vector3)frame.GetColumn(2)).magnitude);
            if (!(scale.x > 1e-9f) || !(scale.y > 1e-9f) || !(scale.z > 1e-9f)) scale = Vector3.one;
            scaleX = scale.x;
            Vector3[] v = renderer.sharedMesh.vertices;
            for (int i = 0; i < v.Length; i++) v[i] = Vector3.Scale(v[i], scale);
            return v;
        }

        /// <summary>
        /// The renderer as the Scene view draws it, in world space: its pose and the shape weights set in its Inspector.
        /// 2.1.0: through <see cref="MeshDataExtractor.BakedWorld"/>, which keeps the renderer's scale once (the bake
        /// here applied it twice: a mesh scaled 1.3 sat up to 0.48 m off).
        /// </summary>
        private static Vector3[] ExtractBakedPositions(SkinnedMeshRenderer renderer) => MeshDataExtractor.BakedWorld(renderer);

        /// <summary>
        /// The shared mesh's own vertices, with no transform: the renderer's local space at the time the mesh was bound
        /// (each bind pose is the bone's inverse world matrix times the renderer's world matrix, taken then). They are
        /// world positions only when the renderer sat at the origin, unrotated and unscaled, when it was bound; an FBX
        /// imported Z-up or in centimetres, or an avatar moved or scaled in the scene, is not.
        /// </summary>
        private static Vector3[] ExtractRestPosePositions(SkinnedMeshRenderer renderer)
        {
            return renderer.sharedMesh.vertices;
        }

        private static void CacheHeatVisualizationData(
            int rendererInstanceId,
            Vector3[] targetWorldPositions,
            Vector3[] sourceWorldPositions,
            int[] sourceTriangles)
        {
            int vertCount = targetWorldPositions.Length;
            var distances = new float[vertCount];

            BVHTree bvh = (sourceTriangles != null && sourceTriangles.Length >= 3)
                ? new BVHTree(sourceWorldPositions, sourceTriangles) : null;

            if (bvh != null)
            {
                Parallel.For(0, vertCount, i =>
                {
                    BVHHit hit = bvh.FindClosest(targetWorldPositions[i]);
                    distances[i] = hit.Valid ? hit.Distance : float.MaxValue;
                });
            }
            else
            {
                Parallel.For(0, vertCount, i =>
                {
                    float minDistSq = float.MaxValue;
                    for (int si = 0; si < sourceWorldPositions.Length; si++)
                    {
                        float d = (targetWorldPositions[i] - sourceWorldPositions[si]).sqrMagnitude;
                        if (d < minDistSq) minDistSq = d;
                    }
                    distances[i] = Mathf.Sqrt(minDistSq);
                });
            }

            VisualizationData.Store(rendererInstanceId, new VisualizationData
            {
                SurfaceDistances = distances,
                Lambdas = null,
                ForceAnchored = null,
                Occluded = null,
                AnchorDistanceThreshold = 0f,
                VertexCount = vertCount
            });
        }
    }
}
