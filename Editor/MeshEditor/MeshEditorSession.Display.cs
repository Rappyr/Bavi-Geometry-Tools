using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── Display composite: mixer preview + mask preview layered on the edit buffer ──

        public struct MixerShapeContribution
        {
            public int Index;   // mesh index of the contributing shape
            public float Weight;
        }

        readonly List<MixerShapeContribution> _mixerCompositeShapes = new List<MixerShapeContribution>();
        Vector3[] _displayCompositeSplit;
        Vector3[] _displayCompositeWelded;
        Vector3[] _displayCompositeWorld;
        bool _isDisplayCompositeActive;
        int _maskPreviewGroupIndex = -1;
        int _lastVertexGroupsVersion = -1;

        public int MixerMaskGroupIndex = -1;
        public bool MixerMaskInvert;

        public bool UseDisplayPositions => SkinnedDisplayActive || _isDisplayCompositeActive;

        /// <summary>
        /// What the vertex dots and the selection show changed in a way their versions do not
        /// report (a weight painted, a mask, a mesh's Editable box, a material limit): both the
        /// GPU overlay and the old dot renderer rebuild it on the next repaint.
        /// </summary>
        public void MarkOverlayDirty()
        {
            GPURenderer?.MarkFlagsDirty();
            Overlay?.MarkStateDirty();
        }
        public int MixerCompositeCount => _mixerCompositeShapes.Count;
        public bool HasMixerMask => IsValidMaskIndex(MixerMaskGroupIndex);
        public int MaskPreviewGroupIndex => _maskPreviewGroupIndex;
        public bool IsMaskPreviewActive => IsValidMaskIndex(_maskPreviewGroupIndex) && Mode != EditingMode.ModifyBaseMesh;

        public void SetMixerCompositeShapes(IEnumerable<MixerShapeContribution> contributions)
        {
            _mixerCompositeShapes.Clear();
            if (contributions != null)
                _mixerCompositeShapes.AddRange(contributions);
            RebuildDisplayComposite();
        }

        public void SetMaskPreview(int groupIndex)
        {
            _maskPreviewGroupIndex = IsValidMaskIndex(groupIndex) ? groupIndex : -1;
            RebuildDisplayComposite();
        }

        /// <summary>Re-layer the mixer/mask preview onto the edit buffer. Call after anything that changed shape data.</summary>
        public void RefreshDisplayComposite() => RebuildDisplayComposite();

        public void PollVertexGroupsForCompositeRefresh()
        {
            if (VertexGroups == null)
                return;
            if (_lastVertexGroupsVersion == VertexGroups.WeightsVersion)
                return;
            _lastVertexGroupsVersion = VertexGroups.WeightsVersion;
            if (HasMixerMask || IsMaskPreviewActive)
                RebuildDisplayComposite();
        }

        /// <summary>Multiply the cursor shape's sculpt by the previewed mask, permanently (undoable).</summary>
        public void BakeMaskIntoActiveShape()
        {
            if (EditSet.Owners.Count > 1 && !InOwnerContext) { using (UseOwnerContext()) BakeMaskIntoActiveShape(); return; }
            if (!IsMaskPreviewActive || EditData == null)
                return;

            float[] mask = GetWeldedMaskWeights(_maskPreviewGroupIndex);
            if (mask == null)
                return;

            RecordUndo("Bake Mask Into Active Shape", includeWeights: false);
            Vector3[] basisWelded = Shapes.GetEffectiveBasisWelded();
            for (int w = 0; w < EditData.Weld.WeldedCount; w++)
            {
                float weight = Mathf.Clamp01(mask[w]);
                Vector3 basis = basisWelded[w];
                EditData.WeldedPositions[w] = basis + (EditData.WeldedPositions[w] - basis) * weight;
            }

            EditData.ApplyToMesh(ActiveMesh);
            EditData.MarkBVHDirty();
            SetMaskPreview(-1);
            OnMeshModified?.Invoke();
        }

        /// <summary>The mixer mask expanded to split space (0..1), or null when no mask is selected.</summary>
        public float[] GetMixerMaskSplit(bool invert)
        {
            if (!HasMixerMask || EditData == null) return null;
            float[] weights = VertexGroups.Groups[MixerMaskGroupIndex].Weights;
            WeldMap weld = EditData.Weld;
            if (weights == null || weld == null || weights.Length != weld.WeldedCount) return null;

            var split = new float[EditData.VertexCount];
            for (int w = 0; w < weld.WeldedCount; w++)
            {
                float v = Mathf.Clamp01(weights[w]);
                if (invert) v = 1f - v;
                int[] copies = weld.WeldedToOriginal[w];
                for (int c = 0; c < copies.Length; c++)
                    split[copies[c]] = v;
            }
            return split;
        }

        // Set only while the AfterApplyHook runs, so the multi-mesh branch above knows the
        // owner buffers are already current.
        bool _inPostApplyDisplay;

        void ApplyDisplayCompositeAfterApply(Mesh mesh)
        {
            _inPostApplyDisplay = true;
            try { RebuildDisplayComposite(mesh); }
            finally { _inPostApplyDisplay = false; }
        }

        void RebuildDisplayComposite(Mesh targetMesh = null)
        {
            if (EditData == null || ActiveMesh == null)
                return;

            if (InOwnerContext) { SyncOwnerContext(); StoreOwnerPanel(); _ownerContextRefresh = true; return; }
            _compositeGeneration++;
            if (EditSet.Owners.Count > 1)
            {
                // Reached from the post-apply hook, where the aggregate has just been
                // scattered into every owner. Scattering again here tripled the vertex
                // uploads and bounds recalculations on every mouse-move.
                StoreOwnerPanel();
                EditSet.UpdateDisplay(UseSkinnedDisplay, ToolDragActive, scatterFirst: !_inPostApplyDisplay);
                _isDisplayCompositeActive = true;
                return;
            }

            targetMesh ??= ActiveMesh;
            int splitCount = EditData.VertexCount;
            int weldedCount = EditData.Weld.WeldedCount;

            bool hasPreview = IsMaskPreviewActive;
            bool hasMixerComposite = _mixerCompositeShapes.Count > 0;

            if (!hasPreview && !hasMixerComposite)
            {
                // S3 (SpeedPaths.KeepPosedDisplay): the posed display is cleared as before, but
                // the provider keeps its arrays aside, so the next refresh skins only what this
                // apply moved instead of every vertex (SkinnedDisplayProvider, SKIN ONLY WHAT
                // MOVED). It has to see the arrays to keep them, so it goes before they are taken
                // off below; nothing else here reads what it changes.
                bool keep = SpeedPaths.KeepPosedDisplay;
                if (keep && SkinnedDisplay != null)
                    SkinnedDisplay.Clear(EditData, keepArrays: true);

                EditData.PositionsOverride = null;
                EditData.WeldedPositionsOverride = null;
                EditData.DisplayPositions = null;
                EditData.DisplayWeldedPositions = null;
                EditData.MarkDisplayBVHDirty();
                EditData.MarkBVHDirty();
                _isDisplayCompositeActive = false;

                if (SkinnedDisplay != null && !keep)
                    SkinnedDisplay.Clear(EditData);

                if (targetMesh.vertexCount == EditData.Positions.Length)
                {
                    // S3: right after an apply the scatter has just put exactly these positions on
                    // this mesh, so uploading them again changes nothing; the bounds are still
                    // recalculated, because a partial apply's scatter leaves them.
                    if (!(keep && ScatterJustWrote(targetMesh)))
                        targetMesh.SetVertices(EditData.Positions);
                    targetMesh.RecalculateBounds();
                }
                return;
            }

            if (_displayCompositeSplit == null || _displayCompositeSplit.Length != splitCount)
                _displayCompositeSplit = new Vector3[splitCount];

            Array.Copy(EditData.Positions, _displayCompositeSplit, splitCount);
            var composite = _displayCompositeSplit;

            Vector3[] basisSplit = hasPreview ? Shapes.GetEffectiveBasisSplit() : null;
            if (hasPreview && basisSplit != null && basisSplit.Length == composite.Length)
            {
                float[] previewMask = GetWeldedMaskWeights(_maskPreviewGroupIndex);
                if (previewMask != null)
                {
                    for (int i = 0; i < composite.Length; i++)
                    {
                        int weldedIndex = EditData.Weld.OriginalToWelded[i];
                        float weight = Mathf.Clamp01(previewMask[weldedIndex]);
                        composite[i] = basisSplit[i] + (composite[i] - basisSplit[i]) * weight;
                    }
                }
            }

            if (hasMixerComposite)
            {
                var layeredDelta = new Vector3[composite.Length];
                for (int i = 0; i < _mixerCompositeShapes.Count; i++)
                {
                    MixerShapeContribution contribution = _mixerCompositeShapes[i];
                    Vector3[] splitDelta = GetFinalSplitShapeDelta(contribution.Index);
                    if (splitDelta == null)
                        continue;

                    float scale = contribution.Weight / 100f;
                    for (int v = 0; v < layeredDelta.Length; v++)
                        layeredDelta[v] += splitDelta[v] * scale;
                }

                if (HasMixerMask)
                {
                    float[] mixerMask = GetWeldedMaskWeights(MixerMaskGroupIndex);
                    if (mixerMask != null)
                    {
                        for (int i = 0; i < layeredDelta.Length; i++)
                        {
                            int weldedIndex = EditData.Weld.OriginalToWelded[i];
                            float weight = Mathf.Clamp01(mixerMask[weldedIndex]);
                            if (MixerMaskInvert)
                                weight = 1f - weight;
                            layeredDelta[i] *= weight;
                        }
                    }
                }

                for (int i = 0; i < composite.Length; i++)
                    composite[i] += layeredDelta[i];
            }

            EditData.PositionsOverride = composite;
            EditData.WeldedPositionsOverride = BuildWeldedFromSplit(composite);

            if (targetMesh.vertexCount == composite.Length)
            {
                targetMesh.SetVertices(composite);
                targetMesh.RecalculateBounds();
            }

            if (IsSkinnedMesh && UseSkinnedDisplay && SkinnedDisplay != null)
            {
                // Force the skinned display provider to rebuild against the new override positions.
                // S3 (KeepPosedDisplay): with its arrays kept, so it re-skins only the vertices
                // whose composite position changed; the same values (SkinnedDisplayProvider).
                SkinnedDisplay.Clear(EditData, keepArrays: SpeedPaths.KeepPosedDisplay);
            }
            else
            {
                if (_displayCompositeWorld == null || _displayCompositeWorld.Length != splitCount)
                    _displayCompositeWorld = new Vector3[splitCount];

                Matrix4x4 l2w = ComputeMeshToWorldMatrix();
                for (int i = 0; i < splitCount; i++)
                    _displayCompositeWorld[i] = l2w.MultiplyPoint3x4(composite[i]);

                EditData.DisplayPositions = _displayCompositeWorld;
                if (EditData.DisplayWeldedPositions == null || EditData.DisplayWeldedPositions.Length != weldedCount)
                    EditData.DisplayWeldedPositions = new Vector3[weldedCount];

                for (int w = 0; w < weldedCount; w++)
                    EditData.DisplayWeldedPositions[w] = _displayCompositeWorld[EditData.Weld.WeldedToOriginal[w][0]];

                EditData.DisplayLocalToWorld = Matrix4x4.identity;
                EditData.DisplayWorldToLocal = Matrix4x4.identity;
                EditData.MarkDisplayBVHDirty();
            }

            EditData.MarkBVHDirty();
            _isDisplayCompositeActive = true;
        }

        /// <summary>
        /// Inside the post-apply hook of a one-mesh session: the apply's scatter
        /// (MeshEditSet.ScatterWorkingPositions) has just copied <c>EditData.Positions</c>
        /// unchanged onto <paramref name="mesh"/>, its working mesh. Copied unchanged because the
        /// mesh defines the edit space (an identity EditToLocal: an Array.Copy, no transform).
        /// </summary>
        bool ScatterJustWrote(Mesh mesh)
        {
            if (!_inPostApplyDisplay || EditSet == null || EditSet.Owners.Count != 1 || !ReferenceEquals(EditData, EditSet.Data)) return false;
            MeshEditOwner owner = EditSet.Owners[0];
            return ReferenceEquals(mesh, owner.WorkingMesh) && owner.EditToLocal.isIdentity
                && EditData.MeshOutput != null && owner.LocalData.VertexCount == EditData.VertexCount;
        }

        Vector3[] BuildWeldedFromSplit(Vector3[] splitPositions)
        {
            if (EditData == null || splitPositions == null)
                return null;

            if (_displayCompositeWelded == null || _displayCompositeWelded.Length != EditData.Weld.WeldedCount)
                _displayCompositeWelded = new Vector3[EditData.Weld.WeldedCount];

            for (int w = 0; w < EditData.Weld.WeldedCount; w++)
            {
                int[] copies = EditData.Weld.WeldedToOriginal[w];
                _displayCompositeWelded[w] = copies != null && copies.Length > 0
                    ? splitPositions[copies[0]]
                    : Vector3.zero;
            }

            return _displayCompositeWelded;
        }
    }
}
