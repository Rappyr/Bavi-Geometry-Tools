using BaviGeometry.Native;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using BaviGeometry.Common;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.ShapeTransfer
{

    /// <summary>
    /// Core blendshape transfer service using the heat solver for inpainting.
    /// </summary>
    public static class ShapeTransferService
    {
        /// <summary>
        /// Try to enable Read/Write on a mesh's source model asset.
        /// Returns true if the mesh became readable after reimport.
        /// </summary>

        /// <summary>
        /// Run one transfer request. Every call writes a run log under Logs/Bavi-Geometry/
        /// ShapeTransfer (settings, this run's Console lines, per-shape numbers, timings); see
        /// Docs/11-run-logs.md. The work itself is in <see cref="ExecuteCore"/>.
        /// </summary>
        public static TransferResult Execute(
            TransferRequest request,
            HashSet<string> usedOutputPaths = null)
        {
            string subject = request?.SourceRenderer != null ? request.SourceRenderer.name : "no-source";
            using (RunLog log = RunLog.Begin("ShapeTransfer", subject, "[Shape Transfer]"))
            {
                TransferResult result = null;
                try
                {
                    result = ExecuteCore(request, usedOutputPaths, log);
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

        /// <summary>
        /// Scale every shape's deltas by the transfer mask, per split vertex. The mask must have one
        /// weight per vertex of the arrays it scales: it was resolved on the renderer's mesh, and
        /// the arrays were built from the transfer's base mesh. When they differ (a Delete or a
        /// Separate since the mask was painted) this throws: until 2.0.30 the loop stopped at the
        /// shorter length, so the mask landed on the wrong vertices and the rest went unmasked
        /// without a word (Docs/24, the sixth silent drop).
        /// </summary>
        /// <summary>
        /// A preview run (2.0.107, Docs/38): <paramref name="request"/> computed with every setting, its shapes returned per
        /// target in <see cref="TransferResult.Previews"/>. Nothing is written, no renderer is changed, no mesh is
        /// reimported (a target that cannot be read is listed as a failure), no run log is kept and the Console stays quiet
        /// (what a run would warn about is listed as a failure). A preview shows what <see cref="WriteGenerated"/> would
        /// write: with Override Off, a shape the mesh had before the Shape Transfers on it
        /// (<see cref="BlendShapeWriter.MeshBeforeTransfers"/>) is kept as it is (<see cref="TargetPreview.Kept"/>), and a
        /// shape a transfer added is made again. The request is not changed.
        /// </summary>
        public static TransferResult Preview(TransferRequest request)
        {
            TransferRequest copy = request.Copy();
            copy.PreviewOnly = true;
            using (RunLog log = RunLog.Nowhere("ShapeTransfer"))
                return ExecuteCore(copy, null, log);
        }

        /// <summary>
        /// Writes a generation (<see cref="Preview"/>'s result) as it is: the stored offsets, normals and tangents of each
        /// target, with nothing computed again (2.0.108, the owner: Apply writes the result that was generated).
        ///
        /// | Rule | Why |
        /// |---|---|
        /// | Each target's new version is made from the mesh its renderer shows | Transfers compound (the owner, 2026-11-20): a second run with other shapes keeps the first run's. Until then the renderer went back to the mesh before every Shape Transfer first, and the new version had only this run's shapes |
        /// | A shape of the generation replaces one of its name that a transfer added | The same shape run again gives the new result, with Replace existing shapes off too |
        /// | With Replace existing shapes off, a shape the mesh had before the transfers is never written | It is the mesh's own (<see cref="BlendShapeWriter.OwnShapeNames"/>); Generate left it out, and a stale generation cannot replace it |
        /// | The mapping's original is the mesh the renderer showed | Revert Last Run goes back to the result before this run, not to the mesh before every transfer |
        /// | A target whose mesh no longer has the generation's vertices, bone weights or vertex count is a failure | Its offsets were made for another mesh |
        ///
        /// The run log and the Console line are a run's.
        /// </summary>
        public static TransferResult WriteGenerated(TransferRequest request, IReadOnlyList<TargetPreview> generation)
        {
            string subject = request?.SourceRenderer != null ? request.SourceRenderer.name : "no-source";
            var result = new TransferResult();
            var clock = Stopwatch.StartNew();
            using (RunLog log = RunLog.Begin("ShapeTransfer", subject, "[Shape Transfer]"))
            {
                log.Settings(request);
                log.Section("Apply (a stored generation)");
                var usedOutputPaths = new HashSet<string>();
                foreach (TargetPreview target in generation)
                {
                    SkinnedMeshRenderer renderer = target.Renderer;
                    if (renderer == null || target.Kept || target.Shapes.Count == 0) continue;
                    string name = renderer.name;
                    if (EditSessionLock.IsLocked(renderer) || EditSessionLock.IsLocked(renderer.sharedMesh))
                    {
                        result.AddFailure($"'{name}' is open in the Mesh Editor. " + EditSessionLock.RefusalMessage);
                        continue;
                    }
                    Mesh baseMesh = renderer.sharedMesh;
                    if (baseMesh == null) { result.AddFailure($"'{name}' has no mesh."); continue; }
                    if (target.StartMesh != null && baseMesh != target.StartMesh && !SameGeometry(baseMesh, target.StartMesh))
                    {
                        result.AddFailure($"'{name}': its mesh has other vertices or bone weights than the one it was generated on. Generate again.");
                        continue;
                    }
                    if (!baseMesh.isReadable && !MeshReadWrite.TryEnable(baseMesh))
                    {
                        result.AddFailure($"'{name}': its mesh cannot be read (Read/Write is off).");
                        continue;
                    }
                    baseMesh = renderer.sharedMesh;
                    // Its own shapes (the ones it had before the transfers on it) stay with Replace existing shapes off.
                    HashSet<string> own = request.OverrideExisting ? null : BlendShapeWriter.OwnShapeNames(baseMesh, renderer);
                    var shapes = new List<(string name, float weight, Vector3[] deltaVerts, Vector3[] deltaNormals, Vector3[] deltaTangents)>();
                    bool fits = true;
                    foreach (PreviewShape shape in target.Shapes)
                    {
                        if (own != null && own.Contains(shape.Name)) continue;
                        if (shape.Deltas.Length != baseMesh.vertexCount) fits = false;
                        shapes.Add((shape.Name, shape.Weight, shape.Deltas, shape.Normals ?? new Vector3[shape.Deltas.Length],
                                    shape.Tangents ?? new Vector3[shape.Deltas.Length]));
                    }
                    if (!fits)
                    {
                        result.AddFailure($"'{name}': its mesh has {baseMesh.vertexCount:N0} vertices, the generation {target.Shapes[0].Deltas.Length:N0}. Generate again.");
                        continue;
                    }
                    if (shapes.Count == 0) continue;   // every shape of the generation is the mesh's own now: nothing to write
                    // Replacing: what is left is new, or a shape a transfer added before (it is written again).
                    MeshAssetMapping mapping = BlendShapeWriter.WriteBlendShapes(renderer, shapes, overrideExisting: true, request.OutputFolder,
                        baseMesh, request.OverwriteGeneratedAssets, usedOutputPaths, deferSave: true, carriedWeights: request.CarriedWeightsOf(renderer));
                    if (mapping == null)
                    {
                        result.AddFailure($"{name}: the output could not be written. See the Console.");
                        continue;
                    }
                    result.AssetMappings.Add(mapping);
                    result.Results.Add(new TargetTransferResult
                    {
                        Renderer = renderer, OriginalMesh = mapping.OriginalMesh, GeneratedMesh = mapping.GeneratedMesh,
                        AssetPath = mapping.GeneratedAssetPath, ShapesWritten = shapes.Count,
                    });
                    log.Summary($"target {name}: written={shapes.Count} (stored generation)");
                }
                if (result.AssetMappings.Count > 0) AssetDatabase.SaveAssets();
                result.ElapsedMs = clock.ElapsedMilliseconds;
                log.Metric("meshesWritten", result.Results.Count);
                Debug.Log($"[Shape Transfer] Applied the generated result: {result.Results.Count} mesh(es) written. " +
                          $"Total: {result.ElapsedMs}ms | Bavi-Geometry {BaviGeometryVersion.Package}.{log.ConsoleReference}");
                log.End(result.Success);
            }
            return result;
        }

        /// <summary>Two meshes with the same vertex positions and bone weights (a transfer output and its original).</summary>
        static bool SameGeometry(Mesh a, Mesh b) => BlendShapeWriter.SameVerticesAndWeights(a, b);

        internal static void ApplyMask(
            List<(string name, float weight, Vector3[] deltaVerts, Vector3[] deltaNormals, Vector3[] deltaTangents)> shapes,
            float[] mask)
        {
            if (shapes == null || mask == null) return;
            foreach (var (name, _, disps, normals, tangents) in shapes)
            {
                if ((disps != null && disps.Length != mask.Length) || (normals != null && normals.Length != mask.Length)
                    || (tangents != null && tangents.Length != mask.Length))
                    throw new InvalidOperationException(
                        $"the transfer mask has {mask.Length} weights but shape '{name}' has " +
                        $"{(disps ?? normals ?? tangents).Length} vertices; the mask was painted on a mesh with other " +
                        "vertices. Nothing was written for this target.");
            }
            foreach (var (_, _, disps, normals, tangents) in shapes)
            {
                for (int v = 0; v < mask.Length; v++)
                {
                    float t = mask[v];
                    if (t >= 1f) continue;
                    if (disps != null) disps[v] *= t;
                    if (normals != null) normals[v] *= t;
                    if (tangents != null) tangents[v] *= t;
                }
            }
        }

        /// <summary>A run that stops before any target: a failure, and the Console line a run (not a preview) gives.</summary>
        static void Stop(TransferResult result, TransferRequest request, string why, bool error = false)
        {
            result.AddFailure(why);
            if (request.PreviewOnly) return;
            if (error) Debug.LogError("[Shape Transfer] " + why);
            else Debug.LogWarning("[Shape Transfer] " + why);
        }

        /// <summary>What a run warns about on one target: the Console in a run, a failure in a preview (whose Console stays quiet).</summary>
        static void Warn(TransferResult result, TransferRequest request, string why)
        {
            if (request.PreviewOnly) result.AddFailure(why);
            else Debug.LogWarning("[Shape Transfer] " + why);
        }

        /// <summary>One target made ready for the pipeline (ExecuteCore's Prepare), and what the batch's shapes leave it.</summary>
        sealed class PreparedTarget
        {
            public TargetInfo Target;
            /// <summary>The mesh the run is made on: the one its renderer shows, readable.</summary>
            public Mesh BaseMesh;
            /// <summary>
            /// A preview: the mesh before the Shape Transfers on it (<see cref="BlendShapeWriter.MeshBeforeTransfers"/>), whose
            /// shapes are the mesh's own. The base mesh otherwise.
            /// </summary>
            public Mesh StartMesh;
            public float[] ResolvedMask;
            public bool MaskSpecRequested;
            /// <summary>Its mesh where the transfer matches it, its active shapes on.</summary>
            public TransferMeshData Data;
            /// <summary>Legs spread (2.1.0): its split vertices with the legs apart, aligned with Data.Vertices; null when off.</summary>
            public Vector3[] Place;
            /// <summary>Its shapes' names, when Replace existing shapes is off (it keeps those).</summary>
            public HashSet<string> Existing;
            public readonly List<string> KeptNames = new List<string>();
            public int SkippedExisting;
        }

        static TransferResult ExecuteCore(
            TransferRequest request,
            HashSet<string> usedOutputPaths,
            RunLog log)
        {
            // Legs spread (2.1.0): one hidden skeleton copy for the run, destroyed however the run ends.
            LegSpreadPlaces spread = null;
            try
            {
                spread = SpreadFor(request, log);
                return ExecuteRun(request, usedOutputPaths, log, spread);
            }
            finally
            {
                spread?.Dispose();
            }
        }

        /// <summary>The skeleton copy for Legs spread, or null when it is off or cannot run (said in the Console and the run log).</summary>
        static LegSpreadPlaces SpreadFor(TransferRequest request, RunLog log)
        {
            if (request == null || !request.LegsSpread || request.SourceRenderer == null || request.Targets == null) return null;
            if (request.TransformMode != VertexTransformMode.BindPose)
            {
                Debug.LogWarning($"[Shape Transfer] Legs Spread needs Transform mode Bind Pose ({request.TransformMode} is set): matched as the meshes are.");
                log.Line("Legs Spread: off, it needs Bind Pose.");
                return null;
            }
            var renderers = new List<SkinnedMeshRenderer>();
            foreach (TargetInfo t in request.Targets) if (t != null && t.Renderer != null && t.IsEnabled) renderers.Add(t.Renderer);
            LegSpreadPlaces spread = LegSpreadPlaces.Of(request.SourceRenderer, renderers, request.LegSpreadDegrees, out string problem);
            if (spread == null)
            {
                Debug.LogWarning($"[Shape Transfer] Legs Spread: {problem}; matched as the meshes are.");
                log.Line("Legs Spread: off, " + problem + ".");
            }
            else log.Line($"Legs Spread: {request.LegSpreadDegrees:0.#}° (the match and the steps by place; the clipping test where the meshes are).");
            return spread;
        }

        /// <summary>A welded array of the batch as one mesh's split vertices (its part of an outfit as one mesh). Null in, null out.</summary>
        static T[] SplitFor<T>(T[] welded, WeldMap weld, OutfitMesh outfit, int member)
        {
            if (welded == null || weld == null) return null;
            int start = 0, count = weld.OriginalToWelded.Length;
            if (outfit != null) { start = outfit.Parts[member].Offset; count = outfit.Parts[member].Count; }
            var split = new T[count];
            for (int v = 0; v < count; v++) split[v] = welded[weld.OriginalToWelded[start + v]];
            return split;
        }

        /// <summary>A split array of the batch as one mesh's own (its part of an outfit as one mesh). Null in, null out.</summary>
        static float[] SliceFor(float[] joined, OutfitMesh outfit, int member)
        {
            if (joined == null || outfit == null) return joined;
            var part = new float[outfit.Parts[member].Count];
            System.Array.Copy(joined, outfit.Parts[member].Offset, part, 0, part.Length);
            return part;
        }

        /// <summary>The welded positions of <paramref name="split"/>: each welded vertex at the mean of its split vertices.</summary>
        static Vector3[] WeldedMean(Vector3[] split, WeldMap weld)
        {
            var welded = new Vector3[weld.WeldedCount];
            for (int wi = 0; wi < welded.Length; wi++)
            {
                int[] originals = weld.WeldedToOriginal[wi];
                Vector3 sum = Vector3.zero;
                foreach (int oi in originals) sum += split[oi];
                welded[wi] = sum / originals.Length;
            }
            return welded;
        }

        static TransferResult ExecuteRun(
            TransferRequest request,
            HashSet<string> usedOutputPaths,
            RunLog log,
            LegSpreadPlaces spread)
        {
            var result = new TransferResult();
            var totalTimer = Stopwatch.StartNew();

            if (request.SourceRenderer == null || request.SourceRenderer.sharedMesh == null)
            {
                Stop(result, request, "The source renderer or its mesh is missing.");
                return result;
            }

            if (request.Targets == null || request.Targets.Count == 0)
            {
                Stop(result, request, "No target is ticked.");
                return result;
            }

            // A mesh that is open in the Mesh Editor is a working copy carrying preview state:
            // refuse to read it as a source or replace it as a target.
            if (EditSessionLock.IsLocked(request.SourceRenderer) || EditSessionLock.IsLocked(request.SourceRenderer.sharedMesh))
            {
                Stop(result, request, "The source is open in the Mesh Editor. " + EditSessionLock.RefusalMessage, error: true);
                return result;
            }
            for (int t = 0; t < request.Targets.Count; t++)
            {
                SkinnedMeshRenderer lockedTarget = request.Targets[t].Renderer;
                if (EditSessionLock.IsLocked(lockedTarget) || (lockedTarget != null && EditSessionLock.IsLocked(lockedTarget.sharedMesh)))
                {
                    Stop(result, request, $"Target '{lockedTarget.name}' is open in the Mesh Editor. " + EditSessionLock.RefusalMessage, error: true);
                    return result;
                }
            }

            if (request.SourceBlendShapes == null || request.SourceBlendShapes.Length == 0)
            {
                Stop(result, request, "The source has no blendshapes.");
                return result;
            }

            if (request.SelectedShapeIndices == null || request.SelectedShapeIndices.Count == 0)
            {
                Stop(result, request, "No blendshape is ticked.");
                return result;
            }

            // A ticked shrink key is transferred (2026-11-24, the owner: "Transferring Shrink Keys is a valid use case for
            // stockings and such"); earlier in 2.1.0 it was refused. It is still never on while measuring (below). A divider
            // or an empty shape does nothing and is skipped (the owner: "skip Empty shape keys since they do nothing").
            {
                Mesh sourceMesh = request.SourceRenderer.sharedMesh;
                request.SelectedShapeIndices = request.SelectedShapeIndices.FindAll(index =>
                    index < 0 || index >= request.SourceBlendShapes.Length || request.SourceBlendShapes[index] == null
                    || !ShrinkShapes.IsDivider(sourceMesh, request.SourceBlendShapes[index].Name));
                if (request.SelectedShapeIndices.Count == 0)
                {
                    Stop(result, request, "Every ticked blendshape is empty: it moves nothing.");
                    return result;
                }
            }

            // The source's active shapes (2.1.0, Active shapes; held before): the source is measured with them; an active
            // shape is not transferred, as it would move the clothing a second time. Shrink keys are never on.
            var heldMissing = new List<string>();
            var heldShrink = new List<string>();
            List<BlendShapeActivation> held = ActiveShapes.Source(request.SourceRenderer.sharedMesh, request.SourceShapesHeld, heldMissing, heldShrink, request.ShrinkByName);
            if (heldMissing.Count > 0)
                Debug.LogWarning($"[Shape Transfer] Active on the source but not on its mesh, so not on: {string.Join(", ", heldMissing)}.");
            if (heldShrink.Count > 0)
                Debug.LogWarning($"[Shape Transfer] Shrink keys are never on while measuring: {string.Join(", ", heldShrink)}.");
            // Transfer Inverted (2026-11-21, the owner; _inverted-shape-proposal): each inverted shape is on while measuring (at
            // its Active Shapes weight, else 100) and a made source shape, name + "_inverted", is transferred instead: the
            // shape's last frame × −(weight ÷ frame weight). At 100 it moves the clothing from the body with the shape on to the
            // body with it at 0: Unity adds shapes linearly and the source is measured with the last frame, linearly
            // (MeshDataExtractor). Correct penetration, smoothing and Outfit as one mesh then treat it as any shape.
            // The owner, later the same day: "if the said shape is 'Active' instead of just skipping it we automatically transfer
            // it as a inverted shape on a relevant mesh that is missing said shape". So every source shape on while measuring
            // (above 0) is inverted too, as well as the ones asked for (BlendShapeEntry.inverted: on at 100 when not active).
            // A target with its own shape of that name gets none (below).
            request.InvertedFrom = null;
            var toInvert = new List<string>();
            if (request.InvertedShapes != null) toInvert.AddRange(request.InvertedShapes);
            // Then the owner, on ticking it: "whenever a mesh doesn't have said shape but it is active on the base mesh we generate
            // a inverted shape when it's ticked". So only a ticked one; an unticked active shape is on and nothing is written.
            if (request.InvertActiveShapes && held != null)
            {
                var tickedNames = new HashSet<string>();
                foreach (int index in request.SelectedShapeIndices)
                    if (index >= 0 && index < request.SourceBlendShapes.Length && request.SourceBlendShapes[index] != null)
                        tickedNames.Add(request.SourceBlendShapes[index].Name);
                foreach (BlendShapeActivation h in held)
                    if (h != null && h.Weight > 0f && tickedNames.Contains(h.Name) && !toInvert.Contains(h.Name)) toInvert.Add(h.Name);
            }
            if (toInvert.Count > 0)
            {
                Mesh sourceMesh = request.SourceRenderer.sharedMesh;
                var shapes = new List<BlendShapeData>(request.SourceBlendShapes);
                var selection = new List<int>(request.SelectedShapeIndices);
                held ??= new List<BlendShapeActivation>();
                foreach (string name in toInvert)
                {
                    if (string.IsNullOrEmpty(name) || (request.InvertedFrom != null && request.InvertedFrom.ContainsValue(name))) continue;
                    int at = Array.FindIndex(request.SourceBlendShapes, s => s != null && s.Name == name);
                    string madeName = name + "_inverted";
                    string why = at < 0 ? "not on the source"
                        : ShrinkShapes.Ignored(sourceMesh, name) ? "a shrink key, never on"
                        : request.SourceBlendShapes[at].Weight == 0f ? "its last frame has weight 0"
                        : Array.Exists(request.SourceBlendShapes, s => s != null && s.Name == madeName) ? $"the source has a shape named {madeName} already"
                        : null;
                    if (why != null)
                    {
                        Debug.LogWarning($"[Shape Transfer] Not inverted: {name} ({why}).");
                        continue;
                    }
                    BlendShapeActivation on = held.Find(h => h != null && h.Name == name);
                    if (on == null) held.Add(on = new BlendShapeActivation(name, 100f));
                    else if (on.Weight <= 0f) on.Weight = 100f;   // listed at 0: nothing to go back from, so as unset
                    BlendShapeData shape = request.SourceBlendShapes[at];
                    float scale = -on.Weight / shape.Weight;
                    Vector3[] Scaled(Vector3[] from)
                    {
                        if (from == null) return null;
                        var to = new Vector3[from.Length];
                        for (int i = 0; i < from.Length; i++) to[i] = from[i] * scale;
                        return to;
                    }
                    shapes.Add(new BlendShapeData
                    {
                        Name = madeName, Weight = 100f,
                        DeltaVertices = Scaled(shape.DeltaVertices), DeltaNormals = Scaled(shape.DeltaNormals), DeltaTangents = Scaled(shape.DeltaTangents),
                    });
                    selection.Add(shapes.Count - 1);
                    (request.InvertedFrom ??= new Dictionary<string, string>())[madeName] = name;
                    if (request.ShapeMultipliers != null && request.ShapeMultipliers.TryGetValue(name, out float multiplier))
                        request.ShapeMultipliers[madeName] = multiplier;
                    log.Summary($"inverted: {madeName} (from {name} at {on.Weight:0.##})");
                }
                request.SourceBlendShapes = shapes.ToArray();
                request.SelectedShapeIndices = selection;
            }

            // Every listed name is held, so not transferred, even at weight 0 (the lists say "held" for each).
            var heldNames = new HashSet<string>();
            if (request.SourceShapesHeld != null)
                foreach (BlendShapeActivation h in request.SourceShapesHeld) if (h != null && !string.IsNullOrEmpty(h.Name)) heldNames.Add(h.Name);
            if (request.InvertedFrom != null) foreach (string name in request.InvertedFrom.Values) heldNames.Add(name);
            if (heldNames.Count > 0)
            {
                var kept = new List<int>();
                var notTransferred = new List<string>();
                foreach (int index in request.SelectedShapeIndices)
                {
                    string name = index >= 0 && index < request.SourceBlendShapes.Length ? request.SourceBlendShapes[index].Name : null;
                    if (name != null && heldNames.Contains(name))
                    {
                        // An inverted shape's own name is left out without a warning: its inverted shape is written.
                        if (request.InvertedFrom == null || !request.InvertedFrom.ContainsValue(name)) notTransferred.Add(name);
                    }
                    else kept.Add(index);
                }
                if (notTransferred.Count > 0)
                    Debug.LogWarning($"[Shape Transfer] Active on the source, so not transferred: {string.Join(", ", notTransferred)}.");
                if (kept.Count == 0)
                {
                    Stop(result, request, "Every ticked blendshape is active on the source; an active shape is not transferred.");
                    return result;
                }
                request.SelectedShapeIndices = kept;
            }

            log.Section("Request");
            log.Setting("source", request.SourceRenderer.name + " / mesh " + request.SourceRenderer.sharedMesh.name);
            log.Setting("sourceVerticesSplit", request.SourceRenderer.sharedMesh.vertexCount);
            log.Setting("shapesOnSource", request.SourceBlendShapes.Length);
            log.Setting("shapesSelected", request.SelectedShapeIndices.Count);
            log.Setting("targets", request.Targets.Count);
            if (held != null)
            {
                var parts = new List<string>();
                foreach (BlendShapeActivation h in held) parts.Add($"{h.Name} {h.Weight:0.##}");
                log.Setting("sourceShapesHeld", string.Join(", ", parts));
            }
            log.Section("Settings");
            log.Settings(request);
            log.Section("Run");

            int cpuCount = System.Environment.ProcessorCount;
            ThreadPool.GetMinThreads(out int workerMin, out int ioMin);
            if (workerMin < cpuCount)
                ThreadPool.SetMinThreads(cpuCount, ioMin);

            TransferMeshData sourceData = held != null
                ? MeshDataExtractor.ExtractWorldSpaceWithBlendShapes(request.SourceRenderer, held, request.TransformMode)
                : MeshDataExtractor.ExtractWorldSpace(request.SourceRenderer, request.TransformMode);

            // Bad geometry never stalls a run (2.0.97): a vertex that is not a number would put every vertex in one cell of
            // the smoothing's grid and make it compare all with all, for every shape.
            int badSource = CountNonFinite(sourceData.Vertices);
            if (badSource > 0)
            {
                string why = $"The source '{request.SourceRenderer.name}' has {badSource:N0} vertices that are not numbers (NaN or " +
                             "infinite): nothing was transferred. Fix or re-import the source mesh.";
                Stop(result, request, why, error: true);
                return result;
            }

            BaviLog.Detail($"[Shape Transfer] Transform mode: {request.TransformMode} | " +
                      $"Source LocalToWorld diagonal: ({sourceData.LocalToWorld.m00:F4}, {sourceData.LocalToWorld.m11:F4}, {sourceData.LocalToWorld.m22:F4}) | " +
                      $"Source vert[0]: {(sourceData.VertexCount > 0 ? sourceData.Vertices[0].ToString("F4") : "N/A")}");

            // Source mesh geometry for penetration correction (extracted once, shared across targets)
            Vector3[] sourceLocalVerts = request.CorrectPenetration ? MeshDataExtractor.LocalVertices(request.SourceRenderer.sharedMesh, held) : null;
            int[] sourceTriangles = request.CorrectPenetration ? request.SourceRenderer.sharedMesh.triangles : null;
            // The source's parts by bone, for the correction's part-aware test (2.0.107, Docs/38 V-6: the viewer's test):
            // built once, shared by every target and shape. Null keeps the whole-body test (an unreadable source cannot
            // get here).
            Vector3[] partsRest = null;
            ClippingParts sourceParts = request.CorrectPenetration
                ? ClippingParts.From(request.SourceRenderer, request.TransformMode, Mathf.Max(request.WeldVertices ? request.WeldDistance : 0f, 1e-6f),
                    out partsRest, out _, held)
                : null;
            // Its rest-pose body, once per run: every target's Smart precheck reads it (a review measured one per target).
            ClippingBody partsRestBody = sourceParts != null ? new ClippingBody(sourceParts, partsRest, null) : null;
            partsRestBody?.PrepareAllParts();

            // Weld source vertices (merge UV seam splits for clean KNN)
            var weldTimer = Stopwatch.StartNew();
            float weldEps = request.WeldVertices ? request.WeldDistance : 0f;
            WeldMap sourceWeldMap = MeshDataExtractor.ComputeWeldMap(sourceData.Vertices, weldEps);
            int srcWeldedCount = sourceWeldMap.WeldedCount;
            var srcWeldedWorldPos = new Vector3[srcWeldedCount];
            for (int wi = 0; wi < srcWeldedCount; wi++)
            {
                int[] originals = sourceWeldMap.WeldedToOriginal[wi];
                Vector3 sum = Vector3.zero;
                foreach (int oi in originals)
                    sum += sourceData.Vertices[oi];
                srcWeldedWorldPos[wi] = sum / originals.Length;
            }
            BaviLog.Detail($"[Shape Transfer] Source welded: {sourceData.VertexCount} → {srcWeldedCount} vertices ({weldTimer.ElapsedMilliseconds}ms)");
            // Legs spread (2.1.0): from here the source is matched and measured by place with its legs apart (LegSpreadPlaces).
            if (spread != null)
            {
                Vector3[] sourceSpread = spread.Offsets(request.SourceRenderer, request.SourceRenderer.sharedMesh);
                if (sourceSpread != null && sourceSpread.Length == sourceData.Vertices.Length)
                    srcWeldedWorldPos = WeldedMean(LegSpreadPlaces.Apply(sourceData.Vertices, sourceSpread), sourceWeldMap);
                else
                {
                    Debug.LogWarning("[Shape Transfer] Legs Spread: the source could not be posed; matched as the meshes are.");
                    spread = null;
                }
            }
            // Smooth far from the source measured to the source's surface (2.1.0, experimental): its tree, made when first needed.
            BVHTree sourceSurface = null;
            log.Metric("source.verticesSplit", sourceData.VertexCount);
            log.Metric("source.verticesWelded", srcWeldedCount);
            log.Metric("source.shapesSelected", request.SelectedShapeIndices.Count);

            // Log resolved targets for debugging
            {
                var targetNames = new System.Text.StringBuilder();
                targetNames.Append($"[Shape Transfer] Resolved {request.Targets.Count} target(s): ");
                for (int ti = 0; ti < request.Targets.Count; ti++)
                {
                    if (ti > 0) targetNames.Append(", ");
                    var t = request.Targets[ti];
                    targetNames.Append($"{t.Name} ({t.VertexCount}v)");
                }
                BaviLog.Detail(targetNames.ToString());
            }

            // The names this run may write: a target is never measured with one of them on (Active shapes).
            var selectedNames = new HashSet<string>();
            foreach (int index in request.SelectedShapeIndices)
                if (index >= 0 && index < request.SourceBlendShapes.Length) selectedNames.Add(request.SourceBlendShapes[index].Name);

            // Which targets run together (2.1.0, seventh round): each enabled target alone, as before, or with Outfit as one mesh
            // the targets of one outfit as one batch (OutfitMesh).
            List<(string Name, List<int> Targets)> batches = OutfitMesh.Batches(request.Targets, request.OutfitAsOneMesh);
            int stoppedAt = -1;   // the batch Cancel stopped before
            CancellationTokenSource targetLimit = null;

            // One target made ready: its mesh as the run starts from it, readable, its mask and its active shapes, extracted.
            // Null: skipped (it said why). In a batch of an outfit the others go on without it.
            PreparedTarget Prepare(TargetInfo target)
            {
                Mesh baseMesh = target.Renderer.sharedMesh;

                // Capture the renderer's CURRENT mesh up front. This is the mesh
                // the user has been editing in the BMesh editor (e.g. a
                // previously-generated `_v{N}` asset where the mask sidecar
                // actually lives). Below we may revert `sharedMesh` back to
                // the FBX-original for transfer, which would otherwise hide the
                // sidecar from the mask resolver. Callers that have already
                // reverted before calling Execute can supply an explicit
                // override via `request.MaskMeshOverrides`.
                Mesh paintedMesh = baseMesh;
                if (request.MaskMeshOverrides != null
                    && request.MaskMeshOverrides.TryGetValue(target.Renderer, out var overrideMesh)
                    && overrideMesh != null)
                {
                    paintedMesh = overrideMesh;
                }

                if (baseMesh == null)
                {
                    Debug.LogWarning($"[Shape Transfer] Skipping '{target.Name}': mesh is null.");
                    return null;
                }

                if (!baseMesh.isReadable)
                {
                    if (request.PreviewOnly)
                    {
                        // A preview reimports nothing: the mesh is named, and the real run turns Read/Write on.
                        result.AddFailure($"{target.Name}: its mesh cannot be read (Read/Write is off); a transfer turns it on.");
                        return null;
                    }
                    if (!MeshReadWrite.TryEnable(baseMesh))
                    {
                        // Named in the run's failures (2.1.0, a test: it was a Console warning only, the run said it
                        // succeeded, and the upload's list of meshes with no transferred shapes left it out).
                        string why = $"'{target.Name}': its mesh cannot be read (Read/Write is off and could not be turned on): skipped.";
                        result.AddFailure(why);
                        Debug.LogWarning("[Shape Transfer] " + why);
                        return null;
                    }
                    baseMesh = target.Renderer.sharedMesh;
                }

                // A run is made on the mesh the renderer shows, and its new version is made from that mesh: transfers compound
                // (the owner, 2026-11-20). Until then a window's run first put the renderer back on the mesh before every
                // Shape Transfer, so a second run with other shapes dropped the first run's.
                //
                // A preview (the window's Generate) tells the mesh's own shapes from the ones a transfer added: with Replace
                // existing shapes off it keeps the own ones, and makes a shape a transfer added again. The own shapes are
                // the ones on the mesh before the transfers on it (startMesh).
                Mesh startMesh = baseMesh;
                if (request.PreviewOnly && !request.IsBuildMode)
                    startMesh = BlendShapeWriter.MeshBeforeTransfers(baseMesh, target.Renderer, quiet: true) ?? baseMesh;

                // ── Resolve transfer mask up-front ──
                // Done before the heavy solver work so SkipTargetsMissingMask can
                // short-circuit the target without paying for a useless solve. The
                // resolved unwelded mask is reused at the per-vertex application
                // stage at the bottom of the target loop.
                //
                // Resolve against `paintedMesh`: the mesh the renderer shows, or the
                // caller's override (the component's Apply reverts its last apply
                // first, and a view's copy has no file). The mask sidecar is keyed
                // to whichever lineage mesh the user painted on; if the renderer was
                // pointing at `Cloth_v1.mesh` when the mask was painted, the sidecar
                // lives next to that asset, not next to the FBX. The unwelded mask
                // is sized to the painted mesh's vertex count, which equals the base
                // mesh's (a transfer keeps the triangles), so it lines up with the
                // displacement arrays produced below.
                float[] resolvedMask = null;
                bool maskSpecRequested = request.MaskSpec != null
                    && !string.IsNullOrEmpty(request.MaskSpec.MaskName);
                if (maskSpecRequested)
                {
                    resolvedMask = TransferMaskResolver.Resolve(
                        paintedMesh, target.Renderer != null ? target.Renderer.name : target.Name,
                        request.MaskSpec, request.VerboseDiagnostics, quiet: request.PreviewOnly);
                    if (resolvedMask == null && request.MaskSpec.SkipTargetsMissingMask)
                    {
                        Warn(result, request, $"Skipping '{target.Name}': mask '{request.MaskSpec.MaskName}' missing (Skip targets without the mask is on).");
                        return null;
                    }
                }

                // The target's active shapes (2.1.0): on while it is measured; every other shape at 0. A name this run
                // writes onto it is left out (Override off keeps an existing shape, so that one is not written).
                List<BlendShapeActivation> targetActive = null;
                if (request.TargetShapesActive != null && request.TargetShapesActive.Count > 0)
                {
                    // The names this run writes onto it: the asked ones, less the ones it keeps. With Replace existing shapes
                    // off a preview keeps the mesh's own shapes (startMesh's), and writes a shape a transfer added again (a
                    // review: a preview read the shown mesh, a written _vN, and Generate measured with a shape this run writes on).
                    Mesh keepsFrom = request.PreviewOnly && !request.IsBuildMode ? startMesh : baseMesh;
                    var written = new HashSet<string>(selectedNames);
                    if (!request.OverrideExisting)
                        for (int i = 0; i < keepsFrom.blendShapeCount; i++) written.Remove(keepsFrom.GetBlendShapeName(i));
                    var dropped = new List<string>();
                    // A row naming a shape an earlier transfer added, which this run does not write, is on: the mesh has it,
                    // and the new version keeps it (2026-11-20; until then a run started from the mesh without it).
                    targetActive = ActiveShapes.Target(target.Renderer, request.TargetShapesActive, written, dropped, request.ShrinkByName);
                    if (dropped.Count > 0)
                        BaviLog.Detail($"[Shape Transfer] {target.Name}: not on while measuring (a shrink key, or written by this run): {string.Join(", ", dropped)}");
                    if (targetActive != null) log.Summary($"target {target.Name}: active {ActiveShapes.Describe(targetActive)}");
                }
                TransferMeshData targetData = targetActive != null
                    ? MeshDataExtractor.ExtractWorldSpaceWithBlendShapes(target.Renderer, targetActive, request.TransformMode)
                    : MeshDataExtractor.ExtractWorldSpace(target.Renderer, request.TransformMode);

                int badTarget = CountNonFinite(targetData.Vertices);
                if (badTarget > 0)
                {
                    string why = $"'{target.Name}' has {badTarget:N0} vertices that are not numbers (NaN or infinite): skipped, " +
                                 "nothing was written for it. The other meshes go on.";
                    result.AddFailure(why);
                    Debug.LogError("[Shape Transfer] " + why);
                    log.Summary($"target {target.Name}: status=failed; non-finite vertices");
                    return null;
                }

                // Legs spread: its places with the legs apart (the mesh just extracted); its own positions when it cannot be posed.
                Vector3[] place = null;
                if (spread != null)
                {
                    Vector3[] offsets = spread.Offsets(target.Renderer, target.Renderer.sharedMesh);
                    place = offsets != null && offsets.Length == targetData.Vertices.Length ? LegSpreadPlaces.Apply(targetData.Vertices, offsets) : null;
                    if (place == null) BaviLog.Detail($"[Shape Transfer] {target.Name}: Legs Spread could not pose it; matched where it is.");
                }

                return new PreparedTarget
                {
                    Target = target, BaseMesh = baseMesh, StartMesh = startMesh, ResolvedMask = resolvedMask,
                    MaskSpecRequested = maskSpecRequested, Data = targetData, Place = place,
                };
            }

            for (int batchIndex = 0; batchIndex < batches.Count; batchIndex++)
            {
                (string batchName, List<int> batch) = batches[batchIndex];
                int targetIndex = batch[0];

                // Cancel (the progress bar) stops the run between targets: what was written is kept, the rest is skipped.
                if (request.Progress != null && request.Progress(batchName, targetIndex / (float)request.Targets.Count))
                {
                    stoppedAt = batchIndex;
                    break;
                }
                // The time limit: past it the target's work stops, nothing is written for it, and the next one runs. An outfit
                // run as one mesh has the limit once per mesh.
                float timeLimit = request.TargetTimeLimitSeconds * batch.Count;
                targetLimit?.Dispose();
                targetLimit = new CancellationTokenSource();
                if (timeLimit > 0f)
                    targetLimit.CancelAfter(TimeSpan.FromSeconds(timeLimit));
                request.TargetCancellation = targetLimit.Token;
                var targetClock = Stopwatch.StartNew();

                var members = new List<PreparedTarget>();
                foreach (int t in batch)
                {
                    PreparedTarget prepared = Prepare(request.Targets[t]);
                    if (prepared != null) members.Add(prepared);
                }
                if (members.Count == 0) continue;
                // One mesh (a batch whose other meshes were skipped too) runs exactly as a target on its own.
                PreparedTarget only = members.Count == 1 ? members[0] : null;
                OutfitMesh outfit = null;
                if (only == null)
                {
                    var renderers = new List<SkinnedMeshRenderer>();
                    var meshes = new List<Mesh>();
                    var datas = new List<TransferMeshData>();
                    foreach (PreparedTarget m in members) { renderers.Add(m.Target.Renderer); meshes.Add(m.BaseMesh); datas.Add(m.Data); }
                    outfit = OutfitMesh.Merge(renderers, meshes, datas);
                    var memberNames = new List<string>();
                    foreach (PreparedTarget m in members) memberNames.Add(m.Target.Name);
                    BaviLog.Detail($"[Shape Transfer] Outfit '{batchName}' as one mesh: {string.Join(", ", memberNames)} " +
                                   $"({outfit.Data.VertexCount} vertices, {outfit.SeamVertices} on seams between them)");
                    log.Summary($"outfit {batchName}: as one mesh: {string.Join(", ", memberNames)}; seamVertices={outfit.SeamVertices}");
                }
                string unitName = only != null ? only.Target.Name : batchName;
                TransferMeshData targetData = only != null ? only.Data : outfit.Data;


                var phaseTimer = Stopwatch.StartNew();

                // Weld target vertices and merge with source for point cloud heat solve
                WeldMap targetWeldMap = MeshDataExtractor.ComputeWeldMap(targetData.Vertices, weldEps);
                int tgtWeldedCount = targetWeldMap.WeldedCount;
                var tgtWeldedWorldPos = new Vector3[tgtWeldedCount];
                for (int wi = 0; wi < tgtWeldedCount; wi++)
                {
                    int[] originals = targetWeldMap.WeldedToOriginal[wi];
                    Vector3 sum = Vector3.zero;
                    foreach (int oi in originals)
                        sum += targetData.Vertices[oi];
                    tgtWeldedWorldPos[wi] = sum / originals.Length;
                }
                // Legs spread (2.1.0): the target is matched, smoothed and measured by place with its legs apart; the clipping
                // test reads where it really is (tgtWeldedRealPos).
                Vector3[] tgtWeldedRealPos = null;
                if (spread != null)
                {
                    var placed = new Vector3[targetData.Vertices.Length];
                    bool any = false;
                    foreach (PreparedTarget m in members)
                    {
                        int offset = only != null ? 0 : outfit.Parts[members.IndexOf(m)].Offset;
                        Vector3[] from = m.Place ?? m.Data.Vertices;
                        any |= m.Place != null;
                        System.Array.Copy(from, 0, placed, offset, from.Length);
                    }
                    if (any)
                    {
                        tgtWeldedRealPos = tgtWeldedWorldPos;
                        tgtWeldedWorldPos = WeldedMean(placed, targetWeldMap);
                    }
                }

                int totalMerged = srcWeldedCount + tgtWeldedCount;
                var mergedPositions = new Vector3[totalMerged];
                System.Array.Copy(srcWeldedWorldPos, 0, mergedPositions, 0, srcWeldedCount);
                System.Array.Copy(tgtWeldedWorldPos, 0, mergedPositions, srcWeldedCount, tgtWeldedCount);

                // Run geometry diagnostics on full merged cloud (gated — off by default)
                // One target: its mesh's own vertices and triangles. An outfit as one mesh: the joined mesh, whose own space is the
                // matching space; its offsets go to each mesh's space after the run.
                Vector3[] localVerts = only != null ? only.BaseMesh.vertices : outfit.Data.Vertices;
                int[] targetTris = only != null ? only.BaseMesh.triangles : outfit.Data.Triangles;
                if (request.VerboseDiagnostics)
                {
                    LogPointCloudDiagnostics(unitName, mergedPositions, srcWeldedCount,
                        tgtWeldedCount, targetTris, localVerts, targetWeldMap);
                }

                long mergeMs = phaseTimer.ElapsedMilliseconds;
                phaseTimer.Restart();

                BaviLog.Detail($"[Shape Transfer] {unitName}: merged point cloud — " +
                          $"{srcWeldedCount} src + {tgtWeldedCount} tgt = {totalMerged} welded points ({mergeMs}ms)");

                Vector3[] baseNormals = ComputeVertexNormals(localVerts, targetTris);

                // Compute spatial smoothing radius from world-space edge lengths so it
                // matches the world-space positions used in SpatialSmooth/SpatialSmoothByDistance.
                // Using local verts here would give a wrong radius when the mesh has non-identity scale.
                float spatialSmoothRadius = 0f;
                if (request.SmoothIterations > 0 || (request.DistanceSmoothEnabled && request.DistanceSmoothRadius > 0f))
                {
                    spatialSmoothRadius = SmoothingRadius(targetData.Vertices, targetData.Triangles, unitName);
                }

                // Welded adjacency is no longer needed by the active smoothing helpers
                // (they all operate on welded world positions via spatial hash grids).
                // Removed in Phase 2 to skip the per-target HashSet build; reintroduce here
                // if a future topology-Laplacian smoothing pass is added.

                // Local↔world matrices — needed by both the smoothing cache (rest-pose
                // penetration scan transforms source local verts) and the per-shape workers.
                Matrix4x4 targetWorldToLocal = targetData.WorldToLocal;
                Matrix4x4 sourceLocalToWorld = sourceData.LocalToWorld;

                // ── Per-target smoothing cache (Phase 1) ──
                // Compute nearest-source distances/indices and (optionally) rest-pose
                // penetration data ONCE here so the smoothing helpers don't repeat
                // O(N×M) brute scans for every blendshape in the batch.
                bool needNearestSrc =
                    request.SourceClampFactor > 0f ||
                    request.DistanceAttenuationRadius > 0f ||
                    (request.DistanceSmoothEnabled && request.DistanceSmoothRadius > 0f && spatialSmoothRadius > 0f);
                bool needRestPenetration =
                    request.CorrectPenetration &&
                    request.PenetrationMode == PenetrationMode.Smart &&
                    sourceLocalVerts != null && sourceTriangles != null;

                var smoothingCache = new TargetSmoothingCache { TargetRealPos = tgtWeldedRealPos };
                if (needNearestSrc)
                {
                    DisplacementSmoother.ComputeNearestSource(
                        tgtWeldedWorldPos, srcWeldedWorldPos,
                        out smoothingCache.NearestSrcIdx,
                        out smoothingCache.NearestSrcDistSq);
                }
                // Smooth far from the source measures to the source's surface (2.1.0; an experimental switch for a day, built in
                // at the owner's word, data version 6): each vertex's distance to the closest point on a triangle, so neighbours
                // as near to the surface read alike (the nearest vertex's distance swings by up to half a body edge between them).
                if (request.DistanceSmoothEnabled && request.DistanceSmoothRadius > 0f && spatialSmoothRadius > 0f)
                {
                    sourceSurface ??= new BVHTree(srcWeldedWorldPos, RemapTrianglesToWelded(sourceData.Triangles, sourceWeldMap));
                    var surfaceDistSq = new float[tgtWeldedCount];
                    BVHTree tree = sourceSurface;
                    Vector3[] at = tgtWeldedWorldPos;
                    float[] vertexDistSq = smoothingCache.NearestSrcDistSq;
                    System.Threading.Tasks.Parallel.For(0, tgtWeldedCount, i =>
                    {
                        BVHHit hit = tree.FindClosest(at[i]);
                        surfaceDistSq[i] = hit.Valid ? (at[i] - hit.ClosestPoint).sqrMagnitude : (vertexDistSq != null ? vertexDistSq[i] : 0f);
                    });
                    smoothingCache.NearestSrcSurfaceDistSq = surfaceDistSq;
                }
                if (sourceParts != null)
                {
                    smoothingCache.Parts = sourceParts;
                    smoothingCache.TargetBones = (only != null
                                                     ? ClippingMesh.BonesFor(only.Target.Renderer, targetWeldMap, sourceParts)
                                                     : outfit.BonesFor(targetWeldMap, sourceParts))
                                                 ?? NoBones(tgtWeldedCount);
                }
                if (needRestPenetration)
                {
                    int tgtCountForRest = tgtWeldedWorldPos.Length;
                    Vector3[] restPos = tgtWeldedRealPos ?? tgtWeldedWorldPos;   // where the vertices really are (Legs spread)
                    var wasClipping = new bool[tgtCountForRest];
                    const float clipEpsilon = 0.0001f;
                    int preClipCount = 0;

                    if (sourceParts != null)
                    {
                        // The part-aware test at rest: the same as the correction's and the viewer's.
                        ClippingBody restBody = partsRestBody;
                        int[] bones = smoothingCache.TargetBones;
                        System.Threading.Tasks.Parallel.For(0, tgtCountForRest, i =>
                        {
                            if (restBody.Measure(restPos[i], bones[i], clipEpsilon, out _) < -clipEpsilon)
                                wasClipping[i] = true;
                        });
                    }
                    else
                    {
                        int srcVertCount = sourceLocalVerts.Length;
                        var restSrcWorld = new Vector3[srcVertCount];
                        for (int i = 0; i < srcVertCount; i++)
                            restSrcWorld[i] = sourceLocalToWorld.MultiplyPoint3x4(sourceLocalVerts[i]);
                        Vector3[] restNormals = ComputeVertexNormals(restSrcWorld, sourceTriangles);
                        var restBvh = new BVHTree(restSrcWorld, sourceTriangles);
                        System.Threading.Tasks.Parallel.For(0, tgtCountForRest, i =>
                        {
                            BVHHit hit = restBvh.FindClosest(restPos[i]);
                            if (!hit.Valid) return;
                            int tri = hit.TriangleIndex;
                            Vector3 n = restNormals[sourceTriangles[tri * 3]] * hit.Barycentric.x
                                      + restNormals[sourceTriangles[tri * 3 + 1]] * hit.Barycentric.y
                                      + restNormals[sourceTriangles[tri * 3 + 2]] * hit.Barycentric.z;
                            float nMag = n.magnitude;
                            if (nMag < 1e-8f) return;
                            if (Vector3.Dot(restPos[i] - hit.ClosestPoint, n / nMag) < -clipEpsilon)
                                wasClipping[i] = true;
                        });
                        smoothingCache.RestSrcWorld = restSrcWorld;
                        smoothingCache.RestSrcNormals = restNormals;
                        smoothingCache.RestBvh = restBvh;
                    }

                    for (int i = 0; i < tgtCountForRest; i++)
                        if (wasClipping[i]) preClipCount++;

                    if (preClipCount > 0)
                        BaviLog.Detail($"[Shape Transfer] Penetration correction (Smart): " +
                            $"skipping {preClipCount}/{tgtCountForRest} vertices already clipping in rest pose");

                    smoothingCache.WasClipping = wasClipping;
                    smoothingCache.HasRestPenetrationData = true;
                }

                // Build list of shapes to process: each one some mesh of the batch does not keep (Override off keeps a shape a
                // mesh has; with one mesh, the shapes it lacks).
                var shapesToProcess = new List<(int shapeIdx, string name, BlendShapeData data)>();

                // Cache existing shape names ONCE per target so SkipExisting becomes O(1) per shape
                // instead of an O(N) GetBlendShapeName scan repeated for every selected shape.
                foreach (PreparedTarget m in members)
                {
                    if (!request.SkipExisting) continue;
                    // A preview's renderer still shows its mesh; a run would start from startMesh (see above).
                    Mesh namesFrom = request.PreviewOnly ? m.StartMesh : m.BaseMesh;
                    m.Existing = new HashSet<string>();
                    int count = namesFrom.blendShapeCount;
                    for (int i = 0; i < count; i++)
                        m.Existing.Add(namesFrom.GetBlendShapeName(i));
                }

                foreach (int shapeIdx in request.SelectedShapeIndices)
                {
                    string shapeName = request.SourceBlendShapes[shapeIdx].Name;
                    bool wanted = false;
                    foreach (PreparedTarget m in members)
                    {
                        if (m.Existing != null && m.Existing.Contains(shapeName))
                        {
                            m.SkippedExisting++;
                            m.KeptNames.Add(shapeName);
                        }
                        else wanted = true;
                    }
                    if (wanted) shapesToProcess.Add((shapeIdx, shapeName, request.SourceBlendShapes[shapeIdx]));
                }

                int batchCount = shapesToProcess.Count;
                if (batchCount == 0 && request.PreviewOnly)
                {
                    // Kept as it is: a transfer with Override Off would write nothing here.
                    foreach (PreparedTarget m in members)
                    {
                        var keptPreview = new TargetPreview { Renderer = m.Target.Renderer, BaseMesh = m.BaseMesh, StartMesh = m.StartMesh, Kept = true };
                        keptPreview.KeptShapes.AddRange(m.KeptNames);
                        result.Previews.Add(keptPreview);
                    }
                    continue;
                }
                if (batchCount == 0)
                {
                    foreach (PreparedTarget m in members)
                        Debug.LogWarning($"[Shape Transfer] {m.Target.Name}: 0 shapes to process " +
                                         $"({m.SkippedExisting} skipped as existing on '{m.BaseMesh.name}'). " +
                                         "Enable 'Override Blendshapes' to replace existing shapes, or revert " +
                                         "the mesh to its original import first.");
                    continue;
                }
                // Both transfer methods require this DLL. An unavailable solver is an
                // execution failure, not a shape that was stripped below threshold.
                if (!NativeSolvers.IsAvailable)
                {
                    string failure = $"Target '{unitName}': {NativeSolvers.UnavailableReason}";
                    result.AddFailure(failure);
                    Debug.LogError("[Shape Transfer] " + failure);
                    log.Summary($"target {unitName}: status=failed; {NativeSolvers.UnavailableReason}");
                    continue;
                }
                var batchResults = new (string name, float weight, Vector3[] disps, Vector3[] normals, Vector3[] tangents, bool valid, string error)[batchCount];
                request.PreviewCorrections = request.PreviewOnly ? new System.Collections.Concurrent.ConcurrentDictionary<string, Vector3[]>() : null;
                request.PreviewSmoothing = request.PreviewOnly ? new System.Collections.Concurrent.ConcurrentDictionary<string, float[][]>() : null;
                // A preview's record of how each welded vertex got its offset and its distance to the source (Surface Projection).
                byte[] batchOrigin = null;
                float[] batchDistance = null;
                float batchAnchor = 0f;
                // What the shapes are computed with: the request; for an outfit as one mesh, a copy that leaves Skip empty
                // shapes and Recalculate normals to each mesh after the split (its offsets are in metres, its normals its own).
                TransferRequest work = request;
                if (outfit != null)
                {
                    work = request.Copy();
                    work.StripEmptyShapes = false;
                    work.RecalculateNormals = false;
                }
                long processMs = 0;
                string methodUsed = "SurfaceProjection";

                if (request.Method == TransferMethod.SurfaceProjection && NativeSolvers.IsAvailable)
                {
                    // ── Surface Projection pipeline ──

                    // Sub-phase timers — break "proj+laplacian" into its components so we
                    // can see which one dominates per-target. Capture-and-restart pattern.
                    var subTimer = System.Diagnostics.Stopwatch.StartNew();
                    long tFlatten = 0, tProject = 0, tWeightMatch = 0, tWeightRefine = 0,
                         tCleanSrc = 0, tConfidence = 0, tIslands = 0, tIdw = 0,
                         tLaplacian = 0, tFactorize = 0;

                    // Build welded source triangles for AABB projection
                    int[] srcWeldedTris = RemapTrianglesToWelded(sourceData.Triangles, sourceWeldMap);
                    int srcWeldedTriCount = srcWeldedTris.Length / 3;

                    if (srcWeldedTriCount == 0)
                    {
                        Debug.LogWarning($"[Shape Transfer] {unitName}: source has no valid welded triangles. " +
                                         "Falling back to PointCloudHeat.");
                        goto heatSolverFallback;
                    }

                    // Flatten source welded positions to double[]
                    var srcFlatVerts = new double[srcWeldedCount * 3];
                    for (int i = 0; i < srcWeldedCount; i++)
                    {
                        srcFlatVerts[i * 3 + 0] = srcWeldedWorldPos[i].x;
                        srcFlatVerts[i * 3 + 1] = srcWeldedWorldPos[i].y;
                        srcFlatVerts[i * 3 + 2] = srcWeldedWorldPos[i].z;
                    }

                    // Flatten target welded positions to double[]
                    var tgtFlatVerts = new double[tgtWeldedCount * 3];
                    for (int i = 0; i < tgtWeldedCount; i++)
                    {
                        tgtFlatVerts[i * 3 + 0] = tgtWeldedWorldPos[i].x;
                        tgtFlatVerts[i * 3 + 1] = tgtWeldedWorldPos[i].y;
                        tgtFlatVerts[i * 3 + 2] = tgtWeldedWorldPos[i].z;
                    }
                    tFlatten = subTimer.ElapsedMilliseconds; subTimer.Restart();

                    // Closest-point-on-mesh (cached: shared across all shapes for this target)
                    if (!NativeSolvers.ClosestPointOnMesh(
                        tgtFlatVerts, tgtWeldedCount,
                        srcFlatVerts, srcWeldedCount,
                        srcWeldedTris, srcWeldedTriCount,
                        out double[] cachedSqrDist,
                        out int[] cachedFaceIndices,
                        out double[] cachedBaryCoords))
                    {
                        Debug.LogWarning($"[Shape Transfer] {unitName}: closest_point_on_mesh failed. " +
                                         "Falling back to PointCloudHeat.");
                        goto heatSolverFallback;
                    }
                    tProject = subTimer.ElapsedMilliseconds; subTimer.Restart();

                    // ── Weight-aware source refinement ──
                    // For each target vertex whose closest-match source triangle has poor
                    // bone-weight similarity, search K nearest candidates and pick the first
                    // with acceptable weights. Updates cached arrays in-place so the rest
                    // of the pipeline (λ, solver, post-process) sees refined matches.
                    bool[] weightInpaintMask = null;
                    bool[] forceAnchorMask = null;
                    if (request.WeightAwareMatching
                        && request.SourceRenderer != null
                        && request.SourceRenderer.bones != null && request.SourceRenderer.bones.Length > 0
                        && (only != null
                            ? only.Target.Renderer != null && only.Target.Renderer.bones != null && only.Target.Renderer.bones.Length > 0
                            : outfit.AllPartsHaveBones))
                    {
                        var srcWeights = BoneWeightExtractor.Extract(request.SourceRenderer);
                        var tgtWeights = only != null ? BoneWeightExtractor.Extract(only.Target.Renderer) : outfit.Weights();
                        var boneMap = BoneMapper.BuildMapping(request.SourceRenderer.bones, only != null ? only.Target.Renderer.bones : tgtWeights.Bones);

                        int srcBoneCount = srcWeights.BoneCount;
                        int tgtBoneCount = tgtWeights.BoneCount;
                        float simThreshold = request.WeightMatchThreshold;

                        var srcWeldedToOrig = sourceWeldMap.WeldedToOriginal;
                        var tgtWeldedToOrig = targetWeldMap.WeldedToOriginal;

                        // Mark source bones whose name matches any user-specified penalized
                        // pattern.  When a target vertex has zero weight on such a bone but
                        // the source candidate does, the candidate gets an amplified penalty.
                        var isPenalizedSrcBone = new bool[srcBoneCount];
                        int penalizedBoneCount = 0;
                        {
                            var patterns = (request.WeightMatchPenalizedBones ?? "")
                                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                            var srcBones = request.SourceRenderer.bones;
                            for (int sb = 0; sb < srcBoneCount; sb++)
                            {
                                if (sb >= srcBones.Length || srcBones[sb] == null) continue;
                                string boneName = srcBones[sb].name;
                                for (int p = 0; p < patterns.Length; p++)
                                {
                                    string pat = patterns[p].Trim();
                                    if (string.IsNullOrEmpty(pat)) continue;
                                    bool isExact = pat.StartsWith("=");
                                    string patVal = isExact ? pat.Substring(1) : pat;
                                    if (string.IsNullOrEmpty(patVal)) continue;
                                    bool hit = isExact
                                        ? string.Equals(boneName, patVal, StringComparison.OrdinalIgnoreCase)
                                        : boneName.IndexOf(patVal, StringComparison.OrdinalIgnoreCase) >= 0;
                                    if (hit)
                                    {
                                        isPenalizedSrcBone[sb] = true;
                                        penalizedBoneCount++;
                                        break;
                                    }
                                }
                            }
                        }
                        float foreignPenalty = request.WeightMatchForeignPenalty;

                        // Identify source bones with no target counterpart at all.
                        // Vertices heavily weighted to these can never reach the sim
                        // threshold, so refinement would be pointless and harmful.
                        var isUnmappedSrcBone = new bool[srcBoneCount];
                        int unmappedBoneCount = 0;
                        for (int sb = 0; sb < srcBoneCount; sb++)
                        {
                            if (boneMap.SourceToTarget[sb] < 0)
                            {
                                isUnmappedSrcBone[sb] = true;
                                unmappedBoneCount++;
                            }
                        }

                        // Identify target bones with no source counterpart.
                        // Target vertices heavily weighted to these have unreliable
                        // similarity (the source can never contribute matching weight),
                        // so we exclude them from refinement to keep the original
                        // geometric match.
                        var isUnmappedTgtBone = new bool[tgtBoneCount];
                        int unmappedTgtBoneCount = 0;
                        for (int tb = 0; tb < tgtBoneCount; tb++)
                        {
                            if (boneMap.TargetToSource[tb] < 0)
                            {
                                isUnmappedTgtBone[tb] = true;
                                unmappedTgtBoneCount++;
                            }
                        }

                        // Phase 1: fast-path check — compute similarity for every target vertex
                        //   using the single closest match already in the cached arrays.
                        //   Also compute unmatched weight to detect vertices that should be
                        //   excluded from refinement (unmatched bone weight makes sim unreliable).
                        var similarity = new float[tgtWeldedCount];
                        var penalizedForeignWeights = new float[tgtWeldedCount];
                        var needsRefinement = new bool[tgtWeldedCount];
                        int needsRefineCount = 0;
                        int srcUnmatchedExcludedCount = 0;
                        int tgtUnmatchedExcludedCount = 0;

                        for (int i = 0; i < tgtWeldedCount; i++)
                        {
                            int tgtOrig = tgtWeldedToOrig[i][0];

                            // Check target vertex unmapped weight first (cheap, no source lookup).
                            // If this vertex is mostly weighted to target bones that have no
                            // source counterpart, similarity will always be low — skip refinement.
                            float tgtUnmatchedW = 0f;
                            for (int tb = 0; tb < tgtBoneCount; tb++)
                            {
                                if (!isUnmappedTgtBone[tb]) continue;
                                float w = tgtWeights.GetWeight(tgtOrig, tb);
                                if (w > 0f) tgtUnmatchedW += w;
                            }
                            if (tgtUnmatchedW > 1f - simThreshold)
                            {
                                tgtUnmatchedExcludedCount++;
                                continue;
                            }

                            int fi = cachedFaceIndices[i];
                            int va = srcWeldedTris[fi * 3 + 0];
                            int vb = srcWeldedTris[fi * 3 + 1];
                            int vc = srcWeldedTris[fi * 3 + 2];
                            float bu = (float)cachedBaryCoords[i * 3 + 0];
                            float bv = (float)cachedBaryCoords[i * 3 + 1];
                            float bw = (float)cachedBaryCoords[i * 3 + 2];

                            float dot = 0f;
                            float penFW = 0f;
                            float unmatchedW = 0f;
                            for (int sb = 0; sb < srcBoneCount; sb++)
                            {
                                int origA = srcWeldedToOrig[va][0];
                                int origB = srcWeldedToOrig[vb][0];
                                int origC = srcWeldedToOrig[vc][0];
                                float interp = bu * srcWeights.GetWeight(origA, sb)
                                             + bv * srcWeights.GetWeight(origB, sb)
                                             + bw * srcWeights.GetWeight(origC, sb);
                                if (interp <= 0f) continue;

                                int tb = boneMap.SourceToTarget[sb];
                                if (tb >= 0 && tgtWeights.GetWeight(tgtOrig, tb) > 0f)
                                    dot += tgtWeights.GetWeight(tgtOrig, tb) * interp;
                                else if (isPenalizedSrcBone[sb])
                                    penFW += interp;

                                if (isUnmappedSrcBone[sb])
                                    unmatchedW += interp;
                            }

                            similarity[i] = dot;
                            penalizedForeignWeights[i] = penFW;

                            // Exclude from refinement if unmatched bone weight makes it
                            // impossible to reach the threshold — max achievable sim is
                            // (1 - unmatchedW), so if that's below threshold, skip.
                            if (unmatchedW > 1f - simThreshold)
                            {
                                srcUnmatchedExcludedCount++;
                                continue;
                            }

                            if (dot < simThreshold)
                            {
                                needsRefinement[i] = true;
                                needsRefineCount++;
                            }
                        }

                        // Log names of penalized bones for diagnostics
                        var penalizedNames = new System.Collections.Generic.List<string>();
                        {
                            var srcBones2 = request.SourceRenderer.bones;
                            for (int sb = 0; sb < srcBoneCount; sb++)
                            {
                                if (isPenalizedSrcBone[sb] && sb < srcBones2.Length && srcBones2[sb] != null)
                                    penalizedNames.Add(srcBones2[sb].name);
                            }
                        }

                        BaviLog.Detail($"[Shape Transfer] {unitName}: weight-aware matching — " +
                            $"{needsRefineCount}/{tgtWeldedCount} vertices need refinement " +
                            $"(threshold {simThreshold:F2}), " +
                            $"excluded: {srcUnmatchedExcludedCount} src-unmatched + {tgtUnmatchedExcludedCount} tgt-unmatched, " +
                            $"bone mapping: {boneMap.MappedCount}/{srcBoneCount} src bones mapped " +
                            $"({unmappedBoneCount} unmatched: [{string.Join(", ", boneMap.UnmappedSourceNames)}]), " +
                            $"penalized bones ({penalizedBoneCount}): [{string.Join(", ", penalizedNames)}]");
                        tWeightMatch = subTimer.ElapsedMilliseconds; subTimer.Restart();

                        // Phase 2: K-closest refinement for incompatible vertices
                        if (needsRefineCount > 0)
                        {
                            // Build C# BVH from the same welded source mesh
                            var srcWeldedVerts3 = new Vector3[srcWeldedCount];
                            for (int i = 0; i < srcWeldedCount; i++)
                                srcWeldedVerts3[i] = srcWeldedWorldPos[i];
                            var bvh = new BVHTree(srcWeldedVerts3, srcWeldedTris);

                            float anchorDistForSearch = request.AnchorDistance;
                            if (anchorDistForSearch <= 0f)
                            {
                                var sortedDist2 = new float[tgtWeldedCount];
                                for (int si = 0; si < tgtWeldedCount; si++)
                                    sortedDist2[si] = (float)Math.Sqrt(cachedSqrDist[si]);
                                Array.Sort(sortedDist2);
                                int p75Idx = Mathf.Clamp((int)(tgtWeldedCount * 0.75f), 0, tgtWeldedCount - 1);
                                float p75d = sortedDist2[p75Idx];
                                float mult2 = request.AnchorAutoMultiplier > 0f ? request.AnchorAutoMultiplier : 2f;
                                anchorDistForSearch = p75d > 0f ? p75d * mult2 : 0.03f;
                            }
                            float maxSearchDist = anchorDistForSearch * 10f;
                            int maxK = 100;

                            weightInpaintMask = new bool[tgtWeldedCount];
                            int refinedCount = 0;
                            int fallbackUsedCount = 0;
                            long totalCandidatesSearched = 0;

                            // Per-thread results to avoid contention
                            var localRefinedCount = new int[tgtWeldedCount];

                            // Distance-penalty reference scale: 2× anchor ≈ 6× avg edge length.
                            // At one refScale of excess distance the weight-similarity contribution
                            // is halved, so a candidate must have significantly better weights to
                            // justify being farther away.
                            float refScale = anchorDistForSearch * 2f;

                            // Track how many vertices the penalty actively rescued
                            int penaltyRescuedCount = 0;

                            Parallel.For(0, tgtWeldedCount, i =>
                            {
                                if (!needsRefinement[i]) return;

                                int tgtOrig = tgtWeldedToOrig[i][0];
                                Vector3 tgtPos = tgtWeldedWorldPos[i];
                                float closestDist = (float)Math.Sqrt(cachedSqrDist[i]);

                                var candidates = bvh.FindKClosest(tgtPos, maxK, maxSearchDist);
                                Interlocked.Add(ref totalCandidatesSearched, (long)candidates.Count);

                                // Original match adjusted score using penalized bone penalty.
                                // Penalized bones (user-specified, e.g. "breast") that the
                                // target vertex doesn't use get amplified penalty.
                                float origPenPenalty = Mathf.Max(0f, 1f - penalizedForeignWeights[i] * foreignPenalty);
                                float originalScore = similarity[i] * origPenPenalty;
                                bool originalIsPenalized = penalizedForeignWeights[i] > 0f;
                                float bestScore = originalScore;
                                int bestCandIdx = -1;
                                float bestCandSim = 0f;

                                // When the original is penalized and all candidates also score 0,
                                // we still want to pick the candidate with the LEAST penalized
                                // weight rather than keeping the terrible original.
                                float lowestPenFW = penalizedForeignWeights[i];
                                int leastPenalizedIdx = -1;

                                for (int c = 0; c < candidates.Count; c++)
                                {
                                    var hit = candidates[c];
                                    int triBase = hit.TriangleIndex * 3;
                                    int cva = srcWeldedTris[triBase + 0];
                                    int cvb = srcWeldedTris[triBase + 1];
                                    int cvc = srcWeldedTris[triBase + 2];
                                    float cbu = hit.Barycentric.x;
                                    float cbv = hit.Barycentric.y;
                                    float cbw = hit.Barycentric.z;

                                    // Compute source weights at candidate point via barycentric interp
                                    float dot = 0f;
                                    float candidatePenFW = 0f;
                                    for (int sb = 0; sb < srcBoneCount; sb++)
                                    {
                                        int origA = srcWeldedToOrig[cva][0];
                                        int origB = srcWeldedToOrig[cvb][0];
                                        int origC = srcWeldedToOrig[cvc][0];
                                        float interp = cbu * srcWeights.GetWeight(origA, sb)
                                                     + cbv * srcWeights.GetWeight(origB, sb)
                                                     + cbw * srcWeights.GetWeight(origC, sb);
                                        if (interp <= 0f) continue;

                                        int tb = boneMap.SourceToTarget[sb];
                                        if (tb >= 0 && tgtWeights.GetWeight(tgtOrig, tb) > 0f)
                                            dot += tgtWeights.GetWeight(tgtOrig, tb) * interp;
                                        else if (isPenalizedSrcBone[sb])
                                            candidatePenFW += interp;
                                    }

                                    // Combined score: penalized bone penalty × distance decay.
                                    // Penalized bones (user-specified, e.g. "breast") that the
                                    // target vertex doesn't use get amplified penalty.
                                    float excessDist = Mathf.Max(0f, hit.Distance - closestDist);
                                    float distFactor = refScale / (refScale + excessDist);
                                    float penPenalty = Mathf.Max(0f, 1f - candidatePenFW * foreignPenalty);
                                    float adjustedSim = dot * penPenalty;
                                    float score = adjustedSim * distFactor;

                                    if (score > bestScore)
                                    {
                                        bestScore = score;
                                        bestCandIdx = c;
                                        bestCandSim = dot;
                                    }

                                    // Track least-penalized candidate as rescue fallback
                                    if (originalIsPenalized && candidatePenFW < lowestPenFW)
                                    {
                                        lowestPenFW = candidatePenFW;
                                        leastPenalizedIdx = c;
                                    }
                                }

                                if (bestCandIdx >= 0)
                                {
                                    // A candidate beat the original combined score — accept it
                                    var best = candidates[bestCandIdx];
                                    cachedFaceIndices[i] = best.TriangleIndex;
                                    cachedBaryCoords[i * 3 + 0] = best.Barycentric.x;
                                    cachedBaryCoords[i * 3 + 1] = best.Barycentric.y;
                                    cachedBaryCoords[i * 3 + 2] = best.Barycentric.z;
                                    cachedSqrDist[i] = (double)best.Distance * best.Distance;
                                    // 1 = passes sim threshold, 2 = improved but still below
                                    localRefinedCount[i] = bestCandSim >= simThreshold ? 1 : 2;
                                }
                                else if (originalIsPenalized && leastPenalizedIdx >= 0)
                                {
                                    // Original is penalized and no candidate scored higher, but
                                    // we found one with less penalized bone weight — rescue it.
                                    // This handles the case where ALL candidates in range have
                                    // some penalized weight and all score 0, but one has e.g.
                                    // 5% breast vs. the original's 40%.
                                    var rescue = candidates[leastPenalizedIdx];
                                    cachedFaceIndices[i] = rescue.TriangleIndex;
                                    cachedBaryCoords[i * 3 + 0] = rescue.Barycentric.x;
                                    cachedBaryCoords[i * 3 + 1] = rescue.Barycentric.y;
                                    cachedBaryCoords[i * 3 + 2] = rescue.Barycentric.z;
                                    cachedSqrDist[i] = (double)rescue.Distance * rescue.Distance;
                                    localRefinedCount[i] = 2;
                                    Interlocked.Increment(ref penaltyRescuedCount);
                                }
                                // No candidate improved on original — keep as-is
                            });

                            // Aggregate stats
                            for (int i = 0; i < tgtWeldedCount; i++)
                            {
                                switch (localRefinedCount[i])
                                {
                                    case 1: refinedCount++; break;
                                    case 2: fallbackUsedCount++; break;
                                }
                            }

                            BaviLog.Detail($"[Shape Transfer] {unitName}: weight-aware refinement — " +
                                $"{refinedCount} refined (found compatible), " +
                                $"{fallbackUsedCount} used best candidate (incl. {penaltyRescuedCount} penalty-rescued), " +
                                $"avg candidates searched: {(needsRefineCount > 0 ? totalCandidatesSearched / (float)needsRefineCount : 0):F1}");
                            tWeightRefine = subTimer.ElapsedMilliseconds; subTimer.Restart();
                        }

                        // Phase 3: clean-source rescue for penalized vertices.
                        // When the final match has significant penalized bone weight
                        // (e.g. 30% Breast_R on a Chest-only vertex), find the nearest source
                        // triangle that has negligible penalized weight and use THAT instead.
                        // The displacement from a clean Chest source gives the correct chest-area
                        // response, not the breast deformation.  Force-anchor these vertices so
                        // the solver uses the clean displacement even though it's far away.
                        // Falls back to inpaint only if no clean source triangles exist.
                        if (penalizedBoneCount > 0)
                        {
                            if (weightInpaintMask == null)
                                weightInpaintMask = new bool[tgtWeldedCount];

                            float penInpaintThreshold = 1f / foreignPenalty;

                            // Identify vertices needing clean-source rescue
                            var needsCleanSource = new bool[tgtWeldedCount];
                            int cleanSourceNeeded = 0;

                            for (int i = 0; i < tgtWeldedCount; i++)
                            {
                                if (weightInpaintMask[i]) continue;

                                int tgtOrig = tgtWeldedToOrig[i][0];

                                // Skip vertices mostly weighted to unmatched target bones.
                                // These look "penalized" because the source has penalized
                                // bone weight and the target vertex has 0 on the mapped bone,
                                // but the real reason is the vertex uses entirely different
                                // (unmapped) bones — its geometric match is correct.
                                float tgtUnmatchedW = 0f;
                                for (int tb = 0; tb < tgtBoneCount; tb++)
                                {
                                    if (!isUnmappedTgtBone[tb]) continue;
                                    float w = tgtWeights.GetWeight(tgtOrig, tb);
                                    if (w > 0f) tgtUnmatchedW += w;
                                }
                                if (tgtUnmatchedW > 1f - simThreshold) continue;

                                int fi = cachedFaceIndices[i];
                                int va = srcWeldedTris[fi * 3 + 0];
                                int vb = srcWeldedTris[fi * 3 + 1];
                                int vc = srcWeldedTris[fi * 3 + 2];
                                float bu = (float)cachedBaryCoords[i * 3 + 0];
                                float bv = (float)cachedBaryCoords[i * 3 + 1];
                                float bw = (float)cachedBaryCoords[i * 3 + 2];

                                float penFW = 0f;
                                for (int sb = 0; sb < srcBoneCount; sb++)
                                {
                                    if (!isPenalizedSrcBone[sb]) continue;
                                    int origA = srcWeldedToOrig[va][0];
                                    int origB = srcWeldedToOrig[vb][0];
                                    int origC = srcWeldedToOrig[vc][0];
                                    float interp = bu * srcWeights.GetWeight(origA, sb)
                                                 + bv * srcWeights.GetWeight(origB, sb)
                                                 + bw * srcWeights.GetWeight(origC, sb);
                                    if (interp <= 0f) continue;

                                    int tb = boneMap.SourceToTarget[sb];
                                    if (tb < 0 || tgtWeights.GetWeight(tgtOrig, tb) <= 0f)
                                        penFW += interp;
                                }

                                if (penFW >= penInpaintThreshold)
                                {
                                    needsCleanSource[i] = true;
                                    cleanSourceNeeded++;
                                }
                            }

                            if (cleanSourceNeeded > 0)
                            {
                                // Pre-compute per source welded vertex: total penalized bone weight
                                var srcPenWeight = new float[srcWeldedCount];
                                for (int v = 0; v < srcWeldedCount; v++)
                                {
                                    int origV = srcWeldedToOrig[v][0];
                                    float pw = 0f;
                                    for (int sb = 0; sb < srcBoneCount; sb++)
                                    {
                                        if (!isPenalizedSrcBone[sb]) continue;
                                        pw += srcWeights.GetWeight(origV, sb);
                                    }
                                    srcPenWeight[v] = pw;
                                }

                                // Build BVH from triangles where ALL vertices have negligible
                                // penalized bone weight (conservative: half the inpaint threshold)
                                float cleanVertThreshold = penInpaintThreshold * 0.5f;
                                var cleanTriList = new System.Collections.Generic.List<int>();
                                var cleanToOrigTri = new System.Collections.Generic.List<int>();
                                int srcTriTotal = srcWeldedTris.Length / 3;
                                for (int t = 0; t < srcTriTotal; t++)
                                {
                                    int tva = srcWeldedTris[t * 3 + 0];
                                    int tvb = srcWeldedTris[t * 3 + 1];
                                    int tvc = srcWeldedTris[t * 3 + 2];
                                    if (srcPenWeight[tva] < cleanVertThreshold
                                     && srcPenWeight[tvb] < cleanVertThreshold
                                     && srcPenWeight[tvc] < cleanVertThreshold)
                                    {
                                        cleanTriList.Add(tva);
                                        cleanTriList.Add(tvb);
                                        cleanTriList.Add(tvc);
                                        cleanToOrigTri.Add(t);
                                    }
                                }

                                int cleanTriCount = cleanToOrigTri.Count;
                                BaviLog.Detail($"[Shape Transfer] {unitName}: clean-source BVH — " +
                                    $"{cleanTriCount}/{srcTriTotal} source triangles are clean " +
                                    $"(<{cleanVertThreshold:P0} penalized weight), " +
                                    $"{cleanSourceNeeded} vertices need rescue");

                                if (cleanTriCount > 0)
                                {
                                    var cleanSrcVerts = new Vector3[srcWeldedCount];
                                    for (int v = 0; v < srcWeldedCount; v++)
                                        cleanSrcVerts[v] = srcWeldedWorldPos[v];
                                    var cleanBvh = new BVHTree(cleanSrcVerts, cleanTriList.ToArray());
                                    var cleanToOrigArr = cleanToOrigTri.ToArray();

                                    forceAnchorMask = new bool[tgtWeldedCount];
                                    int cleanRescuedCount = 0;
                                    int cleanInpaintedCount = 0;

                                    Parallel.For(0, tgtWeldedCount, i =>
                                    {
                                        if (!needsCleanSource[i]) return;

                                        Vector3 tgtPos = tgtWeldedWorldPos[i];
                                        var hits = cleanBvh.FindKClosest(tgtPos, 1, float.MaxValue);

                                        if (hits.Count > 0 && hits[0].Valid)
                                        {
                                            var hit = hits[0];
                                            cachedFaceIndices[i] = cleanToOrigArr[hit.TriangleIndex];
                                            cachedBaryCoords[i * 3 + 0] = hit.Barycentric.x;
                                            cachedBaryCoords[i * 3 + 1] = hit.Barycentric.y;
                                            cachedBaryCoords[i * 3 + 2] = hit.Barycentric.z;
                                            cachedSqrDist[i] = (double)hit.Distance * hit.Distance;
                                            forceAnchorMask[i] = true;
                                            Interlocked.Increment(ref cleanRescuedCount);
                                        }
                                        else
                                        {
                                            weightInpaintMask[i] = true;
                                            Interlocked.Increment(ref cleanInpaintedCount);
                                        }
                                    });

                                    BaviLog.Detail($"[Shape Transfer] {unitName}: clean-source rescue — " +
                                        $"{cleanRescuedCount} rescued to clean source (force-anchored), " +
                                        $"{cleanInpaintedCount} no clean source found (inpainted)");
                                }
                                else
                                {
                                    // No clean triangles at all — inpaint everything
                                    int totalInpainted = 0;
                                    for (int i = 0; i < tgtWeldedCount; i++)
                                    {
                                        if (needsCleanSource[i])
                                        {
                                            weightInpaintMask[i] = true;
                                            totalInpainted++;
                                        }
                                    }
                                    BaviLog.Detail($"[Shape Transfer] {unitName}: no clean source triangles " +
                                        $"found — {totalInpainted} vertices marked for inpaint");
                                }
                            }
                        }
                    }
                    tCleanSrc = subTimer.ElapsedMilliseconds; subTimer.Restart();

                    // ── Compute per-vertex binary confidence weights (λ) ──
                    // λ_i = 1.0 if d_i ≤ anchorDist and not occluded, else 0.0
                    // The native solver auto-scales λ by trace(L²)/N so anchored vertices pin.
                    float anchorDist = request.AnchorDistance;
                    if (anchorDist <= 0f)
                    {
                        var sortedDist = new float[tgtWeldedCount];
                        for (int i = 0; i < tgtWeldedCount; i++)
                            sortedDist[i] = (float)Math.Sqrt(cachedSqrDist[i]);
                        Array.Sort(sortedDist);
                        int p75Index = Mathf.Clamp((int)(tgtWeldedCount * 0.75f), 0, tgtWeldedCount - 1);
                        float p75Dist = sortedDist[p75Index];
                        float mult = request.AnchorAutoMultiplier > 0f ? request.AnchorAutoMultiplier : 2f;
                        anchorDist = p75Dist > 0f ? p75Dist * mult : 0.03f;
                    }
                    double anchorDistSq = (double)anchorDist * anchorDist;

                    var cachedLambdas = new double[tgtWeldedCount];
                    byte[] originWelded = request.PreviewOnly ? new byte[tgtWeldedCount] : null;
                    {
                        // Optional: ray-cast visibility filtering
                        int[] occluded = null;
                        if (request.VisibilityFiltering)
                        {
                            // Reconstruct closest point positions from barycentric coords
                            var closestPts = new double[tgtWeldedCount * 3];
                            for (int i = 0; i < tgtWeldedCount; i++)
                            {
                                int fi = cachedFaceIndices[i];
                                double bu = cachedBaryCoords[i * 3 + 0];
                                double bv = cachedBaryCoords[i * 3 + 1];
                                double bw = cachedBaryCoords[i * 3 + 2];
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
                                BaviLog.Detail($"[Shape Transfer] {unitName}: visibility — " +
                                          $"{occCount}/{tgtWeldedCount} vertices occluded");
                            }
                            else
                            {
                                Debug.LogWarning($"[Shape Transfer] {unitName}: ray occlusion failed, skipping the occlusion check.");
                                occluded = null;
                            }
                        }

                        int anchoredCount = 0;
                        int weightInpaintCount = 0;
                        int forceAnchoredCount = 0;
                        for (int i = 0; i < tgtWeldedCount; i++)
                        {
                            if (occluded != null && occluded[i] != 0)
                            {
                                cachedLambdas[i] = 0.0; // occluded → free
                                if (originWelded != null) originWelded[i] = (byte)OffsetOrigin.FilledHidden;
                                continue;
                            }
                            if (forceAnchorMask != null && forceAnchorMask[i])
                            {
                                cachedLambdas[i] = 1.0; // clean-source rescued → pin
                                if (originWelded != null) originWelded[i] = (byte)OffsetOrigin.CopiedWeightAware;
                                forceAnchoredCount++;
                                anchoredCount++;
                                continue;
                            }
                            if (weightInpaintMask != null && weightInpaintMask[i])
                            {
                                cachedLambdas[i] = 0.0; // weight-inpaint → free
                                if (originWelded != null) originWelded[i] = (byte)OffsetOrigin.FilledWeightAware;
                                weightInpaintCount++;
                                continue;
                            }
                            bool anchored = cachedSqrDist[i] <= anchorDistSq;
                            cachedLambdas[i] = anchored ? 1.0 : 0.0;
                            if (originWelded != null) originWelded[i] = (byte)(anchored ? OffsetOrigin.Copied : OffsetOrigin.FilledTooFar);
                            if (anchored) anchoredCount++;
                        }

                        BaviLog.Detail($"[Shape Transfer] {unitName}: binary confidence — " +
                                  $"{anchoredCount}/{tgtWeldedCount} anchored" +
                                  (forceAnchoredCount > 0 ? $" (incl. {forceAnchoredCount} force-anchored)" : "") +
                                  $", {tgtWeldedCount - anchoredCount} free " +
                                  $"(anchor={anchorDist:F4}m)" +
                                  (weightInpaintCount > 0 ? $", {weightInpaintCount} weight-inpainted" : ""));
                    }
                    tConfidence = subTimer.ElapsedMilliseconds; subTimer.Restart();

                    // Compute target mesh Laplacian (cached: shared across shapes)
                    int[] tgtWeldedTrisArr = RemapTrianglesToWelded(targetTris, targetWeldMap);
                    int tgtWeldedTriCount = tgtWeldedTrisArr.Length / 3;

                    // ── Force-anchor disconnected islands with no anchored vertices ──
                    // The biharmonic Laplacian is block-diagonal per connected component.
                    // An all-λ=0 component yields L²x = 0 → zero displacement (dead geometry).
                    // Fix: detect such islands, force λ=1 so the solver works, then post-solve
                    // replace their displacement with IDW from nearby non-force-anchored vertices.
                    var forceAnchoredMask = new bool[tgtWeldedCount];
                    {
                        var isAnchored = new bool[tgtWeldedCount];
                        for (int i = 0; i < tgtWeldedCount; i++)
                            isAnchored[i] = cachedLambdas[i] > 0.0;

                        var islands = IslandDetection.DetectIslands(tgtWeldedTrisArr, tgtWeldedCount, isAnchored);

                        int forceAnchoredIslands = 0;
                        int forceAnchoredVerts = 0;
                        foreach (var island in islands)
                        {
                            if (island.MatchedCount == 0 && island.TotalCount > 0)
                            {
                                foreach (int vi in island.VertexIndices)
                                {
                                    cachedLambdas[vi] = 1.0;
                                    forceAnchoredMask[vi] = true;
                                }
                                forceAnchoredIslands++;
                                forceAnchoredVerts += island.TotalCount;
                            }
                        }

                        if (forceAnchoredIslands > 0)
                            BaviLog.Detail($"[Shape Transfer] {unitName}: force-anchored {forceAnchoredIslands} " +
                                      $"disconnected island(s) ({forceAnchoredVerts} vertices) — " +
                                      $"will IDW-interpolate from nearby solved vertices");
                    }
                    tIslands = subTimer.ElapsedMilliseconds; subTimer.Restart();
                    if (originWelded != null)
                    {
                        for (int i = 0; i < tgtWeldedCount; i++) if (forceAnchoredMask[i]) originWelded[i] = (byte)OffsetOrigin.NoAnchor;
                        batchOrigin = originWelded;
                        batchAnchor = anchorDist;
                        batchDistance = new float[tgtWeldedCount];
                        for (int i = 0; i < tgtWeldedCount; i++) batchDistance[i] = (float)Math.Sqrt(cachedSqrDist[i]);
                    }

                    // ── Precompute IDW weights for force-anchored vertices ──
                    // Positions don't change across shapes, so build spatial lookup once.
                    // Each force-anchored vertex gets K precomputed (neighborIndex, normalizedWeight) pairs.
                    (int idx, float weight)[][] precomputedIDW = null;
                    {
                        bool anyForceAnchored = false;
                        for (int i = 0; i < tgtWeldedCount; i++)
                            if (forceAnchoredMask[i]) { anyForceAnchored = true; break; }

                        if (anyForceAnchored)
                        {
                            precomputedIDW = new (int idx, float weight)[tgtWeldedCount][];
                            const int K = 8;

                            // Build list of non-force-anchored ("good") vertex indices
                            var goodIndices = new List<int>();
                            for (int i = 0; i < tgtWeldedCount; i++)
                                if (!forceAnchoredMask[i])
                                    goodIndices.Add(i);
                            if (goodIndices.Count == 0)
                            {
                                // No vertex is within the anchor distance (a Fixed anchor below the gap): nothing
                                // to interpolate from, so each vertex keeps its own match's displacement (2.1.0, a
                                // test: it was zeroed, and the shape was dropped as empty).
                                Debug.LogWarning($"[Shape Transfer] {unitName}: no vertex is within the anchor distance " +
                                                 $"({anchorDist * 1000f:0.#} mm); each vertex follows its own closest match. " +
                                                 "A larger anchor distance (or Auto) lets the solve keep the mesh smooth.");
                                precomputedIDW = null;
                                goto idwDone;
                            }

                            // Estimate cell size from bounding box (~15 cells per axis)
                            float idwCellSize;
                            {
                                Vector3 bmin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                                Vector3 bmax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                                for (int ci = 0; ci < goodIndices.Count; ci++)
                                {
                                    Vector3 p = tgtWeldedWorldPos[goodIndices[ci]];
                                    if (p.x < bmin.x) bmin.x = p.x; if (p.y < bmin.y) bmin.y = p.y; if (p.z < bmin.z) bmin.z = p.z;
                                    if (p.x > bmax.x) bmax.x = p.x; if (p.y > bmax.y) bmax.y = p.y; if (p.z > bmax.z) bmax.z = p.z;
                                }
                                Vector3 extent = bmax - bmin;
                                float maxExtent = Mathf.Max(extent.x, Mathf.Max(extent.y, extent.z));
                                idwCellSize = Mathf.Max(maxExtent / 15f, 1e-5f);
                            }

                            // Build spatial hash grid of good vertices
                            var idwGrid = new Dictionary<long, List<int>>(goodIndices.Count, new LongKeyComparer());
                            float cs = idwCellSize;
                            for (int ci = 0; ci < goodIndices.Count; ci++)
                            {
                                int gi = goodIndices[ci];
                                Vector3 p = tgtWeldedWorldPos[gi];
                                long key = ((long)(Mathf.FloorToInt(p.x / cs) & 0x1FFFFF))
                                         | ((long)(Mathf.FloorToInt(p.y / cs) & 0x1FFFFF) << 21)
                                         | ((long)(Mathf.FloorToInt(p.z / cs) & 0x1FFFFF) << 42);
                                if (!idwGrid.TryGetValue(key, out var list))
                                {
                                    list = new List<int>(8);
                                    idwGrid[key] = list;
                                }
                                list.Add(gi);
                            }

                            // Parallel KNN via expanding grid search for each force-anchored vertex
                            Parallel.For(0, tgtWeldedCount, i =>
                            {
                                if (!forceAnchoredMask[i]) return;

                                Vector3 pos = tgtWeldedWorldPos[i];
                                int bx = Mathf.FloorToInt(pos.x / cs);
                                int by = Mathf.FloorToInt(pos.y / cs);
                                int bz = Mathf.FloorToInt(pos.z / cs);

                                var nearest = new (int idx, float distSq)[K];
                                for (int j = 0; j < K; j++)
                                    nearest[j] = (-1, float.MaxValue);
                                int found = 0;

                                for (int r = 1; r <= 30; r++)
                                {
                                    for (int dx = -r; dx <= r; dx++)
                                    for (int dy = -r; dy <= r; dy++)
                                    for (int dz = -r; dz <= r; dz++)
                                    {
                                        if (Mathf.Abs(dx) < r && Mathf.Abs(dy) < r && Mathf.Abs(dz) < r)
                                            continue;

                                        long key = ((long)((bx + dx) & 0x1FFFFF))
                                                 | ((long)((by + dy) & 0x1FFFFF) << 21)
                                                 | ((long)((bz + dz) & 0x1FFFFF) << 42);
                                        if (!idwGrid.TryGetValue(key, out var cell)) continue;

                                        for (int ci2 = 0; ci2 < cell.Count; ci2++)
                                        {
                                            int gi = cell[ci2];
                                            float dSq = (tgtWeldedWorldPos[gi] - pos).sqrMagnitude;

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

                                // Convert to normalized weights (1/d²)
                                float totalWeight = 0f;
                                var pairs = new (int idx, float weight)[K];
                                for (int j = 0; j < K; j++)
                                {
                                    if (nearest[j].idx < 0) { pairs[j] = (-1, 0f); continue; }
                                    float w = (nearest[j].distSq > 1e-12f) ? 1f / nearest[j].distSq : 1e6f;
                                    pairs[j] = (nearest[j].idx, w);
                                    totalWeight += w;
                                }
                                if (totalWeight > 1e-12f)
                                    for (int j = 0; j < K; j++)
                                        if (pairs[j].idx >= 0)
                                            pairs[j].weight /= totalWeight;

                                precomputedIDW[i] = pairs;
                            });
                        }
                    }
                    idwDone:
                    tIdw = subTimer.ElapsedMilliseconds; subTimer.Restart();

                    // Create pre-factored soft biharmonic solver
                    IntPtr biharmonicSolver = IntPtr.Zero;
                    bool hasSolver = false;

                    if (tgtWeldedTriCount > 0)
                    {
                        if (NativeSolvers.ComputeMeshLaplacian(
                            tgtFlatVerts, tgtWeldedCount,
                            tgtWeldedTrisArr, tgtWeldedTriCount,
                            out var cachedL))
                        {
                            tLaplacian = subTimer.ElapsedMilliseconds; subTimer.Restart();
                            biharmonicSolver = NativeSolvers.CreateSoftBiharmonicSolver(cachedL, cachedLambdas);
                            tFactorize = subTimer.ElapsedMilliseconds; subTimer.Restart();
                            hasSolver = biharmonicSolver != IntPtr.Zero;
                        }
                        if (!hasSolver)
                            Debug.LogWarning($"[Shape Transfer] {unitName}: biharmonic solver failed. " +
                                             "Only directly-projected vertices will have displacement.");
                    }

                    long projMs = phaseTimer.ElapsedMilliseconds;
                    phaseTimer.Restart();

                    // Process each shape using surface projection.
                    // Switched from manual Thread pool to Parallel.For so the inner Parallel.For
                    // calls inside DisplacementSmoother share TPL's thread pool instead of
                    // oversubscribing the CPU. ProcessBlendShapeSurface is thread-safe.
                    int dop = Mathf.Min(cpuCount, batchCount);
                    if (dop <= 1)
                    {
                        for (int bIdx = 0; bIdx < batchCount; bIdx++)
                            ProcessBlendShapeSurface(bIdx, shapesToProcess,
                                srcWeldedWorldPos, srcWeldedTris, sourceWeldMap, srcWeldedCount,
                                tgtWeldedWorldPos, tgtWeldedTrisArr, targetWeldMap, tgtWeldedCount,
                                localVerts, targetTris, baseNormals,
                                sourceLocalToWorld, targetWorldToLocal, work, batchResults,
                                spatialSmoothRadius,
                                sourceLocalVerts, sourceTriangles,
                                cachedFaceIndices, cachedBaryCoords,
                                biharmonicSolver, hasSolver,
                                precomputedIDW,
                                smoothingCache);
                    }
                    else
                    {
                        Parallel.For(0, batchCount,
                            new ParallelOptions { MaxDegreeOfParallelism = dop },
                            bIdx =>
                            {
                                ProcessBlendShapeSurface(bIdx, shapesToProcess,
                                    srcWeldedWorldPos, srcWeldedTris, sourceWeldMap, srcWeldedCount,
                                    tgtWeldedWorldPos, tgtWeldedTrisArr, targetWeldMap, tgtWeldedCount,
                                    localVerts, targetTris, baseNormals,
                                    sourceLocalToWorld, targetWorldToLocal, work, batchResults,
                                    spatialSmoothRadius,
                                    sourceLocalVerts, sourceTriangles,
                                    cachedFaceIndices, cachedBaryCoords,
                                    biharmonicSolver, hasSolver,
                                    precomputedIDW,
                                    smoothingCache);
                            });
                    }

                    // Free solver
                    if (hasSolver)
                        NativeSolvers.FreeSoftBiharmonicSolver(biharmonicSolver);

                    long surfProcMs = phaseTimer.ElapsedMilliseconds;
                    phaseTimer.Restart();

                    BaviLog.Detail($"[Shape Transfer] {unitName} surface projection timing: " +
                              $"proj+laplacian={projMs}ms, process({batchCount} shapes)={surfProcMs}ms");
                    BaviLog.Detail($"[Shape Transfer] {unitName} SP setup breakdown: " +
                              $"flatten={tFlatten}ms, project={tProject}ms, " +
                              $"weightMatch={tWeightMatch}ms, weightRefine={tWeightRefine}ms, " +
                              $"cleanSrc={tCleanSrc}ms, confidence={tConfidence}ms, " +
                              $"islands={tIslands}ms, idw={tIdw}ms, " +
                              $"laplacian={tLaplacian}ms, factorize={tFactorize}ms");
                    processMs = projMs + surfProcMs;
                    goto collectResults;
                }

                heatSolverFallback:
                methodUsed = "PointCloudHeat";
                // ── Heat Solver pipeline (original) ──
                {
                    // Build a pre-factorized PointCloudHeatSolver once per target.
                    // ExtendScalars then back-substitutes per shape, eliminating the
                    // tufted-cover + Laplacian factorization cost on every shape.
                    PointCloudHeat.Solver heatSolver = null;
                    try
                    {
                        heatSolver = new PointCloudHeat.Solver(
                            mergedPositions, request.NNeighbors, request.TCoef);
                        if (!heatSolver.IsValid)
                        {
                            Debug.LogWarning($"[Shape Transfer] {unitName}: PointCloudHeatSolver " +
                                             "factorization failed; falling back to per-shape rebuild.");
                            heatSolver.Dispose();
                            heatSolver = null;
                        }
                    }
                    catch (System.Exception e)
                    {
                        Debug.LogWarning($"[Shape Transfer] {unitName}: PointCloudHeatSolver " +
                                         $"creation threw '{e.Message}'; falling back to per-shape rebuild.");
                        heatSolver = null;
                    }

                    try
                    {
                        int dop = Mathf.Min(cpuCount, batchCount);

                        // PointCloudHeatSolver.ExtendScalars touches geometry-central state
                        // shared across calls — keep heat-path serial when reusing the handle.
                        bool serial = heatSolver != null || dop <= 1;

                        if (serial)
                        {
                            for (int bIdx = 0; bIdx < batchCount; bIdx++)
                                ProcessBlendShape(bIdx, shapesToProcess, mergedPositions,
                                    sourceWeldMap, srcWeldedCount, targetWeldMap,
                                    localVerts, targetTris, baseNormals,
                                    sourceLocalToWorld, targetWorldToLocal, work, batchResults,
                                    srcWeldedWorldPos, tgtWeldedWorldPos,
                                    spatialSmoothRadius, sourceLocalVerts, sourceTriangles,
                                    smoothingCache, heatSolver);
                        }
                        else
                        {
                            Parallel.For(0, batchCount,
                                new ParallelOptions { MaxDegreeOfParallelism = dop },
                                bIdx =>
                                {
                                    ProcessBlendShape(bIdx, shapesToProcess, mergedPositions,
                                        sourceWeldMap, srcWeldedCount, targetWeldMap,
                                        localVerts, targetTris, baseNormals,
                                        sourceLocalToWorld, targetWorldToLocal, work, batchResults,
                                        srcWeldedWorldPos, tgtWeldedWorldPos,
                                        spatialSmoothRadius, sourceLocalVerts, sourceTriangles,
                                        smoothingCache, null);
                                });
                        }
                    }
                    finally
                    {
                        heatSolver?.Dispose();
                    }
                }

                processMs = phaseTimer.ElapsedMilliseconds;
                phaseTimer.Restart();

                collectResults:
                // The stop signal ends the work early; the clock catches a limit passed in a step that does not read it.
                if (request.TargetCancellation.IsCancellationRequested
                    || (timeLimit > 0f && targetClock.Elapsed.TotalSeconds > timeLimit))
                {
                    string why = only != null
                        ? $"'{unitName}' took longer than {timeLimit:0} s, the time limit for one mesh: " +
                          "skipped, nothing was written for it. The other meshes go on. Its geometry may be broken (stray " +
                          "far vertices, thousands of vertices in one place), or the mesh is very large."
                        : $"The outfit '{unitName}' (as one mesh) took longer than {timeLimit:0} s, the time limit for its {members.Count} meshes: " +
                          "skipped, nothing was written for them. The other meshes go on. Their geometry may be broken (stray " +
                          "far vertices, thousands of vertices in one place), or the meshes are very large.";
                    result.AddFailure(why);
                    Debug.LogError("[Shape Transfer] " + why);
                    log.Summary($"target {unitName}: status=failed; time limit {timeLimit:0} s");
                    continue;
                }
                int previousFailureCount = result.Failures.Count;
                var shapesOfBatch = CollectShapeResults(batchResults, unitName, result);
                if (result.Failures.Count > previousFailureCount)
                {
                    for (int i = previousFailureCount; i < result.Failures.Count; i++)
                        Debug.LogError("[Shape Transfer] " + result.Failures[i]);
                    log.Summary($"target {unitName}: status=failed; no output written; method={methodUsed}");
                    continue;
                }
                foreach (var r in batchResults)
                    if (!r.valid)
                        BaviLog.Detail($"[Shape Transfer] Stripping {r.name} → {unitName}: below threshold");
                if (outfit != null)
                    foreach (var (_, _, disps, _, _) in shapesOfBatch) outfit.SyncSeams(disps);

                long batchMs = phaseTimer.ElapsedMilliseconds;
                for (int memberIndex = 0; memberIndex < members.Count; memberIndex++)
                {
                    PreparedTarget member = members[memberIndex];
                    TargetInfo target = member.Target;
                    Mesh baseMesh = member.BaseMesh;
                    Mesh startMesh = member.StartMesh;
                    float[] resolvedMask = member.ResolvedMask;
                    bool maskSpecRequested = member.MaskSpecRequested;
                    List<string> keptNames = member.KeptNames;
                    int skippedExisting = member.SkippedExisting;
                    int memberRequested = batchCount;
                    var blendShapesToWrite = only != null
                        ? shapesOfBatch
                        : outfit.ShapesFor(memberIndex, shapesOfBatch, member.Existing, request, out memberRequested);
                    // A mesh with a shape of the inverted shape's own name (capitals ignored) follows the body with it, and was
                    // measured with it on: the inverted shape would take it back twice. Not written there (the proposal's
                    // question 4, the owner's yes), and the run log names it.
                    if (request.InvertedFrom != null && blendShapesToWrite.Count > 0)
                    {
                        var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        for (int i = 0; i < baseMesh.blendShapeCount; i++) own.Add(baseMesh.GetBlendShapeName(i));
                        var leftOut = new List<string>();
                        blendShapesToWrite = blendShapesToWrite.FindAll(s =>
                        {
                            if (!request.InvertedFrom.TryGetValue(s.Item1, out string origin) || !own.Contains(origin)) return true;
                            leftOut.Add(s.Item1);
                            return false;
                        });
                        if (leftOut.Count > 0)
                        {
                            Debug.Log($"[Shape Transfer] {target.Name}: not written, as the mesh has the shape it inverts: {string.Join(", ", leftOut)}.");
                            log.Summary($"target {target.Name}: not written (its own shape of that name): {string.Join(", ", leftOut)}");
                        }
                    }
                    int memberVertices = only != null ? localVerts.Length : outfit.Parts[memberIndex].Count;
                    if (outfit != null && request.PreviewOnly && blendShapesToWrite.Count == 0 && keptNames.Count > 0 && memberRequested == 0)
                    {
                        // This mesh keeps every asked shape (Override Off): as a mesh on its own, it is kept as it is.
                        var keptPreview = new TargetPreview { Renderer = target.Renderer, BaseMesh = baseMesh, StartMesh = startMesh, Kept = true };
                        keptPreview.KeptShapes.AddRange(keptNames);
                        result.Previews.Add(keptPreview);
                        continue;
                    }
                    if (outfit != null && !request.PreviewOnly && memberRequested == 0)
                    {
                        Debug.LogWarning($"[Shape Transfer] {target.Name}: 0 shapes to process " +
                                         $"({skippedExisting} skipped as existing on '{baseMesh.name}'). " +
                                         "Enable 'Override Blendshapes' to replace existing shapes, or revert " +
                                         "the mesh to its original import first.");
                        continue;
                    }

                    // ── Transfer mask: attenuate per-vertex deltas by mask weight ──
                    // Painted region (mask=1) → full transferred delta; unpainted
                    // (mask=0) → zero displacement (the original geometry kept); Invert
                    // swaps them (TransferMaskResolver, 2.1.0: painted = written, as the
                    // Mask row says; the opposite until then). Soft mask values produce
                    // a linear blend, a smooth boundary between kept and transferred.
                    // Apply transfer mask attenuation. resolvedMask was computed at
                    // the top of the target loop; null means the user didn't request
                    // a mask, or it was missing without SkipTargetsMissingMask (in
                    // which case we transfer unmasked).
                    if (resolvedMask != null && blendShapesToWrite.Count > 0)
                    {
                        float[] mask = resolvedMask;

                        // Diagnostic: count what the mask is doing across the mesh.
                        // Helps catch silent failures (all-1 mask = no preserve, all-0 = full preserve).
                        int preservedCount = 0;
                        int blendedCount = 0;
                        int fullCount = 0;
                        for (int v = 0; v < mask.Length; v++)
                        {
                            float t = mask[v];
                            if (t <= 0f) preservedCount++;
                            else if (t < 1f) blendedCount++;
                            else fullCount++;
                        }
                        BaviLog.Detail($"[Shape Transfer] {target.Name}: applying mask '{request.MaskSpec.MaskName}'" +
                                  (request.MaskSpec.Invert ? " (inverted)" : "") +
                                  $" — {preservedCount}/{mask.Length} kept, " +
                                  $"{blendedCount} soft-blend, {fullCount} full transfer " +
                                  $"× {blendShapesToWrite.Count} shape(s).");

                        try
                        {
                            ApplyMask(blendShapesToWrite, mask);
                        }
                        catch (InvalidOperationException e)
                        {
                            result.AddFailure($"{target.Name}: {e.Message}");
                            Debug.LogError("[Shape Transfer] " + target.Name + ": " + e.Message);
                            log.Summary($"target {target.Name}: status=failed; no output written; mask length mismatch");
                            continue;
                        }
                    }
                    else if (request.MaskSpec != null
                        && !string.IsNullOrEmpty(request.MaskSpec.MaskName)
                        && blendShapesToWrite.Count > 0)
                    {
                        Warn(result, request, $"{target.Name}: mask '{request.MaskSpec.MaskName}' not applied (no vertex groups for " +
                                              "this mesh, or another vertex count): transferred unmasked.");
                    }

                    // ── Run log: the numbers that describe this target's result (diff-friendly) ──
                    {
                        string maskState = resolvedMask != null
                            ? request.MaskSpec.MaskName + (request.MaskSpec.Invert ? " (inverted)" : "")
                            : maskSpecRequested ? request.MaskSpec.MaskName + " (not applied)" : "none";
                        log.Summary("");
                        log.Summary($"target {target.Name}: verticesSplit={memberVertices} verticesWelded={tgtWeldedCount} " +
                                    $"shapesRequested={memberRequested} written={blendShapesToWrite.Count} " +
                                    $"stripped={memberRequested - blendShapesToWrite.Count} skippedExisting={skippedExisting} " +
                                    $"method={methodUsed} mask={maskState}" + (outfit != null ? $" outfit={unitName}" : ""));
                        var shapeRows = new List<string[]>();
                        foreach (var (shapeName, shapeWeight, shapeDeltas, _, _) in blendShapesToWrite)
                        {
                            DeltaStatistics stats = DeltaStatistics.Of(shapeDeltas);
                            shapeRows.Add(new[] { shapeName, RunLog.Format(shapeWeight), stats.Moved.ToString(),
                                                  stats.MaxText, stats.MeanText, stats.RmsText, stats.CentroidText });
                        }
                        log.SummaryTable(new[] { "shape", "weight", "moved", "max", "mean", "rms", "netDirection" }, shapeRows);
                    }

                    if (request.PreviewOnly)
                    {
                        // The preview: the shapes as they would be written (positions, normals, tangents), kept in memory, with
                        // what Correct penetration moved (masked as the offsets are) and the shapes kept as they are.
                        var preview = new TargetPreview { Renderer = target.Renderer, BaseMesh = baseMesh, StartMesh = startMesh };
                        foreach (var (shapeName, shapeWeight, shapeDeltas, shapeNormals, shapeTangents) in blendShapesToWrite)
                        {
                            Vector3[] correction = request.PreviewCorrections != null && request.PreviewCorrections.TryGetValue(shapeName, out Vector3[] c) ? c : null;
                            if (outfit != null) correction = outfit.ToPart(correction, memberIndex);
                            if (correction != null && resolvedMask != null && resolvedMask.Length == correction.Length)
                                for (int v = 0; v < correction.Length; v++) if (resolvedMask[v] < 1f) correction[v] *= resolvedMask[v];
                            float[][] smoothing = request.PreviewSmoothing != null && request.PreviewSmoothing.TryGetValue(shapeName, out float[][] sm) ? sm : null;
                            if (smoothing != null)
                            {
                                var own = new float[smoothing.Length][];
                                for (int k = 0; k < smoothing.Length; k++)
                                {
                                    own[k] = SliceFor(smoothing[k], outfit, memberIndex);
                                    if (own[k] != null && resolvedMask != null && resolvedMask.Length == own[k].Length)
                                        for (int v = 0; v < own[k].Length; v++) if (resolvedMask[v] < 1f) own[k][v] *= resolvedMask[v];
                                }
                                smoothing = own;
                            }
                            preview.Shapes.Add(new PreviewShape
                            {
                                Name = shapeName, Weight = shapeWeight, Deltas = shapeDeltas, Normals = shapeNormals, Tangents = shapeTangents,
                                Correction = correction, Smoothing = smoothing,
                            });
                        }
                        // How each vertex got its offset and its distance to the source (2.1.0, the viewer's views), split per mesh.
                        preview.Origin = SplitFor(batchOrigin, targetWeldMap, outfit, memberIndex);
                        preview.Distance = SplitFor(batchDistance, targetWeldMap, outfit, memberIndex);
                        preview.AnchorDistance = batchAnchor;
                        if (preview.Origin != null && resolvedMask != null && resolvedMask.Length == preview.Origin.Length)
                            for (int v = 0; v < resolvedMask.Length; v++) if (resolvedMask[v] <= 0f) preview.Origin[v] = (byte)OffsetOrigin.KeptMask;
                        preview.KeptShapes.AddRange(keptNames);
                        result.Previews.Add(preview);
                    }
                    else if (blendShapesToWrite.Count > 0)
                    {
                        if (request.IsBuildMode)
                        {
                            Mesh newMesh = BlendShapeWriter.WriteBlendShapesInMemory(
                                baseMesh, blendShapesToWrite, request.OverrideExisting);
                            ShapeWeightsByName.SetMesh(target.Renderer, newMesh);   // weights by name, as in the window (2.1.0)

                            result.Results.Add(new TargetTransferResult
                            {
                                Renderer = target.Renderer,
                                OriginalMesh = baseMesh,
                                GeneratedMesh = newMesh,
                                ShapesWritten = blendShapesToWrite.Count
                            });
                        }
                        else
                        {
                            var mapping = BlendShapeWriter.WriteBlendShapes(
                                target.Renderer, blendShapesToWrite, request.OverrideExisting,
                                request.OutputFolder, baseMesh, request.OverwriteGeneratedAssets,
                                usedOutputPaths,
                                deferSave: true, carriedWeights: request.CarriedWeightsOf(target.Renderer));

                            if (mapping == null)
                            {
                                // The writer refused or failed (it said why in the Console); nothing
                                // was overwritten and the renderer was left as it was.
                                result.AddFailure($"{target.Name}: the output could not be written. See the Console.");
                                log.Summary($"target {target.Name}: status=failed; write refused");
                                continue;
                            }

                            result.AssetMappings.Add(mapping);

                            result.Results.Add(new TargetTransferResult
                            {
                                Renderer = target.Renderer,
                                OriginalMesh = mapping.OriginalMesh,
                                GeneratedMesh = mapping.GeneratedMesh,
                                AssetPath = mapping.GeneratedAssetPath,
                                ShapesWritten = blendShapesToWrite.Count
                            });
                        }
                    }

                    long writeMs = phaseTimer.ElapsedMilliseconds - batchMs;
                    BaviLog.Detail($"[Shape Transfer] {target.Name} timing: merge={mergeMs}ms, " +
                              $"process({batchCount} shapes)={processMs}ms, write={writeMs}ms");
                    log.Timing(target.Name + " merge", mergeMs);
                    log.Timing(target.Name + " process", processMs);
                    log.Timing(target.Name + " write", writeMs);
                    batchMs = phaseTimer.ElapsedMilliseconds;
                }
            }

            targetLimit?.Dispose();
            request.TargetCancellation = default;
            if (stoppedAt >= 0)
            {
                int left = 0;
                for (int b = stoppedAt; b < batches.Count; b++) left += batches[b].Targets.Count;
                string why = request.PreviewOnly
                    ? $"Stopped (Cancel): {left} {(left == 1 ? "mesh is" : "meshes are")} shown without a result."
                    : $"Stopped (Cancel): {left} {(left == 1 ? "mesh was" : "meshes were")} not transferred; the meshes before were.";
                result.AddFailure(why);
                result.Cancelled = true;
                if (!request.PreviewOnly) Debug.LogWarning("[Shape Transfer] " + why);
                log.Summary("stopped by the user: " + left + " targets left");
            }

            // Single SaveAssets after the entire batch — individual WriteBlendShapes calls
            // pass deferSave:true so we avoid one main-thread save per target.
            if (!request.IsBuildMode && result.AssetMappings.Count > 0)
                AssetDatabase.SaveAssets();

            result.ElapsedMs = totalTimer.ElapsedMilliseconds;
            log.Metric("meshesWritten", result.Results.Count);
            if (!request.PreviewOnly)
                Debug.Log($"[Shape Transfer] Transfer {(result.Success ? "complete" : "finished with errors")}. {result.Results.Count} mesh(es) written. " +
                      $"Total: {result.ElapsedMs}ms | Bavi-Geometry {BaviGeometryVersion.Package}.{log.ConsoleReference}");

            return result;
        }

        /// <summary>
        /// The meshes a component group writes (the build, Apply All Groups Now; the inspector lists the same through
        /// GroupTargets). The legacy modes (Auto=0, Manual=1, Regex=2, AutoAndManual=3) fall into two branches:
        ///
        /// | Target mode | Meshes |
        /// |---|---|
        /// | All | Every skinned mesh under the avatar except the source, EditorOnly ones and the group's excluded meshes (2.0.112) |
        /// | Anything else | The name pattern's matches (none when it is empty), then each mesh added by hand the build accepts |
        /// </summary>
        public static List<TargetInfo> ResolveGroupTargets(TransferGroup group, GameObject avatarRoot)
        {
            if (group == null || avatarRoot == null) return new List<TargetInfo>();
            if (group.targetMode == TargetMode.All)
            {
                List<TargetInfo> all = TargetDiscovery.DiscoverTargets(avatarRoot, group.sourceRenderer, skipEditorOnly: true);
                if (group.excludedTargets != null && group.excludedTargets.Length > 0)
                {
                    var excluded = new HashSet<SkinnedMeshRenderer>();
                    foreach (SkinnedMeshRenderer r in group.excludedTargets) if (r != null) excluded.Add(r);
                    all.RemoveAll(t => excluded.Contains(t.Renderer));
                }
                return all;
            }

            // Only auto-discover when a regex pattern is provided; blank regex = manual targets only.
            List<TargetInfo> targets = string.IsNullOrEmpty(group.targetRegex)
                ? new List<TargetInfo>()
                : TargetDiscovery.DiscoverTargets(avatarRoot, group.sourceRenderer, skipEditorOnly: true, regexFilter: group.targetRegex);

            // Merge manual targets that weren't already discovered
            if (group.manualTargets == null || group.manualTargets.Length == 0) return targets;
            var existing = new HashSet<SkinnedMeshRenderer>();
            foreach (var t in targets) existing.Add(t.Renderer);
            foreach (var renderer in group.manualTargets)
            {
                if (renderer == null) continue;
                if (renderer == group.sourceRenderer) continue;
                if (renderer.sharedMesh == null) continue;
                if (renderer.sharedMesh.vertexCount == 0) continue;
                if (renderer.gameObject.CompareTag("EditorOnly")) continue;
                // Only a mesh under this avatar, as the inspector counts it (2.1.0, a test: a mesh added by hand from
                // another avatar or the project was written, Apply onto another avatar and the upload onto a scene object).
                if (EditorUtility.IsPersistent(renderer) || !renderer.transform.IsChildOf(avatarRoot.transform))
                {
                    Debug.LogWarning($"[Shape Transfer] '{renderer.name}' is not under '{avatarRoot.name}': not written (group '{group.groupName}').");
                    continue;
                }
                if (!existing.Add(renderer)) continue;

                targets.Add(new TargetInfo
                {
                    Renderer = renderer,
                    Mesh = renderer.sharedMesh,
                    Name = renderer.gameObject.name,
                    VertexCount = renderer.sharedMesh.vertexCount,
                    BlendShapeCount = renderer.sharedMesh.blendShapeCount,
                    IsEnabled = true
                });
            }
            return targets;
        }

        public static TransferRequest BuildRequestFromGroup(
            TransferGroup group,
            ShapeTransferComponent component,
            GameObject avatarRoot,
            bool isBuildMode)
        {
            if (group.sourceRenderer == null || group.sourceRenderer.sharedMesh == null)
                return null;

            // Ensure source mesh is readable before extracting blendshape data
            Mesh sourceMesh = group.sourceRenderer.sharedMesh;
            if (!sourceMesh.isReadable)
            {
                if (!MeshReadWrite.TryEnable(sourceMesh))
                {
                    Debug.LogWarning($"[Shape Transfer] Source mesh '{sourceMesh.name}' is not readable. " +
                        "Enable Read/Write in the model import settings.");
                    return null;
                }
                sourceMesh = group.sourceRenderer.sharedMesh;
            }

            var sourceBlendShapes = MeshDataExtractor.ExtractBlendShapes(sourceMesh);
            if (sourceBlendShapes == null || sourceBlendShapes.Length == 0)
                return null;

            var selectedIndices = new List<int>();
            Dictionary<string, float> shapeMultipliers = null;

            if (group.blendShapes == null || group.blendShapes.Length == 0)
            {
                // No blendshapes selected — skip this group entirely.
                // Users must explicitly select which blendshapes to transfer.
                Debug.Log($"[Shape Transfer] Skipping group '{group.groupName}': no blendshapes selected.");
                return null;
            }

            var entryMap = new Dictionary<string, float>();
            foreach (var entry in group.blendShapes)
            {
                if (!string.IsNullOrEmpty(entry.name))
                    entryMap[entry.name] = entry.multiplier;
            }

            bool hasNonDefault = false;
            for (int i = 0; i < sourceBlendShapes.Length; i++)
            {
                if (entryMap.TryGetValue(sourceBlendShapes[i].Name, out float mult))
                {
                    selectedIndices.Add(i);
                    if (!Mathf.Approximately(mult, 1f))
                        hasNonDefault = true;
                }
            }

            if (hasNonDefault)
            {
                shapeMultipliers = new Dictionary<string, float>();
                foreach (var entry in group.blendShapes)
                {
                    if (!string.IsNullOrEmpty(entry.name) && !Mathf.Approximately(entry.multiplier, 1f))
                        shapeMultipliers[entry.name] = entry.multiplier;
                }
            }

            if (selectedIndices.Count == 0) return null;

            List<TargetInfo> targets = ResolveGroupTargets(group, avatarRoot);
            if (targets.Count == 0) return null;
            // 2.1.0, eleventh round: Active shapes from the scene or the lists, and the source's rows on the targets by name.
            // An inverted entry is not "transferred": from the scene it keeps its weight there (Transfer Inverted, version 9).
            var invertedNames = new List<string>();
            foreach (BlendShapeEntry e in group.blendShapes)
            {
                if (e == null || string.IsNullOrEmpty(e.name)) continue;
                if (e.inverted) invertedNames.Add(e.name);
            }
            // At upload, from the scene as recorded when the upload was asked for, before Modular Avatar set every outfit's Shape
            // Changers on the copy (ActiveShapesRecord, 2.1.0): the outfits this group writes worn, the others not, as in the editor.
            List<BlendShapeActivation> listedSource = HeldShapes.FromGroup(group);
            List<TargetShapeActivation> listedTargets = HeldShapes.TargetsFromGroup(group);
            bool fromScene = group.activeFromScene;
            if (isBuildMode && fromScene && ActiveShapesRecord.Valid(group.sceneRecord))
            {
                ActiveShapesRecord.Rows(group, out listedSource, out listedTargets);
                fromScene = false;
            }
            ActiveShapes.Effective(group.sourceRenderer, targets.ConvertAll(t => t.Renderer), listedSource,
                listedTargets, fromScene,
                out List<BlendShapeActivation> activeSource, out List<TargetShapeActivation> activeTargets, group.shrinkByShape, group.shrinkByName);

            var request = new TransferRequest
            {
                ShrinkByName = !group.activeFromScene || group.shrinkByName,
                SourceRenderer = group.sourceRenderer,
                Targets = targets,
                SourceBlendShapes = sourceBlendShapes,
                SelectedShapeIndices = selectedIndices,
                ShapeMultipliers = shapeMultipliers,
                SourceShapesHeld = activeSource.Count > 0 ? activeSource : null,
                TargetShapesActive = activeTargets.Count > 0 ? activeTargets : null,
                InvertedShapes = invertedNames.Count > 0 ? invertedNames : null,

                IsBuildMode = isBuildMode,
                OverwriteGeneratedAssets = component.overwriteGeneratedAssets,
                OutputFolder = string.IsNullOrEmpty(component.outputFolder) ? null : component.outputFolder,

                // The group's own mask; null = no mask. (Until 2.0.90 the inspector's Apply Now could
                // put an editor-only "shared" mask here; it was never saved and the build never read it.)
                MaskSpec = group.overrideMask
                    ? new TransferMaskSpec
                    {
                        MaskName = group.maskName,
                        Invert = group.maskInvert,
                        SkipTargetsMissingMask = group.maskSkipMissing,
                    }
                    : null
            };

            // Every processing knob (method, transform mode, anchor, smoothing, penetration,
            // weight-aware matching, output filtering, override-existing) flows through the single
            // shared mapper, with per-group overrides resolved against the component's shared
            // defaults. This is the same mapper the window uses, so the build path cannot drift.
            ShapeTransferSettings.FromComponentGroup(component, group).ApplyTo(request);
            return request;
        }

        /// <summary>
        /// Every enabled group's request, all built now (one-off reads: a test, a probe). The upload and Apply All Groups Now
        /// do not use it: they build each group's request at its turn (<see cref="RequestAtItsTurn"/>), after the groups
        /// before it have written, so a chain of groups works (2.1.0, page 47, M-1).
        /// </summary>
        public static List<TransferRequest> BuildAllRequestsFromComponent(
            ShapeTransferComponent component,
            GameObject avatarRoot,
            bool isBuildMode)
        {
            // An older component's data is brought up to date first (2.0.98): at upload on the build's copy, in the editor with Undo.
            ShapeTransferUpgrade.Apply(component, recordUndo: !isBuildMode);
            var requests = new List<TransferRequest>();
            if (component.groups == null) return requests;

            foreach (var group in component.groups)
            {
                if (group == null || !group.enabled) continue;
                var request = BuildRequestFromGroup(group, component, avatarRoot, isBuildMode);
                if (request != null) requests.Add(request);
            }

            return requests;
        }

        /// <summary>
        /// A group's request, built at its turn: after the groups before it have written, so a shape an earlier group put on this
        /// group's source is there (2.1.0, page 47, M-1: until then every request was built before any group ran, and a chain
        /// of groups lost the second group's shapes without a word). The group still runs as one request with its own
        /// settings, shapes and Outfit as one mesh (the owner). What it leaves out is said in <paramref name="notes"/> (M-2):
        ///
        /// | Case | Note | Runs |
        /// |---|---|---|
        /// | Some ticked shapes are not on the source now | "'Group': Ghost is not on Body, so it is not transferred." | The others |
        /// | None of them is | "'Group' did not run: none of its ticked shapes (Ghost) is on Body." | No |
        /// | No source, no ticked shape, no target mesh | "'Group' did not run: …" | No |
        ///
        /// Returns null when the group does not run (switched off: no note).
        /// </summary>
        internal static TransferRequest RequestAtItsTurn(TransferGroup group, int index, ShapeTransferComponent component, GameObject avatarRoot,
            bool isBuildMode, List<string> notes)
        {
            if (group == null || !group.enabled) return null;
            string name = GroupLabel(group, index);
            SkinnedMeshRenderer source = group.sourceRenderer;
            if (source == null || source.sharedMesh == null)
            {
                notes?.Add($"'{name}' did not run: it has no source mesh.");
                return null;
            }
            List<string> ticked = TickedNames(group);
            if (ticked.Count == 0)
            {
                notes?.Add($"'{name}' did not run: no shapes are ticked.");
                return null;
            }
            List<string> missing = TickedNotOn(group, source.sharedMesh);
            if (missing.Count == ticked.Count)
            {
                notes?.Add($"'{name}' did not run: none of its ticked shapes ({And(missing)}) is on {source.name}.");
                return null;
            }
            if (missing.Count > 0)
                notes?.Add($"'{name}': {And(missing)} {(missing.Count == 1 ? "is" : "are")} not on {source.name}, so " +
                           $"{(missing.Count == 1 ? "it is" : "they are")} not transferred.");
            TransferRequest request = BuildRequestFromGroup(group, component, avatarRoot, isBuildMode);
            if (request == null) notes?.Add($"'{name}' did not run: it has no target mesh.");
            return request;
        }

        /// <summary>The group's name, or "Group 3" when it has none.</summary>
        internal static string GroupLabel(TransferGroup group, int index) =>
            string.IsNullOrEmpty(group?.groupName) ? $"Group {index + 1}" : group.groupName;

        /// <summary>The group's ticked shape names, in order, once each.</summary>
        internal static List<string> TickedNames(TransferGroup group)
        {
            var names = new List<string>();
            if (group?.blendShapes == null) return names;
            foreach (BlendShapeEntry e in group.blendShapes)
                if (e != null && !string.IsNullOrEmpty(e.name) && !names.Contains(e.name)) names.Add(e.name);
            return names;
        }

        /// <summary>The group's ticked names that <paramref name="source"/> does not have.</summary>
        internal static List<string> TickedNotOn(TransferGroup group, Mesh source)
        {
            var on = new HashSet<string>();
            if (source != null) for (int i = 0; i < source.blendShapeCount; i++) on.Add(source.GetBlendShapeName(i));
            return TickedNames(group).FindAll(n => !on.Contains(n));
        }

        /// <summary>"A", "A and B", "A, B and C".</summary>
        internal static string And(List<string> names) =>
            names.Count <= 1 ? (names.Count == 1 ? names[0] : string.Empty)
                : string.Join(", ", names.GetRange(0, names.Count - 1)) + " and " + names[names.Count - 1];

        // ── Internal Processing ──

        // Collect on the main thread after all workers finish. A failed shape prevents
        // writing this target; earlier successful targets retain their revert mappings.
        /// <summary>What Correct penetration moved each split vertex (after minus before, welded), scaled as the offsets are.</summary>
        static Vector3[] CorrectionOf(Vector3[] afterWelded, Vector3[] beforeWelded, WeldMap weld, int vertCount, float scale)
        {
            var correction = new Vector3[vertCount];
            for (int v = 0; v < vertCount; v++)
            {
                int w = weld.OriginalToWelded[v];
                correction[v] = (afterWelded[w] - beforeWelded[w]) * scale;
            }
            return correction;
        }

        internal static List<(string, float, Vector3[], Vector3[], Vector3[])> CollectShapeResults(
            (string name, float weight, Vector3[] disps, Vector3[] normals, Vector3[] tangents, bool valid, string error)[] batch,
            string targetName, TransferResult result)
        {
            var shapes = new List<(string, float, Vector3[], Vector3[], Vector3[])>();
            bool targetFailed = false;
            foreach (var shape in batch)
            {
                if (shape.error != null || (!shape.valid && shape.name == null))
                {
                    result.AddFailure($"Target '{targetName}', shape '{shape.name ?? "unknown"}': " +
                        (shape.error ?? "Processing did not produce a result."));
                    targetFailed = true;
                }
                else if (shape.valid)
                    shapes.Add((shape.name, shape.weight, shape.disps, shape.normals, shape.tangents));
                // A named, invalid result without an error is an intentionally empty shape.
            }
            if (targetFailed) shapes.Clear();
            return shapes;
        }

        /// <summary>
        /// The largest offset of a shape, squared, in metres (2.1.0). Strip Empty compared the target's mesh-space offsets
        /// with its threshold in metres, so a mesh stored in other units kept or dropped shapes by its units, not by how
        /// far they move it.
        /// </summary>
        internal static float LargestOffsetMetresSq(Vector3[] offsets, Matrix4x4 targetWorldToLocal)
        {
            Matrix4x4 toWorld = targetWorldToLocal.inverse;
            float maxSqr = 0f;
            for (int i = 0; i < offsets.Length; i++)
            {
                float s = toWorld.MultiplyVector(offsets[i]).sqrMagnitude;
                if (s > maxSqr) maxSqr = s;
            }
            return maxSqr;
        }

        private static void ProcessBlendShape(
            int bIdx,
            List<(int shapeIdx, string name, BlendShapeData data)> shapes,
            Vector3[] mergedPositions,
            WeldMap sourceWeldMap,
            int srcWeldedCount,
            WeldMap targetWeldMap,
            Vector3[] localVerts,
            int[] targetTris,
            Vector3[] baseNormals,
            Matrix4x4 sourceLocalToWorld,
            Matrix4x4 targetWorldToLocal,
            TransferRequest request,
            (string name, float weight, Vector3[] disps, Vector3[] normals, Vector3[] tangents, bool valid, string error)[] results,
            Vector3[] srcWeldedWorldPos,
            Vector3[] tgtWeldedWorldPos,
            float spatialSmoothRadius,
            Vector3[] sourceLocalVerts,
            int[] sourceTriangles,
            TargetSmoothingCache smoothingCache,
            PointCloudHeat.Solver heatSolver = null)
        {
            if (request.TargetCancellation.IsCancellationRequested) return;
            var (shapeIdx, shapeName, shapeData) = shapes[bIdx];
            int vertCount = localVerts.Length;
            int totalMerged = mergedPositions.Length;
            int tgtWeldedCount = targetWeldMap.WeldedCount;

            // Weld source deltas (average over split verts) and transform to world space
            var srcWeldedDelta = new Vector3[srcWeldedCount];
            var srcWeldedCounts = new int[srcWeldedCount];
            for (int v = 0; v < shapeData.DeltaVertices.Length; v++)
            {
                int wi = sourceWeldMap.OriginalToWelded[v];
                srcWeldedDelta[wi] += sourceLocalToWorld.MultiplyVector(shapeData.DeltaVertices[v]);
                srcWeldedCounts[wi]++;
            }
            for (int wi = 0; wi < srcWeldedCount; wi++)
                if (srcWeldedCounts[wi] > 1)
                    srcWeldedDelta[wi] /= srcWeldedCounts[wi];

            // Build source constraint data (row-major, 3 channels: x, y, z)
            var srcIndices = new int[srcWeldedCount];
            var srcValues = new double[srcWeldedCount * 3];
            for (int i = 0; i < srcWeldedCount; i++)
            {
                srcIndices[i] = i;
                srcValues[i * 3 + 0] = srcWeldedDelta[i].x;
                srcValues[i * 3 + 1] = srcWeldedDelta[i].y;
                srcValues[i * 3 + 2] = srcWeldedDelta[i].z;
            }

            // Heat solve over merged source+target point cloud
            double[] heatResult;
            try
            {
                if (heatSolver != null && heatSolver.IsValid)
                {
                    heatResult = heatSolver.ExtendScalars(srcIndices, srcValues, 3);
                }
                else
                {
                    heatResult = PointCloudHeat.ExtendScalars(
                        mergedPositions, srcIndices, srcValues, 3,
                        request.NNeighbors, request.TCoef);
                }
            }
            catch (System.Exception e)
            {
                results[bIdx].error = $"Heat solver failed ({e.GetType().Name}): {e.Message}";
                results[bIdx].valid = false;
                results[bIdx].name = shapeName;
                return;
            }

            if (heatResult == null || heatResult.Length != totalMerged * 3)
            {
                results[bIdx].error = $"Heat solver returned {(heatResult == null ? "null" : heatResult.Length.ToString())} values; expected {totalMerged * 3}.";
                results[bIdx].valid = false;
                results[bIdx].name = shapeName;
                return;
            }

            // Extract target welded portion (column-major: [ch * nPoints + pointIdx])
            // Keep in world space for NaN sanitization and source clamping
            int tgtOffset = srcWeldedCount;
            var tgtWeldedDisp = new Vector3[tgtWeldedCount];
            for (int i = 0; i < tgtWeldedCount; i++)
            {
                int mi = tgtOffset + i;
                tgtWeldedDisp[i] = new Vector3(
                    (float)heatResult[0 * totalMerged + mi],
                    (float)heatResult[1 * totalMerged + mi],
                    (float)heatResult[2 * totalMerged + mi]);
            }

            // Sanitize NaN/Inf values from heat solver (degenerate geometry can cause these)
            int nanCount = 0;
            for (int i = 0; i < tgtWeldedCount; i++)
            {
                Vector3 d = tgtWeldedDisp[i];
                if (float.IsNaN(d.x) || float.IsNaN(d.y) || float.IsNaN(d.z) ||
                    float.IsInfinity(d.x) || float.IsInfinity(d.y) || float.IsInfinity(d.z))
                {
                    tgtWeldedDisp[i] = Vector3.zero;
                    nanCount++;
                }
            }
            if (nanCount > 0)
                Debug.LogWarning($"[Shape Transfer] '{shapeName}': sanitized {nanCount}/{tgtWeldedCount} NaN/Inf vertices");

            // Source delta clamp — limit target displacement to a multiple of nearest source's
            // displacement magnitude. Both arrays are in world space here.
            // A preview records what each smoothing step moves (2.1.0, the viewer's View ▸ Smoothing change); a write never does.
            SmoothingSteps steps = request.PreviewSmoothing != null ? new SmoothingSteps(tgtWeldedDisp) : null;
            Matrix4x4 stepsToWorld = steps != null ? targetWorldToLocal.inverse : Matrix4x4.identity;
            if (request.SourceClampFactor > 0f)
                DisplacementSmoother.ClampToNearestSource(
                    tgtWeldedDisp, tgtWeldedWorldPos, srcWeldedWorldPos,
                    srcWeldedDelta, request.SourceClampFactor,
                    smoothingCache?.NearestSrcIdx);
            steps?.Mark(SmoothingSteps.Limits, tgtWeldedDisp, Matrix4x4.identity);

            // Transform to target local space for smoothing and output
            for (int i = 0; i < tgtWeldedCount; i++)
                tgtWeldedDisp[i] = targetWorldToLocal.MultiplyVector(tgtWeldedDisp[i]);

            // ── Optional post-transfer smoothing (welded space, before scatter) ──

            // 1. Spatial (volumetric) smoothing — averages displacements across nearby
            //    vertices in 3D space regardless of mesh connectivity, so all layers of
            //    geometry at a given location are smoothed uniformly.
            if (request.SmoothIterations > 0 && spatialSmoothRadius > 0f)
                DisplacementSmoother.SpatialSmooth(
                    tgtWeldedDisp, tgtWeldedWorldPos,
                    spatialSmoothRadius, request.SmoothStrength, request.SmoothIterations, request.TargetCancellation);
            if (request.SmoothIterations > 0 && spatialSmoothRadius > 0f) steps?.Mark(SmoothingSteps.Spatial, tgtWeldedDisp, stepsToWorld);

            // 2. Distance-weighted spatial smoothing (more smoothing farther from source)
            if (request.DistanceSmoothEnabled && request.DistanceSmoothRadius > 0f && spatialSmoothRadius > 0f)
                DisplacementSmoother.SpatialSmoothByDistance(
                    tgtWeldedDisp, tgtWeldedWorldPos, srcWeldedWorldPos,
                    spatialSmoothRadius, request.DistanceSmoothRadius, request.DistanceSmoothFalloff,
                    request.DistanceSmoothIterations,
                    nearestSrcDistSq: smoothingCache?.NearestSrcSurfaceDistSq ?? smoothingCache?.NearestSrcDistSq, cancel: request.TargetCancellation,
                    sourceDistStart: request.DistanceSmoothStart);
            if (request.DistanceSmoothEnabled && request.DistanceSmoothRadius > 0f && spatialSmoothRadius > 0f) steps?.Mark(SmoothingSteps.Far, tgtWeldedDisp, stepsToWorld);

            // 3. Distance-to-source attenuation (uses world-space positions)
            if (request.DistanceAttenuationRadius > 0f)
                DisplacementSmoother.AttenuateBySourceDistance(
                    tgtWeldedDisp, tgtWeldedWorldPos, srcWeldedWorldPos,
                    request.DistanceAttenuationRadius, request.DistanceAttenuationFalloff,
                    smoothingCache?.NearestSrcDistSq);
            if (request.DistanceAttenuationRadius > 0f) steps?.Mark(SmoothingSteps.Limits, tgtWeldedDisp, stepsToWorld);

            // 4. Center-axis smoothing: the body's centre plane, wherever the avatar stands (2.1.0)
            if (request.CenterSmoothFalloff > 0f)
                DisplacementSmoother.AttenuateByCenterAxis(
                    tgtWeldedDisp, tgtWeldedWorldPos, request.CenterSmoothAxis, request.CenterSmoothFalloff,
                    sourceLocalToWorld, targetWorldToLocal);
            if (request.CenterSmoothFalloff > 0f) steps?.Mark(SmoothingSteps.Limits, tgtWeldedDisp, stepsToWorld);
            if (steps != null)
                request.PreviewSmoothing[shapeName] = steps.ToSplit(targetWeldMap, vertCount,
                    request.DisplacementScale * (request.ShapeMultipliers != null && request.ShapeMultipliers.TryGetValue(shapeName, out float stepsMult) ? stepsMult : 1f));

            // 5. Penetration correction — push vertices that clip into the displaced source surface
            // A preview keeps what the correction moves (the viewer's Colour ▸ Correction): the offsets before it.
            Vector3[] uncorrected = request.PreviewCorrections != null && request.CorrectPenetration ? (Vector3[])tgtWeldedDisp.Clone() : null;
            if (request.CorrectPenetration && sourceLocalVerts != null && sourceTriangles != null)
                DisplacementSmoother.CorrectPenetration(
                    tgtWeldedDisp, smoothingCache?.TargetRealPos ?? tgtWeldedWorldPos,
                    sourceLocalVerts, sourceTriangles,
                    shapeData.DeltaVertices,
                    sourceLocalToWorld, targetWorldToLocal,
                    request.PenetrationClearance,
                    spatialSmoothRadius,
                    request.PenetrationMode,
                    smoothingCache,
                    pushPlaces: tgtWeldedWorldPos);

            // Scatter welded results to all target vertices
            var fullDisp = new Vector3[vertCount];
            for (int v = 0; v < vertCount; v++)
                fullDisp[v] = tgtWeldedDisp[targetWeldMap.OriginalToWelded[v]];

            // Displacement scale (global)
            DisplacementSmoother.ApplyDisplacementScale(fullDisp, request.DisplacementScale);

            // Per-shape multiplier
            if (request.ShapeMultipliers != null && request.ShapeMultipliers.TryGetValue(shapeName, out float shapeMult))
            {
                if (!Mathf.Approximately(shapeMult, 1f))
                    DisplacementSmoother.ApplyDisplacementScale(fullDisp, shapeMult);
            }
            if (uncorrected != null)
                request.PreviewCorrections[shapeName] = CorrectionOf(tgtWeldedDisp, uncorrected, targetWeldMap, vertCount,
                    request.DisplacementScale * (request.ShapeMultipliers != null && request.ShapeMultipliers.TryGetValue(shapeName, out float correctionMult) ? correctionMult : 1f));

            // Empty threshold check
            if (request.StripEmptyShapes)
            {
                if (LargestOffsetMetresSq(fullDisp, targetWorldToLocal) < request.EmptyThreshold * request.EmptyThreshold)
                {
                    results[bIdx].valid = false;
                    results[bIdx].name = shapeName;
                    return;
                }
            }

            // Delta normals (only compute if requested; default is zero for legacy blendshape normals)
            Vector3[] deltaNormals;
            if (request.RecalculateNormals)
            {
                var displaced = new Vector3[vertCount];
                for (int i = 0; i < vertCount; i++)
                    displaced[i] = localVerts[i] + fullDisp[i];
                Vector3[] dispNormals = ComputeVertexNormals(displaced, targetTris);
                deltaNormals = new Vector3[vertCount];
                for (int i = 0; i < vertCount; i++)
                    deltaNormals[i] = dispNormals[i] - baseNormals[i];
            }
            else
            {
                deltaNormals = new Vector3[vertCount];
            }

            results[bIdx] = (shapeName, shapeData.Weight, fullDisp, deltaNormals, new Vector3[vertCount], true, null);
        }

        /// <summary>
        /// Compute per-vertex normals using angle-weighted face contributions.
        /// Angle-weighting avoids over-weighting large triangles and naturally preserves
        /// sharp edges encoded via Unity's vertex splitting at hard edges.
        /// </summary>
        static int[] NoBones(int n)
        {
            var bones = new int[n];
            for (int i = 0; i < n; i++) bones[i] = -1;
            return bones;
        }

        internal static Vector3[] ComputeVertexNormals(Vector3[] verts, int[] tris)
        {
            var normals = new Vector3[verts.Length];
            int triCount = tris.Length / 3;

            for (int t = 0; t < triCount; t++)
            {
                int i0 = tris[t * 3];
                int i1 = tris[t * 3 + 1];
                int i2 = tris[t * 3 + 2];

                Vector3 e01 = verts[i1] - verts[i0];
                Vector3 e02 = verts[i2] - verts[i0];
                Vector3 e12 = verts[i2] - verts[i1];

                Vector3 cross = Vector3.Cross(e01, e02);
                float areaSq = cross.sqrMagnitude;
                if (areaSq < 1e-12f) continue;

                float crossMag = Mathf.Sqrt(areaSq);
                Vector3 fn = cross / crossMag;

                // Angle at each vertex: atan2(|cross|, dot) — robust, no per-edge normalize needed.
                // |Cross(edge_a, edge_b)| is identical for all three vertex pairs (= 2 * triangle area).
                float a0 = Mathf.Atan2(crossMag, Vector3.Dot(e01, e02));
                float a1 = Mathf.Atan2(crossMag, Vector3.Dot(-e01, e12));
                float a2 = Mathf.Max(0f, Mathf.PI - a0 - a1);

                normals[i0] += fn * a0;
                normals[i1] += fn * a1;
                normals[i2] += fn * a2;
            }

            for (int i = 0; i < normals.Length; i++)
            {
                float mag = normals[i].magnitude;
                normals[i] = mag > 1e-8f ? normals[i] / mag : Vector3.up;
            }

            return normals;
        }

        /// <summary>
        /// Compute the average edge length of a triangle mesh.
        /// Used to derive a meaningful spatial smoothing radius from mesh resolution.
        /// </summary>
        /// <summary>The vertices that are not numbers (NaN or infinite).</summary>
        internal static int CountNonFinite(Vector3[] verts)
        {
            int bad = 0;
            if (verts == null) return 0;
            foreach (Vector3 v in verts)
                if (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z)
                    || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z)) bad++;
            return bad;
        }

        /// <summary>
        /// The spatial smoothing's radius: 3 × the average edge length, as before 2.0.97 for any ordinary mesh. A mesh whose
        /// average is carried by a few stray long edges (more than 8 × the median edge) takes 3 × the median instead and
        /// says so: with the average, the radius covered most of the mesh, every vertex was compared with nearly every
        /// other for every shape, and an upload stalled for minutes. Edges that are not numbers are left out.
        /// </summary>
        internal static float SmoothingRadius(Vector3[] verts, int[] tris, string meshName)
        {
            int triCount = tris.Length / 3;
            if (triCount == 0) return 0.03f;
            var lengths = new float[triCount * 3];
            int count = 0;
            double sum = 0;
            for (int t = 0; t < triCount; t++)
            {
                Vector3 v0 = verts[tris[t * 3]], v1 = verts[tris[t * 3 + 1]], v2 = verts[tris[t * 3 + 2]];
                foreach (float l in new[] { (v1 - v0).magnitude, (v2 - v1).magnitude, (v2 - v0).magnitude })
                {
                    if (float.IsNaN(l) || float.IsInfinity(l)) continue;
                    lengths[count++] = l;
                    sum += l;
                }
            }
            if (count == 0) return 0.03f;
            float mean = (float)(sum / count);
            System.Array.Sort(lengths, 0, count);
            float median = lengths[count / 2];
            if (median > 0f && mean > 8f * median)
            {
                Debug.LogWarning($"[Shape Transfer] '{meshName}': a few very long edges carry its average edge length " +
                                 $"({mean * 1000f:0.#} mm, the median is {median * 1000f:0.##} mm); the smoothing measures with the median, " +
                                 "so it neither stalls nor blurs the whole mesh. Check the mesh for stray far vertices.");
                return median * 3f;
            }
            return mean * 3f;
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

        /// <summary>
        /// Log diagnostic statistics about the point cloud and mesh topology.
        /// Helps identify degenerate geometry that may cause NaN or erratic results.
        /// </summary>
        internal static void LogPointCloudDiagnostics(
            string targetName,
            Vector3[] mergedPositions,
            int srcWeldedCount,
            int tgtWeldedCount,
            int[] targetTris,
            Vector3[] localVerts,
            WeldMap targetWeldMap)
        {
            float coincidentThreshold = 1e-6f;
            float coincidentThresholdSq = coincidentThreshold * coincidentThreshold;

            // Check for coincident points in target welded positions
            int coincidentPairs = 0;
            int tgtOffset = srcWeldedCount;
            for (int i = 0; i < tgtWeldedCount; i++)
            {
                for (int j = i + 1; j < tgtWeldedCount; j++)
                {
                    float dx = mergedPositions[tgtOffset + i].x - mergedPositions[tgtOffset + j].x;
                    float dy = mergedPositions[tgtOffset + i].y - mergedPositions[tgtOffset + j].y;
                    float dz = mergedPositions[tgtOffset + i].z - mergedPositions[tgtOffset + j].z;
                    if (dx * dx + dy * dy + dz * dz < coincidentThresholdSq)
                        coincidentPairs++;
                }
                // Early exit for large meshes — only scan first 2000 welded verts
                if (i >= 2000) break;
            }

            // Degenerate triangles — scale-invariant aspect ratio check:
            // ratio = (2*area)^2 / longestEdge^4.  Equilateral ≈ 0.75, sliver → 0.
            int degenerateTriCount = 0;
            float degenerateRatioThreshold = 1e-6f;
            int triCount = targetTris.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                Vector3 v0 = localVerts[targetTris[t * 3]];
                Vector3 v1 = localVerts[targetTris[t * 3 + 1]];
                Vector3 v2 = localVerts[targetTris[t * 3 + 2]];
                Vector3 e0 = v1 - v0, e1 = v2 - v0, e2 = v2 - v1;
                float maxEdgeSq = Mathf.Max(e0.sqrMagnitude, Mathf.Max(e1.sqrMagnitude, e2.sqrMagnitude));
                if (maxEdgeSq < 1e-20f) { degenerateTriCount++; continue; } // zero-size triangle
                Vector3 cross = Vector3.Cross(e0, e1);
                float ratio = cross.sqrMagnitude / (maxEdgeSq * maxEdgeSq);
                if (ratio < degenerateRatioThreshold)
                    degenerateTriCount++;
            }

            // Isolated welded vertices (no mesh connectivity)
            int isolatedCount = 0;
            var connected = new bool[targetWeldMap.WeldedCount];
            for (int i = 0; i < targetTris.Length; i++)
                connected[targetWeldMap.OriginalToWelded[targetTris[i]]] = true;
            for (int i = 0; i < connected.Length; i++)
                if (!connected[i]) isolatedCount++;

            // Source-target distance statistics
            float minDist = float.MaxValue;
            float maxDist = 0f;
            double sumDist = 0;
            for (int i = 0; i < tgtWeldedCount; i++)
            {
                float bestSq = float.MaxValue;
                Vector3 tp = mergedPositions[tgtOffset + i];
                for (int j = 0; j < srcWeldedCount; j++)
                {
                    float dx = tp.x - mergedPositions[j].x;
                    float dy = tp.y - mergedPositions[j].y;
                    float dz = tp.z - mergedPositions[j].z;
                    float sq = dx * dx + dy * dy + dz * dz;
                    if (sq < bestSq) bestSq = sq;
                }
                float dist = Mathf.Sqrt(bestSq);
                if (dist < minDist) minDist = dist;
                if (dist > maxDist) maxDist = dist;
                sumDist += dist;
                // Cap brute-force scan for large meshes
                if (i >= 5000 && tgtWeldedCount > 5000) break;
            }
            int sampledCount = Mathf.Min(tgtWeldedCount, 5001);
            float avgDist = (float)(sumDist / sampledCount);

            bool hasIssues = coincidentPairs > 0 || degenerateTriCount > 0 || isolatedCount > 0;
            string issueTag = hasIssues ? " ⚠ ISSUES DETECTED" : "";
            BaviLog.Detail($"[Shape Transfer] Diagnostics for '{targetName}':{issueTag}\n" +
                      $"  Welded: {srcWeldedCount} src + {tgtWeldedCount} tgt = {srcWeldedCount + tgtWeldedCount} merged\n" +
                      $"  Triangles: {triCount} ({degenerateTriCount} degenerate)\n" +
                      $"  Coincident target pairs: {coincidentPairs}" +
                        (tgtWeldedCount > 2000 ? " (sampled first 2000)" : "") + "\n" +
                      $"  Isolated welded verts: {isolatedCount}\n" +
                      $"  Src→Tgt distance: min={minDist:F4}, avg={avgDist:F4}, max={maxDist:F4}");

            if (degenerateTriCount > 0)
                BaviLog.Detail($"[Shape Transfer] '{targetName}' has {degenerateTriCount} degenerate triangles — may cause NaN in heat solver.");
            if (coincidentPairs > 0)
                BaviLog.Detail($"[Shape Transfer] '{targetName}' has {coincidentPairs} coincident vertex pairs — may cause singular tufted Laplacian.");
            if (isolatedCount > 0)
                BaviLog.Detail($"[Shape Transfer] '{targetName}' has {isolatedCount} isolated welded vertices (not in any triangle).");
        }

        /// <summary>
        /// Remap original triangles through a weld map to produce welded triangle indices.
        /// Degenerate triangles (where two or more welded indices are the same) are skipped.
        /// </summary>
        private static int[] RemapTrianglesToWelded(int[] originalTris, WeldMap weldMap)
        {
            var weldedTris = new List<int>();
            for (int i = 0; i < originalTris.Length; i += 3)
            {
                int a = weldMap.OriginalToWelded[originalTris[i]];
                int b = weldMap.OriginalToWelded[originalTris[i + 1]];
                int c = weldMap.OriginalToWelded[originalTris[i + 2]];
                if (a == b || b == c || a == c) continue; // degenerate after welding
                weldedTris.Add(a);
                weldedTris.Add(b);
                weldedTris.Add(c);
            }
            return weldedTris.ToArray();
        }

        /// <summary>
        /// Surface projection pipeline: project target vertices onto source mesh surface
        /// via AABB tree, interpolate displacement with barycentric coordinates, then
        /// soft biharmonic solve with per-vertex confidence to extrapolate smooth displacement.
        /// Falls back to old harmonic inpaint if biharmonic solver isn't available.
        /// </summary>
        private static void ProcessBlendShapeSurface(
            int bIdx,
            List<(int shapeIdx, string name, BlendShapeData data)> shapes,
            // Source geometry (welded, world space)
            Vector3[] srcWeldedWorldPos,
            int[] srcWeldedTris,
            WeldMap sourceWeldMap,
            int srcWeldedCount,
            // Target geometry (welded, world space)
            Vector3[] tgtWeldedWorldPos,
            int[] tgtWeldedTris,
            WeldMap targetWeldMap,
            int tgtWeldedCount,
            // Target local geometry
            Vector3[] localVerts,
            int[] targetTris,
            Vector3[] baseNormals,
            // Transforms
            Matrix4x4 sourceLocalToWorld,
            Matrix4x4 targetWorldToLocal,
            // Request
            TransferRequest request,
            // Results
            (string name, float weight, Vector3[] disps, Vector3[] normals, Vector3[] tangents, bool valid, string error)[] results,
            // Post-processing
            float spatialSmoothRadius,
            Vector3[] sourceLocalVerts,
            int[] sourceTriangles,
            // Cached projection results (shared across shapes for same target)
            int[] cachedFaceIndices,
            double[] cachedBaryCoords,
            // Soft biharmonic solver
            IntPtr biharmonicSolver,
            bool hasBiharmonicSolver,
            // Precomputed IDW weights for force-anchored islands (null if none)
            (int idx, float weight)[][] precomputedIDW,
            // Per-target nearest-source / rest-pose penetration cache
            TargetSmoothingCache smoothingCache)
        {
            if (request.TargetCancellation.IsCancellationRequested) return;
            var (shapeIdx, shapeName, shapeData) = shapes[bIdx];
            int vertCount = localVerts.Length;

            // Weld source deltas and transform to world space
            var srcWeldedDelta = new Vector3[srcWeldedCount];
            var srcWeldedCounts = new int[srcWeldedCount];
            for (int v = 0; v < shapeData.DeltaVertices.Length; v++)
            {
                int wi = sourceWeldMap.OriginalToWelded[v];
                srcWeldedDelta[wi] += sourceLocalToWorld.MultiplyVector(shapeData.DeltaVertices[v]);
                srcWeldedCounts[wi]++;
            }
            for (int wi = 0; wi < srcWeldedCount; wi++)
                if (srcWeldedCounts[wi] > 1)
                    srcWeldedDelta[wi] /= srcWeldedCounts[wi];

            // Stage 1: Interpolate displacement at ALL target vertices via barycentric coords
            // Every vertex gets a projected displacement — confidence weighting handles falloff.
            var tgtWeldedDisp = new Vector3[tgtWeldedCount];
            var projX = new double[tgtWeldedCount];
            var projY = new double[tgtWeldedCount];
            var projZ = new double[tgtWeldedCount];

            for (int i = 0; i < tgtWeldedCount; i++)
            {
                int fi = cachedFaceIndices[i];
                double u = cachedBaryCoords[i * 3 + 0];
                double v0 = cachedBaryCoords[i * 3 + 1];
                double w = cachedBaryCoords[i * 3 + 2];

                int va = srcWeldedTris[fi * 3 + 0];
                int vb = srcWeldedTris[fi * 3 + 1];
                int vc = srcWeldedTris[fi * 3 + 2];

                Vector3 da = srcWeldedDelta[va];
                Vector3 db = srcWeldedDelta[vb];
                Vector3 dc = srcWeldedDelta[vc];

                projX[i] = u * da.x + v0 * db.x + w * dc.x;
                projY[i] = u * da.y + v0 * db.y + w * dc.y;
                projZ[i] = u * da.z + v0 * db.z + w * dc.z;

                tgtWeldedDisp[i] = new Vector3((float)projX[i], (float)projY[i], (float)projZ[i]);
            }

            // Stage 2: Soft biharmonic solve — (L² + Λ)x = Λp
            // Produces C1-smooth displacements: close vertices track their projection,
            // distant vertices get smoothly extrapolated by biharmonic energy.
            if (hasBiharmonicSolver)
            {
                if (NativeSolvers.SolveSoftBiharmonic(
                    biharmonicSolver, projX, projY, projZ,
                    tgtWeldedCount,
                    out Vector3[] solvedDisp))
                {
                    for (int i = 0; i < tgtWeldedCount; i++)
                        tgtWeldedDisp[i] = solvedDisp[i];
                }
                else
                {
                    Debug.LogWarning($"[Shape Transfer] Soft biharmonic solve failed for '{shapeName}', " +
                                     $"using raw projected displacements.");
                }
            }

            // ── IDW fixup for force-anchored islands ──
            // Apply precomputed IDW weights to replace force-anchored displacements
            // with interpolated values from nearby non-force-anchored (correctly solved) vertices.
            if (precomputedIDW != null)
            {
                for (int i = 0; i < tgtWeldedCount; i++)
                {
                    var weights = precomputedIDW[i];
                    if (weights == null) continue;

                    Vector3 interpolated = Vector3.zero;
                    bool any = false;
                    for (int j = 0; j < weights.Length; j++)
                    {
                        if (weights[j].idx < 0) continue;
                        interpolated += weights[j].weight * tgtWeldedDisp[weights[j].idx];
                        any = true;
                    }
                    if (any) tgtWeldedDisp[i] = interpolated;   // none in reach: its own match's displacement, not zero (2.1.0)
                }
            }

            // Sanitize NaN/Inf
            int nanCount = 0;
            for (int i = 0; i < tgtWeldedCount; i++)
            {
                Vector3 d = tgtWeldedDisp[i];
                if (float.IsNaN(d.x) || float.IsNaN(d.y) || float.IsNaN(d.z) ||
                    float.IsInfinity(d.x) || float.IsInfinity(d.y) || float.IsInfinity(d.z))
                {
                    tgtWeldedDisp[i] = Vector3.zero;
                    nanCount++;
                }
            }
            if (nanCount > 0)
                Debug.LogWarning($"[Shape Transfer] '{shapeName}': sanitized {nanCount}/{tgtWeldedCount} NaN/Inf vertices");

            // Source delta clamp
            // A preview records what each smoothing step moves (2.1.0, the viewer's View ▸ Smoothing change); a write never does.
            SmoothingSteps steps = request.PreviewSmoothing != null ? new SmoothingSteps(tgtWeldedDisp) : null;
            Matrix4x4 stepsToWorld = steps != null ? targetWorldToLocal.inverse : Matrix4x4.identity;
            if (request.SourceClampFactor > 0f)
                DisplacementSmoother.ClampToNearestSource(
                    tgtWeldedDisp, tgtWeldedWorldPos, srcWeldedWorldPos,
                    srcWeldedDelta, request.SourceClampFactor,
                    smoothingCache?.NearestSrcIdx);
            steps?.Mark(SmoothingSteps.Limits, tgtWeldedDisp, Matrix4x4.identity);

            // Transform to target local space
            for (int i = 0; i < tgtWeldedCount; i++)
                tgtWeldedDisp[i] = targetWorldToLocal.MultiplyVector(tgtWeldedDisp[i]);

            // Post-transfer smoothing (same as heat solver pipeline)
            if (request.SmoothIterations > 0 && spatialSmoothRadius > 0f)
                DisplacementSmoother.SpatialSmooth(
                    tgtWeldedDisp, tgtWeldedWorldPos,
                    spatialSmoothRadius, request.SmoothStrength, request.SmoothIterations, request.TargetCancellation);
            if (request.SmoothIterations > 0 && spatialSmoothRadius > 0f) steps?.Mark(SmoothingSteps.Spatial, tgtWeldedDisp, stepsToWorld);

            if (request.DistanceSmoothEnabled && request.DistanceSmoothRadius > 0f && spatialSmoothRadius > 0f)
                DisplacementSmoother.SpatialSmoothByDistance(
                    tgtWeldedDisp, tgtWeldedWorldPos, srcWeldedWorldPos,
                    spatialSmoothRadius, request.DistanceSmoothRadius, request.DistanceSmoothFalloff,
                    request.DistanceSmoothIterations,
                    nearestSrcDistSq: smoothingCache?.NearestSrcSurfaceDistSq ?? smoothingCache?.NearestSrcDistSq, cancel: request.TargetCancellation,
                    sourceDistStart: request.DistanceSmoothStart);
            if (request.DistanceSmoothEnabled && request.DistanceSmoothRadius > 0f && spatialSmoothRadius > 0f) steps?.Mark(SmoothingSteps.Far, tgtWeldedDisp, stepsToWorld);

            if (request.DistanceAttenuationRadius > 0f)
                DisplacementSmoother.AttenuateBySourceDistance(
                    tgtWeldedDisp, tgtWeldedWorldPos, srcWeldedWorldPos,
                    request.DistanceAttenuationRadius, request.DistanceAttenuationFalloff,
                    smoothingCache?.NearestSrcDistSq);
            if (request.DistanceAttenuationRadius > 0f) steps?.Mark(SmoothingSteps.Limits, tgtWeldedDisp, stepsToWorld);

            if (request.CenterSmoothFalloff > 0f)
                DisplacementSmoother.AttenuateByCenterAxis(
                    tgtWeldedDisp, tgtWeldedWorldPos, request.CenterSmoothAxis, request.CenterSmoothFalloff,
                    sourceLocalToWorld, targetWorldToLocal);
            if (request.CenterSmoothFalloff > 0f) steps?.Mark(SmoothingSteps.Limits, tgtWeldedDisp, stepsToWorld);
            if (steps != null)
                request.PreviewSmoothing[shapeName] = steps.ToSplit(targetWeldMap, vertCount,
                    request.DisplacementScale * (request.ShapeMultipliers != null && request.ShapeMultipliers.TryGetValue(shapeName, out float stepsMult) ? stepsMult : 1f));

            // A preview keeps what the correction moves (the viewer's Colour ▸ Correction): the offsets before it.
            Vector3[] uncorrected = request.PreviewCorrections != null && request.CorrectPenetration ? (Vector3[])tgtWeldedDisp.Clone() : null;
            if (request.CorrectPenetration && sourceLocalVerts != null && sourceTriangles != null)
                DisplacementSmoother.CorrectPenetration(
                    tgtWeldedDisp, smoothingCache?.TargetRealPos ?? tgtWeldedWorldPos,
                    sourceLocalVerts, sourceTriangles,
                    shapeData.DeltaVertices,
                    sourceLocalToWorld, targetWorldToLocal,
                    request.PenetrationClearance,
                    spatialSmoothRadius,
                    request.PenetrationMode,
                    smoothingCache,
                    pushPlaces: tgtWeldedWorldPos);

            // Scatter welded → full
            var fullDisp = new Vector3[vertCount];
            for (int v = 0; v < vertCount; v++)
                fullDisp[v] = tgtWeldedDisp[targetWeldMap.OriginalToWelded[v]];

            DisplacementSmoother.ApplyDisplacementScale(fullDisp, request.DisplacementScale);

            if (request.ShapeMultipliers != null && request.ShapeMultipliers.TryGetValue(shapeName, out float shapeMult))
            {
                if (!Mathf.Approximately(shapeMult, 1f))
                    DisplacementSmoother.ApplyDisplacementScale(fullDisp, shapeMult);
            }
            if (uncorrected != null)
                request.PreviewCorrections[shapeName] = CorrectionOf(tgtWeldedDisp, uncorrected, targetWeldMap, vertCount,
                    request.DisplacementScale * (request.ShapeMultipliers != null && request.ShapeMultipliers.TryGetValue(shapeName, out float correctionMult) ? correctionMult : 1f));

            // Empty threshold check
            if (request.StripEmptyShapes)
            {
                if (LargestOffsetMetresSq(fullDisp, targetWorldToLocal) < request.EmptyThreshold * request.EmptyThreshold)
                {
                    results[bIdx].valid = false;
                    results[bIdx].name = shapeName;
                    return;
                }
            }

            // Delta normals
            Vector3[] deltaNormals;
            if (request.RecalculateNormals)
            {
                var displaced = new Vector3[vertCount];
                for (int i = 0; i < vertCount; i++)
                    displaced[i] = localVerts[i] + fullDisp[i];
                Vector3[] dispNormals = ComputeVertexNormals(displaced, targetTris);
                deltaNormals = new Vector3[vertCount];
                for (int i = 0; i < vertCount; i++)
                    deltaNormals[i] = dispNormals[i] - baseNormals[i];
            }
            else
            {
                deltaNormals = new Vector3[vertCount];
            }

            results[bIdx] = (shapeName, shapeData.Weight, fullDisp, deltaNormals, new Vector3[vertCount], true, null);
        }
    }
}
