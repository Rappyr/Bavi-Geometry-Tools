using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.Native;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>The window's transfer: what blocks it, the request, the run, and Revert.</summary>
    public partial class ShapeTransferWindow
    {
        /// <summary>Why Transfer cannot run yet, in one sentence, or null when it can.</summary>
        string Blocker()
        {
            if (_sourceRenderer == null) return "Pick a source renderer.";
            if (_sourceRenderer.sharedMesh == null) return "The source renderer has no mesh.";
            if (_shapeNames.Length == 0) return "The source renderer has no shapes.";
            if (_targetRoot == null) return "Pick a target root.";
            if (_discoveredTargets.Count == 0) return "No skinned mesh under the target root.";
            if (TickedShapeCount() == 0) return "Tick at least one shape.";
            if (TransferredShapeCount() == 0) return "Every ticked shape is active on the source or a shrink key: neither is transferred. Tick another.";
            if (EnabledTargets().Count == 0) return "Tick at least one target mesh.";
            if (!NativeSolvers.IsAvailable) return "Advanced Shape Transfer needs GeometrySolvers.dll, which did not load. " + NativeSolvers.UnavailableReason;
            return null;
        }

        ShapeTransferSettings Settings() => new ShapeTransferSettings
        {
            Method = transferMethod,
            TransformMode = vertexTransformMode,
            VisibilityFiltering = visibilityFiltering,
            AnchorDistance = anchorDistance,
            AnchorAutoMultiplier = anchorAutoMultiplier,
            WeldVertices = weldVertices,
            WeldDistance = weldDistance,
            OutfitAsOneMesh = outfitAsOneMesh,
            NNeighbors = nNeighbors,
            TCoef = tCoef,
            DisplacementScale = 1.0f,
            StripEmptyShapes = stripEmptyShapes,
            EmptyThreshold = emptyThreshold,
            SmoothIterations = smoothIterations,
            SmoothStrength = smoothStrength,
            DistanceSmoothEnabled = distanceSmoothEnabled,
            DistanceSmoothRadius = distanceSmoothRadius,
            DistanceSmoothFalloff = distanceSmoothFalloff,
            DistanceSmoothIterations = distanceSmoothIterations,
            DistanceSmoothStart = distanceSmoothStart,
            LegsSpread = legsSpread,
            LegSpreadDegrees = legSpreadDegrees,
            DistanceAttenuationRadius = distanceAttenuationRadius,
            DistanceAttenuationFalloff = distanceAttenuationFalloff,
            CenterSmoothAxis = centerSmoothAxis,
            CenterSmoothFalloff = centerSmoothFalloff,
            SourceClampFactor = sourceClampFactor,
            RecalculateNormals = recalculateNormals,
            CorrectPenetration = correctPenetration,
            PenetrationClearance = penetrationClearance,
            PenetrationMode = penetrationMode,
            WeightAwareMatching = weightAwareMatching,
            WeightMatchThreshold = weightMatchThreshold,
            WeightMatchForeignPenalty = weightMatchForeignPenalty,
            WeightMatchPenalizedBones = weightMatchPenalizedBones ?? string.Empty,
            OverrideExisting = overrideExistingBlendshapes,
        };

        /// <summary>After a write: the mappings for Revert, Last run opened, the bar's line.</summary>
        void ReportWrite(TransferResult result)
        {
            // One row per renderer: a renderer written again replaces its earlier row (a review, 2.1.0: after Apply, Restore,
            // Apply the first row stayed, dimmed, and its Revert cleared "Applied").
            foreach (MeshAssetMapping m in result.AssetMappings)
                if (m != null) _assetMappings.RemoveAll(old => old != null && old.Renderer == m.Renderer);
            _assetMappings.AddRange(result.AssetMappings);
            _lastFailures.Clear();
            _lastFailures.AddRange(result.Failures);
            RefreshTargets();

            // The outcome in a word (a critic: the counts and the time crowded the bar and cut off what failed).
            string written = "Done.";
            // Last run opens after every write, as in Weight Transfer. Some written and some failed: the warning colour;
            // nothing written: the error colour.
            SetOpen("LastRun", true);
            if (result.Success)
            {
                _notice = written;
                _noticeKind = BaviGui.StatusKind.Done;
            }
            else
            {
                if (_lastFailures.Count == 0) _lastFailures.Add("The write failed. The Console and the run log say why.");
                _notice = result.Results.Count > 0 ? "Done, with failures: see Last Run." : "Failed: see Last Run.";
                _noticeKind = result.Results.Count > 0 ? BaviGui.StatusKind.Warning : BaviGui.StatusKind.Error;
            }
        }

        private void RevertAll()
        {
            for (int i = _assetMappings.Count - 1; i >= 0; i--)
                BlendShapeWriter.Revert(_assetMappings[i]);
            _assetMappings.Clear();
            _applied = null;
            _lastFailures.Clear();
            RefreshTargets();
            ClearNotice();
            Debug.Log("[Shape Transfer] Revert Last Run: every mesh of the last run is back on the mesh it had before that run.");
        }
    }
}
