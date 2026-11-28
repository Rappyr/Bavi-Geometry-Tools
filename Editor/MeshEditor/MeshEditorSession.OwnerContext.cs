using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        public int FocusedOwnerId { get; private set; }
        internal bool InOwnerContext { get; private set; }
        Vector3[] _ownerContextReference;
        bool _ownerContextRefresh;
        readonly Dictionary<int, OwnerPanelState> _ownerPanels = new Dictionary<int, OwnerPanelState>();

        // Bumped whenever the aggregate clean baseline (_cleanPositions) is rewritten, so a
        // cached owner-local copy knows it is stale. Writes made inside an owner view set
        // _localCleanWritten instead and are copied back when the view closes.
        int _cleanVersion;
        bool _localCleanWritten;

        void NoteCleanWritten()
        {
            if (InOwnerContext) _localCleanWritten = true;
            else _cleanVersion++;
        }

        sealed class OwnerPanelState
        {
            public VertexGroupSnapshot Baseline;
            public Dictionary<string, float[]> Restore;
            public HumanoidBoneSideResolver Sides;
            public SymmetryMap X, Y, Z;

            // Cached owner-local view state; see UseOwnerContext.
            public Vector3[] Reference;
            public int MirrorMeshVersion = -1;
            public Vector3[] LocalClean;
            public int CleanVersion = -1;
            public VertexSelection LocalSelection;
            public VertexSelection SelectionSource;
            public uint SelectionSourceCounter;
            public int SelectionSourceActive;
            public Dictionary<VertexGroup, float[]> WeightBefore;
        }

        /// <summary>
        /// Is a mesh's own buffer (its <see cref="MeshEditOwner.LocalData"/> positions) what its
        /// view would make it? <see cref="UseOwnerContext"/> refills the buffer from the session
        /// only when the session's positions moved since the last fill, so until then it can be
        /// read without opening the view (<see cref="RaycastPictureOfMesh"/> does). One rule for
        /// both, so they cannot drift apart.
        /// </summary>
        static bool OwnerMirrorIsCurrent(OwnerPanelState panel, int weldedCount, int meshVersion)
            => panel != null && panel.Reference != null && panel.Reference.Length == weldedCount
               && panel.MirrorMeshVersion == meshVersion;

        void StoreOwnerPanel()
        {
            var owner = EditSet.Owners[FocusedOwnerId];
            owner.ToolMaskIndex = ToolMaskIndex;
            owner.ToolMaskInvert = ToolMaskInvert;
            owner.WeightOperationMaskIndex = MaskGroupIndex;
            owner.MixerMaskIndex = MixerMaskGroupIndex;
            owner.MixerMaskInvert = MixerMaskInvert;
            owner.PreviewMaskIndex = _maskPreviewGroupIndex;
            if (!_ownerPanels.TryGetValue(owner.Id, out var state)) _ownerPanels[owner.Id] = state = new OwnerPanelState();
            state.Baseline = _vertexGroupSnapshot; state.Restore = PaintRestoreSnapshots; state.Sides = _humanoidBoneSides;
        }

        /// <summary>
        /// One per-owner map, built over that owner's own local buffer, and counted like every
        /// other build. These are not slices of the aggregate maps: they are separate tables over
        /// a different vertex set, and finding 17 is that they are even built with a different
        /// tolerance. Counting them is new — finding 7b's repair rebuilt three of them per refill
        /// outside the counter, so the one number the cost guarantee is pinned on could not see
        /// the multi-mesh path at all.
        /// </summary>
        SymmetryMap BuildOwnerSymmetryMap(SymmetryAxis axis)
        {
            SymmetryMapRebuilds++;
            SymmetryMap built = SymmetryMap.Build(EditData, axis);
            NoteSymmetryBuildInTheRunLog(built);
            return built;
        }

        /// <summary>
        /// <see cref="EnsureSymmetryMap"/> inside an owner context: the same rule, over the
        /// owner's own buffer. Reached when something asks for one axis by name while a panel
        /// view is open, which is what the Vertex Groups mirror commands do.
        /// </summary>
        SymmetryMap EnsureOwnerSymmetryMap(int k)
        {
            var panel = _ownerPanels[EditSet.Owners[FocusedOwnerId].Id];
            switch (k)
            {
                case 0: SymmetryX = panel.X ??= BuildOwnerSymmetryMap(SymmetryAxis.X); return _symmetryX;
                case 1: SymmetryY = panel.Y ??= BuildOwnerSymmetryMap(SymmetryAxis.Y); return _symmetryY;
                case 2: SymmetryZ = panel.Z ??= BuildOwnerSymmetryMap(SymmetryAxis.Z); return _symmetryZ;
                default: return null;
            }
        }

        public void FocusOwner(int ownerId) => FocusOwner(ownerId, true);

        void FocusOwner(int ownerId, bool invalidateDisplay)
        {
            if (ownerId < 0 || ownerId >= EditSet.Owners.Count) throw new ArgumentOutOfRangeException(nameof(ownerId));
            if (ownerId == FocusedOwnerId) return;
            if (InOwnerContext) throw new InvalidOperationException("Finish the current owner operation before changing focus.");
            StoreOwnerPanel();
            FocusedOwnerId = ownerId;
            var owner = EditSet.Owners[ownerId];
            ActiveRenderer = owner.Renderer; ActiveMesh = owner.WorkingMesh;
            _originalMesh = owner.OriginMesh; _savedMesh = owner.SavedMesh;
            Shapes = owner.Shapes; ShapeBaseline = owner.Baseline; VertexGroups = owner.Groups;
            ToolMaskIndex = owner.ToolMaskIndex; ToolMaskInvert = owner.ToolMaskInvert;
            MaskGroupIndex = owner.WeightOperationMaskIndex;
            MixerMaskGroupIndex = owner.MixerMaskIndex; MixerMaskInvert = owner.MixerMaskInvert;
            _maskPreviewGroupIndex = owner.PreviewMaskIndex;
            if (!_ownerPanels.TryGetValue(ownerId, out var state))
                _ownerPanels[ownerId] = state = new OwnerPanelState { Baseline = VertexGroupSnapshot.Capture(owner.Groups),
                    Sides = owner.Renderer is SkinnedMeshRenderer smr ? HumanoidBoneSideResolver.Build(smr) : null };
            _vertexGroupSnapshot = state.Baseline; PaintRestoreSnapshots = state.Restore;
            _humanoidBoneSides = state.Sides;
            _mixerCompositeShapes.Clear();
            if (invalidateDisplay)
            {
                _lastVertexGroupsVersion = -1;
                MarkOverlayDirty();
            }
        }

        // A synchronous local-index view for existing owner-specific commands. Geometry,
        // selection and history remain owned by the aggregate session, never by this view.
        //
        // This runs for every mesh on every Scene event while a weight tool is active, and
        // twice per window repaint for every expanded section, so its fixed cost matters.
        // The owner mirror, the local clean positions and the local selection are cached per
        // mesh and rebuilt only when the aggregate state they were built from has changed.
        public IDisposable UseOwnerContext()
        {
            if (InOwnerContext || EditSet.Owners.Count == 1) return new ScopeEnd(() => { });
            var owner = EditSet.Owners[FocusedOwnerId];
            StoreOwnerPanel();
            var panel = _ownerPanels[owner.Id];
            var initialGroups = VertexGroups;
            int initialWeightsVersion = initialGroups.WeightsVersion;
            var initialActiveGroup = initialGroups.ActiveGroup;
            int initialToolMask = ToolMaskIndex;
            bool initialToolMaskInvert = ToolMaskInvert;
            int initialMixerMask = MixerMaskGroupIndex;
            bool initialMixerMaskInvert = MixerMaskInvert;
            int initialPreviewMask = _maskPreviewGroupIndex;
            bool initialMaskedDisplay = HasMixerMask || IsMaskPreviewActive;

            // The mesh's box and the material limit reach weight tools only through the guard
            // at the end of this scope; the brushes do not read them. An owner with neither has
            // nothing to snapshot or compare.
            bool weightEvent = _ownerWeightEvent && OwnerWeightMayChange;
            Dictionary<VertexGroup, float[]> weightBefore = null;
            if (weightEvent && WeightWritesRestricted(owner))
                weightBefore = panel.WeightBefore = CaptureWeights(owner, panel.WeightBefore);

            var aggregate = EditData;
            var selection = Selection;
            var clean = _cleanPositions;
            // Finding 2, a fifth site. This is a save-and-restore, so it wants whatever the three
            // fields are holding right now — reading them through the PROPERTIES ran the
            // ensure-path on all three axes just to snapshot them, which is three rebuilds to
            // put three references in local variables. The staleness flags are kept separately
            // and survive the swap, so the aggregate maps are still checked the next time
            // something actually reads one.
            var sx = _symmetryX; var sy = _symmetryY; var sz = _symmetryZ;
            var px = _spatialPaintSymmetryX; var py = _spatialPaintSymmetryY; var pz = _spatialPaintSymmetryZ;
            int offset = aggregate.OwnerWeldedOffsets[owner.Id];
            int offsetEnd = aggregate.OwnerWeldedOffsets[owner.Id + 1];
            int splitOffset = aggregate.OwnerSplitOffsets[owner.Id];
            EditData = owner.LocalData;

            // Owner mirror: refilled only when the aggregate positions moved since the last fill.
            if (!OwnerMirrorIsCurrent(panel, EditData.Weld.WeldedCount, aggregate.MeshVersion))
                FillOwnerMirror(owner, panel, aggregate);
            _ownerContextReference = panel.Reference;
            _ownerContextRefresh = false;

            // Local selection: rebuilt only when the aggregate selection changed.
            if (panel.LocalSelection == null || panel.SelectionSource != selection ||
                panel.SelectionSourceCounter != selection.ChangeCounter ||
                panel.SelectionSourceActive != selection.ActiveVertex)
            {
                var local = new VertexSelection(EditData);
                foreach (int w in selection.Selected)
                    if (w >= offset && w < offsetEnd) local.Selected.Add(w - offset);
                local.ActiveVertex = selection.ActiveVertex >= offset && selection.ActiveVertex < offsetEnd
                    ? selection.ActiveVertex - offset : -1;
                panel.LocalSelection = local;
                panel.SelectionSource = selection;
                panel.SelectionSourceCounter = selection.ChangeCounter;
                panel.SelectionSourceActive = selection.ActiveVertex;
            }
            Selection = panel.LocalSelection;
            uint localSelectionCounter = Selection.ChangeCounter;
            int localSelectionActive = Selection.ActiveVertex;

            // Local clean positions: re-derived only when the aggregate baseline was rewritten.
            // Reusing the local array also keeps it exact; converting it back and forth drifts.
            if (panel.LocalClean == null || panel.LocalClean.Length != EditData.VertexCount ||
                panel.CleanVersion != _cleanVersion)
            {
                if (panel.LocalClean == null || panel.LocalClean.Length != EditData.VertexCount)
                    panel.LocalClean = new Vector3[EditData.VertexCount];
                Matrix4x4 toLocal = owner.EditToLocal;
                for (int i = 0; i < panel.LocalClean.Length; i++)
                    panel.LocalClean[i] = toLocal.MultiplyPoint3x4(clean[splitOffset + i]);
                panel.CleanVersion = _cleanVersion;
            }
            _cleanPositions = panel.LocalClean;
            _localCleanWritten = false;

            // THE LIFETIME RULE, in the multi-mesh path. These three used to be built
            // unconditionally with ??=, PER OWNER — so a three-mesh session built nine maps, and
            // finding 7b's repair then dropped and rebuilt all three of an owner's whenever its
            // local buffer was refilled, outside the counter and with no axis narrowing at all:
            // the same defect the aggregate path had, one level down. Now an owner gets a map for
            // an axis it is in use on, and nothing for the others. Every reader inside an owner
            // context is a weight tool, and all of them test the axis flag (or SideLockX) before
            // they read — WeightPaintSymmetryUtility.BuildSpecs, the fills, SculptAxisLock.
            SymmetryX = SymmetryAxisInUse(SymmetryAxis.X) ? panel.X ??= BuildOwnerSymmetryMap(SymmetryAxis.X) : null;
            SymmetryY = SymmetryAxisInUse(SymmetryAxis.Y) ? panel.Y ??= BuildOwnerSymmetryMap(SymmetryAxis.Y) : null;
            SymmetryZ = SymmetryAxisInUse(SymmetryAxis.Z) ? panel.Z ??= BuildOwnerSymmetryMap(SymmetryAxis.Z) : null;
            _spatialPaintSymmetryX = _spatialPaintSymmetryY = _spatialPaintSymmetryZ = null;
            InOwnerContext = true;
            return new ScopeEnd(() =>
            {
                try
                {
                    // The skin itself is rebuilt once, when the tool reports its stroke is done
                    // (CommitBoneWeightChanges), after this guard, not here on every tick.
                    if (weightBefore != null && RestoreDisallowedWeights(owner, weightBefore))
                        InvalidateToolMaskCache();
                    // A masked preview shows group weights directly, so keep it live while painting.
                    if (weightEvent && (HasMixerMask || IsMaskPreviewActive)) _ownerContextRefresh = true;

                    SyncOwnerContext();
                    if (Selection.ChangeCounter != localSelectionCounter || Selection.ActiveVertex != localSelectionActive)
                    {
                        selection.PushUndo();
                        var initial = new List<int>();
                        foreach (int w in selection.Selected)
                            if (w >= offset && w < offsetEnd) initial.Add(w);
                        foreach (int w in initial) selection.Deselect(w);
                        foreach (int w in Selection.Selected) selection.Select(offset + w);
                        if (Selection.ActiveVertex >= 0) selection.ActiveVertex = offset + Selection.ActiveVertex;
                        // The aggregate now matches this local copy; record that so the next
                        // entry does not rebuild it.
                        panel.SelectionSourceCounter = selection.ChangeCounter;
                        panel.SelectionSourceActive = selection.ActiveVertex;
                    }
                    if (_localCleanWritten)
                    {
                        Matrix4x4 toEdit = owner.LocalToEdit;
                        for (int i = 0; i < _cleanPositions.Length; i++)
                            clean[splitOffset + i] = toEdit.MultiplyPoint3x4(_cleanPositions[i]);
                        _cleanVersion++;
                        // The local array is the exact source of what was just written.
                        panel.CleanVersion = _cleanVersion;
                    }
                    bool groupsChanged = VertexGroups != initialGroups || VertexGroups.WeightsVersion != initialWeightsVersion;
                    bool previewBindingChanged = MixerMaskGroupIndex != initialMixerMask ||
                        MixerMaskInvert != initialMixerMaskInvert || _maskPreviewGroupIndex != initialPreviewMask;
                    if (previewBindingChanged || (groupsChanged && (initialMaskedDisplay || HasMixerMask || IsMaskPreviewActive)))
                        _ownerContextRefresh = true;
                    if (groupsChanged || VertexGroups.ActiveGroup != initialActiveGroup ||
                        ToolMaskIndex != initialToolMask || ToolMaskInvert != initialToolMaskInvert)
                        MarkOverlayDirty();
                    StoreOwnerPanel();
                }
                finally
                {
                    EditData = aggregate; Selection = selection; _cleanPositions = clean;
                    SymmetryX = sx; SymmetryY = sy; SymmetryZ = sz;
                    _spatialPaintSymmetryX = px; _spatialPaintSymmetryY = py; _spatialPaintSymmetryZ = pz;
                    InOwnerContext = false;
                    _localCleanWritten = false;
                }
                if (_ownerContextRefresh) RebuildDisplayComposite();
                _ownerContextReference = null;
                FlushPendingCursorSync();
            });
        }

        /// <summary>Run any deferred skin rebuilds and refresh what depends on them.</summary>
        internal void FlushOwnerSkinSync()
        {
            if (EditSet == null || !EditSet.FlushSkinSync()) return;
            SkinnedDisplay?.InvalidateBoneWeights();
            InvalidateToolMaskCache();
            MarkOverlayDirty();
            RebuildDisplayComposite();
        }

        /// <summary>Copy one owner's part of the aggregate into its own buffer, the mirror a panel view works on.</summary>
        static void FillOwnerMirror(MeshEditOwner owner, OwnerPanelState panel, EditableMeshData aggregate)
        {
            EditableMeshData local = owner.LocalData;
            int weldedCount = local.Weld.WeldedCount;
            int offset = aggregate.OwnerWeldedOffsets[owner.Id];
            if (panel.Reference == null || panel.Reference.Length != weldedCount)
                panel.Reference = new Vector3[weldedCount];
            Matrix4x4 toLocal = owner.EditToLocal;
            for (int w = 0; w < weldedCount; w++)
                panel.Reference[w] = toLocal.MultiplyPoint3x4(aggregate.WeldedPositions[offset + w]);
            Array.Copy(panel.Reference, local.WeldedPositions, weldedCount);
            for (int s = 0; s < local.VertexCount; s++)
                local.Positions[s] = panel.Reference[local.Weld.OriginalToWelded[s]];
            // The mirror just changed under this owner's BVH, and BVHTree holds its vertex
            // array by reference. Reached whenever the owner has no display positions:
            // a static participant, or skinned display switched off.
            local.MarkBVHDirty();
            panel.MirrorMeshVersion = aggregate.MeshVersion;
            // FINDING 7. The panel maps are built over THESE positions, and this is the only
            // place they change. Dropping the aggregate's derived maps when the AGGREGATE
            // residual test fails does not cover them: that test is asked over pooled positions
            // with the pooled tolerance (finding 17), and it can hold — a mirrored edit, say —
            // while this owner's own local pairing has moved underneath its own map. The cheap
            // honest rule is the one that matches where the data comes from: the local buffer was
            // just refilled, so the maps derived from it go. It costs a per-owner rebuild after
            // any committed geometry edit that a panel view then looks at; it costs nothing
            // during a weight stroke, because a weight stroke does not move MeshVersion.
            panel.X = null; panel.Y = null; panel.Z = null;
        }

        /// <summary>
        /// Inside a panel view, after the view's command loaded new positions into the aggregate
        /// (a shape switch, a discard, a reload after a shape command): refill the view's buffer
        /// from it, so the rest of the view and its end see what the aggregate holds. Without it
        /// the end of the view would find the buffer unchanged and the clean positions would be
        /// copied back from the target that was left.
        /// </summary>
        void RefillOwnerMirror()
        {
            if (!InOwnerContext) return;
            var owner = EditSet.Owners[FocusedOwnerId];
            var panel = _ownerPanels[owner.Id];
            FillOwnerMirror(owner, panel, EditSet.Data);
            // The view's maps were built over the buffer just replaced.
            SymmetryX = SymmetryAxisInUse(SymmetryAxis.X) ? panel.X ??= BuildOwnerSymmetryMap(SymmetryAxis.X) : null;
            SymmetryY = SymmetryAxisInUse(SymmetryAxis.Y) ? panel.Y ??= BuildOwnerSymmetryMap(SymmetryAxis.Y) : null;
            SymmetryZ = SymmetryAxisInUse(SymmetryAxis.Z) ? panel.Z ??= BuildOwnerSymmetryMap(SymmetryAxis.Z) : null;
        }

        void SyncOwnerContext()
        {
            if (!InOwnerContext) return;
            var owner = EditSet.Owners[FocusedOwnerId];
            bool changed = false;
            for (int w = 0; w < EditData.WeldedPositions.Length; w++)
                if (!EditData.WeldedPositions[w].Equals(_ownerContextReference[w])) { changed = true; break; }
            if (!changed) return;
            EditSet.Data.LoadOwnerWelded(owner.Id, EditData.WeldedPositions, owner.LocalToEdit);
            Array.Copy(EditData.WeldedPositions, _ownerContextReference, _ownerContextReference.Length);
            _ownerContextRefresh = true;
        }

        public void RunForOwner(int ownerId, Action action)
        {
            int previous = FocusedOwnerId;
            // A temporary command/panel view is not a user focus change. Its scope
            // invalidates rendering only when selection, weights or masks changed.
            FocusOwner(ownerId, false);
            try { using (UseOwnerContext()) action(); }
            finally { FocusOwner(previous, false); }
        }

        public float[] GetDisplayedGroupWeights()
        {
            if (InOwnerContext || EditSet.Owners.Count == 1) return VertexGroups?.ActiveGroup?.Weights;
            var weights = new float[EditSet.Data.Weld.WeldedCount];
            foreach (var owner in EditSet.Owners)
            {
                var source = owner.Groups.ActiveGroup?.Weights;
                if (source != null && owner.Visible) Array.Copy(source, 0, weights, EditSet.Data.OwnerWeldedOffsets[owner.Id], source.Length);
            }
            return weights;
        }

        sealed class ScopeEnd : IDisposable
        {
            Action _end;
            public ScopeEnd(Action end) { _end = end; }
            public void Dispose() { var end = _end; _end = null; end?.Invoke(); }
        }
    }
}
