using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// Simple Shape Transfer: copies shapes between two versions of the same mesh. Two steps:
    /// <see cref="Plan"/> works out what would happen (nothing is written), and
    /// <see cref="Execute"/> runs a plan the user has confirmed. Since 2.1.0 the window builds the mesh first
    /// (Generate, <see cref="SimpleShapeWriter.BuildMesh"/>) and Execute writes that mesh as it is (Apply). Every run writes a run log
    /// (Logs/Bavi-Geometry/SimpleShapeTransfer, see Docs/11-run-logs.md).
    /// </summary>
    public static class SimpleShapeTransfer
    {
        public const string LogPrefix = "[Simple Transfer]";
        public const string LogTool = "SimpleShapeTransfer";

        public static SimpleTransferPlan Plan(SimpleTransferRequest request)
        {
            var plan = new SimpleTransferPlan();
            if (request == null || request.SourceMesh == null || request.TargetMesh == null)
            {
                plan.Problems.Add("Pick a source and a target.");
                return plan;
            }
            if (request.Map == null || request.Source == null || request.Target == null)
            {
                plan.Problems.Add("The meshes have not been matched yet.");
                return plan;
            }
            if (request.Map.TargetVertexCount != request.TargetMesh.vertexCount
                || request.Source.VertexCount != request.SourceMesh.vertexCount)
            {
                plan.Problems.Add("A mesh changed since it was matched. Check the match again.");
                return plan;
            }
            if (request.SourceMesh == request.TargetMesh)
                plan.Problems.Add("Source and target are the same mesh.");
            if (EditSessionLock.IsLocked(request.TargetMesh) || EditSessionLock.IsLocked(request.SourceMesh)
                || (request.TargetRenderer != null && EditSessionLock.IsLocked(request.TargetRenderer)))
                plan.Problems.Add(EditSessionLock.RefusalMessage);

            plan.Check = MatchCheck.From(request.Source, request.Target, request.Map);
            plan.TargetDescription = request.TargetRenderer != null
                ? $"{request.TargetRenderer.name} ({request.TargetMesh.name})"
                : request.TargetMesh.name;
            plan.RepointsRenderer = request.TargetRenderer != null;
            plan.RendererName = request.TargetRenderer != null ? request.TargetRenderer.name : null;
            plan.OutputPath = SimpleShapeWriter.PreviewPath(request.TargetMesh, request.OutputFolder);

            var jobs = SimpleShapeWriter.Jobs(request);
            if (jobs.Count == 0) plan.Problems.Add("Tick at least one shape.");
            if (plan.Check.MatchedVertices == 0) plan.Problems.Add("No target vertex has a match, so every shape would be empty.");

            var existing = new HashSet<string>();
            for (int i = 0; i < request.TargetMesh.blendShapeCount; i++) existing.Add(request.TargetMesh.GetBlendShapeName(i));
            var added = new HashSet<string>();
            foreach (var job in jobs)
            {
                added.Add(job.Name);
                if (!request.ClearExistingShapes && existing.Contains(job.Name)) plan.ReplacedShapes.Add(job.Name);
                else plan.NewShapes.Add(job.Name);
            }
            for (int i = 0; i < request.TargetMesh.blendShapeCount; i++)
            {
                string name = request.TargetMesh.GetBlendShapeName(i);
                if (request.ClearExistingShapes) plan.RemovedShapes.Add(name);
                else if (!added.Contains(name)) plan.KeptShapeCount++;
            }

            AddWarnings(request, plan);
            return plan;
        }

        static void AddWarnings(SimpleTransferRequest request, SimpleTransferPlan plan)
        {
            var check = plan.Check;
            if (check.Severity == 2) plan.Warnings.Add(check.Headline);
            if (check.UnmatchedVertices > 0)
                plan.Warnings.Add($"{check.UnmatchedVertices:N0} target vertices have no match and will not move.");
            if (check.FilledVertices > 0)
                plan.Warnings.Add($"{check.FilledVertices:N0} target vertices have no direct match and follow their neighbors.");
            if (check.NearbyVertices > 0)
                plan.Warnings.Add($"{check.NearbyVertices:N0} target vertices have no match and no matched neighbor; they follow the nearest matched vertices.");
            if (check.InferredPieces > 0)
                plan.Warnings.Add($"{check.InferredPieces} {(check.InferredPieces == 1 ? "piece has" : "pieces have")} no direct match and will move using filled-in values only.");
            if (check.ExcludedVertices > 0)
                plan.Warnings.Add($"{check.ExcludedVertices:N0} target vertices are excluded and will not move.");
            float fitted = request.Map.Alignment.Scale;
            if (!request.UseFittedScale && (fitted < 0.5f || fitted > 2f))
                plan.Warnings.Add($"The meshes differ in size by ×{1f / fitted:0.###}. Shapes are copied at the source's size.");
            if (plan.RemovedShapes.Count > 0)
                plan.Warnings.Add($"Clear Existing Shapes removes {plan.RemovedShapes.Count} shapes the target has now.");
            if (request.TargetRenderer is MeshRenderer)
                plan.Warnings.Add("A Mesh Renderer does not show shapes. Use a Skinned Mesh Renderer to see them.");
            if (request.SourceMesh.vertexCount > 0 && request.SourceMesh.blendShapeCount == 0 && !request.AddBasisDifference)
                plan.Warnings.Add("The source has no shapes.");
        }

        /// <summary>
        /// Runs a confirmed plan. Refuses if the plan has problems. The request must be the one
        /// the plan was made from.
        /// </summary>
        public static SimpleTransferResult Execute(SimpleTransferRequest request, SimpleTransferPlan plan) => Execute(request, plan, null);

        /// <summary>
        /// Runs a confirmed plan and writes <paramref name="built"/> as it is, with nothing computed again (Apply, 2.1.0: what the
        /// viewer showed is what is written). Null builds the mesh here. A failed write leaves <paramref name="built"/> alive.
        /// </summary>
        public static SimpleTransferResult Execute(SimpleTransferRequest request, SimpleTransferPlan plan, Mesh built)
        {
            string subject = request?.SourceMesh != null ? request.SourceMesh.name : "no-source";
            using (RunLog log = RunLog.Begin(LogTool, subject, LogPrefix))
            {
                log.Section("Request");
                log.Setting("sourceMesh", request?.SourceMesh);
                log.Setting("targetMesh", request?.TargetMesh);
                log.Setting("targetRenderer", request?.TargetRenderer);
                if (request != null)
                {
                    log.Settings(request.Settings);
                    log.Setting("decisions", request.DecisionCount);
                    log.Setting("shapes", request.ShapeIndices);
                    log.Setting("clearExistingShapes", request.ClearExistingShapes);
                    log.Setting("deltaScale", request.DeltaScale);
                    log.Setting("useFittedScale", request.UseFittedScale);
                    log.Setting("turnWithAlignment", request.TurnWithAlignment);
                    log.Setting("addBasisDifference", request.AddBasisDifference);
                    log.Setting("basisDifferenceName", request.BasisDifferenceName);
                    log.Setting("outputFolder", request.OutputFolder);
                    log.Setting("generated", built != null);
                }
                log.Section("Run");

                var result = new SimpleTransferResult();
                try
                {
                    if (plan == null || !plan.CanWrite)
                    {
                        result.Message = plan == null ? "No plan." : string.Join(" ", plan.Problems);
                        log.Error("Refused: " + result.Message);
                        return result;
                    }
                    foreach (string warning in plan.Warnings) log.Warning(warning);
                    using (log.Stage("write"))
                        result = SimpleShapeWriter.Write(request, built);
                    result.Message = $"Wrote {result.ShapesWritten} shapes to {result.AssetPath}" +
                                     (result.RendererRepointed ? $" and assigned it to '{request.TargetRenderer.name}'." : ".");
                    Debug.Log($"{LogPrefix} {result.Message}{log.ConsoleReference}");
                }
                catch (Exception e)
                {
                    result.Success = false;
                    result.Message = "The transfer failed: " + e.Message;
                    log.Error("Unhandled exception: " + e);
                    Debug.LogError($"{LogPrefix} {result.Message}{log.ConsoleReference}");
                }
                finally
                {
                    if (plan?.Check != null) log.SummaryTable(new[] { "match", "value" }, plan.Check.SummaryRows());
                    log.Metric("shapesWritten", result.ShapesWritten);
                    log.Metric("output", result.AssetPath ?? "none");
                    result.LogReference = log.ConsoleReference;
                    log.End(result.Success);
                }
                return result;
            }
        }
    }
}
