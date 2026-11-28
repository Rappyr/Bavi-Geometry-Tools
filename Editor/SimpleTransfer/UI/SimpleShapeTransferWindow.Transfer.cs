using BaviGeometry.Common;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;


namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>The request, Restore…, and the shape offsets the viewer draws. Generate and Apply are in .Generate.cs.</summary>
    public partial class SimpleShapeTransferWindow
    {
        internal SimpleTransferRequest BuildRequest()
        {
            // The project's output folder, shared with the Mesh Editor (Docs/24, D7).
            string folder = MeshOutputFolder.Folder;
            return new SimpleTransferRequest
            {
                SourceMesh = _source.IsUsable ? _source.Mesh : null,
                TargetMesh = _target.IsUsable ? _target.Mesh : null,
                TargetRenderer = _target.IsUsable ? _target.Renderer : null,
                Source = _sourceMatch,
                Target = _targetMatch,
                Map = _map,
                Settings = _settings.Clone(),
                DecisionCount = _decisions.Count,
                ShapeIndices = TickedShapeIndices(),
                ClearExistingShapes = _clearExisting,
                // 2.1.0: no strength or size settings here (the owner: "an extra setting in an odd place"). Shapes are
                // copied as they are and turned with the match's rotation, the request's defaults.
                AddBasisDifference = _addBasisDifference,
                BasisDifferenceName = _basisDifferenceName,
                OutputFolder = string.IsNullOrEmpty(folder) ? null : folder
            };
        }

        static string ShortBlocker(string blocker) => blocker switch
        {
            "Pick a source and a target." => "Pick both meshes.",
            "A mesh cannot be read; see the Meshes card." => "A mesh cannot be read.",
            "The meshes have not been matched." => "Not matched yet.",
            "The source has no shapes." => "No source shapes.",
            "Tick at least one shape." => "Tick a shape.",
            _ => blocker,
        };

        // ── Restore to Original (2.1.0, Docs/46) ──

        /// <summary>Why Restore… is greyed, or null: it acts on the Target's renderer.</summary>
        string RestoreBlocker()
        {
            if (_target.IsEmpty) return "Pick a Target first: Restore… puts its renderer back on its original mesh.";
            if (_target.Renderer == null) return "A mesh asset has no renderer to put back: pick the Target's object.";
            return null;
        }

        /// <summary>The pop-up for the Target's renderer, under its avatar (the top of its hierarchy).</summary>
        void OpenRestore()
        {
            if (this == null) return;
            RestoreReview.Open(() =>
                {
                    if (this == null) return null;
                    MeshInput target = MeshInput.From(_targetPick);
                    return target.Renderer != null ? new List<Renderer> { target.Renderer } : null;
                },
                () =>
                {
                    MeshInput target = MeshInput.From(_targetPick);
                    return target.Renderer != null ? target.Renderer.transform.root : null;
                },
                null, null,
                restored =>
                {
                    if (this == null) return;
                    if (restored > 0) SetNotice($"Restored {(_target.Renderer != null ? _target.Renderer.name : "the Target")} to its original mesh. Ctrl+Z undoes.", false);
                    SyncInputs();
                    Repaint();
                });
        }

        string TransferBlocker()
        {
            if (_source.IsEmpty || _target.IsEmpty) return "Pick a source and a target.";
            if (!_source.IsUsable || !_target.IsUsable) return "A mesh cannot be read; see the Meshes card.";
            if (_map == null) return "The meshes have not been matched.";
            if (TickedShapeIndices().Count == 0 && !_addBasisDifference)
                return _source.Mesh.blendShapeCount == 0 ? "The source has no shapes." : "Tick at least one shape.";
            return null;
        }

        /// <summary>
        /// A source shape at a weight, and on the target what Generate made of it (2.1.0: read from the generated mesh, so
        /// the viewer shows what Apply writes; the target stays still until Generate). While a comparison is on show, the
        /// target shows the compared match carried over directly: a what-if, never written.
        /// </summary>
        (Vector3[] source, Vector3[] target) ShapeOffsets(int shape, float weight)
        {
            var mesh = _source.IsUsable ? _source.Mesh : null;
            if (mesh == null || ShownMap == null || _targetMatch == null || shape < 0 || shape >= mesh.blendShapeCount)
                return (null, null);
            var sourceOffsets = FrameBlend.At(mesh, shape, weight);
            if (!_showingCompare)
                return (sourceOffsets, GeneratedOffsets(mesh.GetBlendShapeName(shape), weight) ?? new Vector3[_targetMatch.VertexCount]);
            var targetOffsets = new Vector3[_targetMatch.VertexCount];
            var request = BuildRequest();
            // While a comparison is on show, the viewer draws the other settings, never the transfer's.
            ShapeDeltaMapper.Map(ShownMap, _sourceMatch, sourceOffsets, null, null,
                request.DeltaRotation, request.EffectiveDeltaScale, targetOffsets, null, null);
            return (sourceOffsets, targetOffsets);
        }
    }
}
