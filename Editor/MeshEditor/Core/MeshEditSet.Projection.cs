using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    public sealed partial class MeshEditSet
    {
        public Vector3[] GetBasisPositionsSplit()
        {
            var positions = new Vector3[Data.VertexCount];
            foreach (var owner in _owners)
            {
                Vector3[] local = owner.Shapes.Basis.PositionsSplit;
                int offset = Data.OwnerSplitOffsets[owner.Id];
                for (int s = 0; s < local.Length; s++)
                    positions[offset + s] = owner.LocalToEdit.MultiplyPoint3x4(local[s]);
            }
            return positions;
        }

        /// <summary>
        /// One eligibility rule for vertex writes, the same for every kind of edit: the mesh's
        /// box, a hidden vertex (Docs/30), then its material limit (seam-safe; see
        /// <see cref="MeshEditOwner.ExclusiveMaterialScope"/>).
        /// </summary>
        public bool CanEditVertex(int weldedIndex)
        {
            if ((uint)weldedIndex >= (uint)Data.Weld.WeldedCount) return false;
            var owner = _owners[Data.WeldedOwners[weldedIndex]];
            if (!owner.Visible || !owner.Editable) return false;
            if (Hidden != null && Hidden.IsVertexHidden(weldedIndex)) return false;
            return InMaterialLimit(owner, weldedIndex - Data.OwnerWeldedOffsets[owner.Id]);
        }

        /// <summary>True when the vertex lies inside the owner's material limit (no limit: always).</summary>
        internal static bool InMaterialLimit(MeshEditOwner owner, int localWelded)
        {
            if (owner.MaterialScope.Count == 0) return true;
            int[] slots = owner.WeldedMaterialSlots[localWelded];
            bool any = false;
            foreach (int slot in slots)
            {
                bool included = owner.MaterialScope.Contains(slot);
                if (owner.ExclusiveMaterialScope && !included) return false;
                any |= included;
            }
            return any;
        }

        /// <summary>A missing selected mask blocks edits; it is not equivalent to no mask.</summary>
        public float ToolMaskWeight(int weldedIndex)
        {
            if (!CanEditVertex(weldedIndex)) return 0;
            var owner = _owners[Data.WeldedOwners[weldedIndex]];
            return MaskWeight(owner, owner.ToolMaskIndex,
                weldedIndex - Data.OwnerWeldedOffsets[owner.Id], owner.ToolMaskInvert);
        }

        static float MaskWeight(MeshEditOwner owner, int index, int localWelded, bool invert = false)
        {
            if (index == -1) return 1f;
            if (index < 0 || index >= owner.Groups.Groups.Count) return 0f;
            var group = owner.Groups.Groups[index];
            if (group.Type != VertexGroupType.Mask || group.Weights == null || localWelded >= group.Weights.Length) return 0f;
            float value = Mathf.Clamp01(group.Weights[localWelded]);
            return invert ? 1f - value : value;
        }

        /// <summary>
        /// May a weight brush or fill write this vertex? Only the mesh's box and its material
        /// limit apply. Masks do not: the tool mask limits geometry tools and the operations
        /// mask limits bulk weight operations, exactly as with a single mesh.
        /// </summary>
        internal bool WeightWriteAllowed(int ownerId, int localWelded) =>
            CanEditVertex(Data.OwnerWeldedOffsets[ownerId] + localWelded);

        /// <summary>Which mesh owns a split vertex of the aggregate.</summary>
        public int OwnerOfSplit(int splitIndex)
        {
            if ((uint)splitIndex >= (uint)Data.VertexCount) return -1;
            return Data.WeldedOwners[Data.Weld.OriginalToWelded[splitIndex]];
        }

        /// <summary>
        /// True when this owner's visible surface differs from its scattered edit positions.
        /// With no preview contribution and no preview mask the composite would reproduce what
        /// the scatter already wrote, so the whole build and upload can be skipped.
        /// </summary>
        internal bool NeedsComposite(MeshEditOwner owner)
        {
            if (owner.Shapes.Cursor.IsChannel && owner.PreviewMaskIndex != -1) return true;
            foreach (var item in owner.Preview)
            {
                if (!item.Value.Included || item.Value.Weight == 0) continue;
                if (owner.Shapes.Cursor.IsChannel && owner.Shapes.Cursor.Id == item.Key) continue;
                if (owner.Shapes.FindById(item.Key) == null) continue;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Build one owner's visible local buffer from the aggregate cursor and independent
        /// previews. This never changes a shape document or the aggregate editing positions.
        /// </summary>
        public Vector3[] BuildDisplayPositions(int ownerId)
        {
            var owner = _owners[ownerId];
            var local = Data.ExtractOwnerWelded(ownerId, owner.EditToLocal);
            // Reused per owner: this runs for every owner on every repaint and every apply,
            // and a fresh array here also re-strands the owner's BVH on a dead buffer.
            if (owner.DisplayScratchSplit == null || owner.DisplayScratchSplit.Length != owner.LocalData.VertexCount)
                owner.DisplayScratchSplit = new Vector3[owner.LocalData.VertexCount];
            var split = owner.DisplayScratchSplit;
            var weld = owner.LocalData.Weld;
            Vector3[] basis = owner.Shapes.GetEffectiveBasisSplit();
            for (int s = 0; s < split.Length; s++)
            {
                int w = weld.OriginalToWelded[s];
                // A mesh edits do not reach still shows its pending edits: frozen is not the
                // same as hidden.
                split[s] = local[w];
                if (owner.Shapes.Cursor.IsChannel && owner.PreviewMaskIndex != -1)
                    split[s] = basis[s] + (split[s] - basis[s]) * MaskWeight(owner, owner.PreviewMaskIndex, w);
            }
            foreach (var item in owner.Preview)
            {
                if (!item.Value.Included || item.Value.Weight == 0 ||
                    (owner.Shapes.Cursor.IsChannel && owner.Shapes.Cursor.Id == item.Key) ||
                    owner.Shapes.FindById(item.Key) == null) continue;
                Vector3[] delta = owner.Shapes.GetEffectiveSplitDelta(item.Key);
                if (delta == null) continue;
                float scale = item.Value.Weight / 100f;
                for (int s = 0; s < split.Length; s++)
                    split[s] += delta[s] * scale * MaskWeight(owner, owner.MixerMaskIndex, weld.OriginalToWelded[s], owner.MixerMaskInvert);
            }
            return split;
        }

        /// <summary>
        /// Scatter the aggregate without replacing any owner's vertex order or topology.
        /// Callers choose display composition explicitly. Persisted output uses BuildPersistMesh.
        /// </summary>
        /// <param name="scatterFirst">
        /// False when the caller has just scattered (the post-apply display hook). Repeating it
        /// would re-transform and re-upload every owner for nothing.
        /// </param>
        /// <returns>True when anything was written, so callers can skip dependent work.</returns>
        /// <param name="holdQuietComposites">
        /// During a drag of marked applies (2.0.87, Docs/35): a mesh whose composite is held
        /// (MeshEditOwner.CompositeHeld) keeps it without building it again. Its positions have not
        /// moved since it was built, and nothing else a composite reads (the preview weights, the
        /// masks, the shapes) can change while the mouse drags. On the owner's avatar this rebuilt
        /// every previewed mesh twice a frame, 13 ms, for a brush that touched one mesh.
        /// </param>
        public bool ApplyWorkingPositions(bool includePreview = true, bool scatterFirst = true, bool holdQuietComposites = false)
        {
            bool changed = false;
            // The brush's own apply already scattered at this version. A repaint arriving
            // behind it would otherwise redo the whole transform, upload and bounds pass.
            if (scatterFirst && Data.MeshVersion != _scatteredVersion)
            {
                Data.ApplyToMeshRaw(null);
                changed = true;
            }
            foreach (var owner in _owners)
            {
                if (includePreview && NeedsComposite(owner))
                {
                    if (holdQuietComposites && owner.CompositeHeld && owner.CompositeOnMesh && owner.LocalData.PositionsOverride != null)
                        continue;
                    Vector3[] display = BuildDisplayPositions(owner.Id);
                    // The composite is rebuilt on every call while a preview is live — every
                    // repaint and every press. Uploading it, refitting its tree and re-skinning a
                    // posed mesh are not repeated unless what it shows actually changed: comparing
                    // the positions needs no list of everything a preview depends on, so it cannot
                    // miss an input the way a version check could.
                    // Unchanged AND still on the mesh: a plain write since the last upload (the
                    // scatter after every apply) replaced it, and skipping then left the renderer
                    // without the preview until the composite next changed.
                    bool same = owner.CompositeOnMesh && owner.LocalData.PositionsOverride != null
                        && SamePositions(display, owner.DisplayPreviousSplit);
                    owner.LocalData.PositionsOverride = display;
                    owner.CompositeHeld = true;
                    if (same) continue;
                    if (owner.DisplayPreviousSplit == null || owner.DisplayPreviousSplit.Length != display.Length)
                        owner.DisplayPreviousSplit = new Vector3[display.Length];
                    Array.Copy(display, owner.DisplayPreviousSplit, display.Length);
                    owner.WorkingMesh.SetVertices(display);
                    owner.WorkingMesh.RecalculateBounds();
                    owner.CompositeOnMesh = true;
                    owner.ForgetUpload();   // S3: the mesh no longer holds the scatter's last upload
                    // The owner's BVH is built over the override; its contents just changed.
                    owner.LocalData.MarkBVHDirty();
                    // A posed mesh's provider skins the override, and nothing here moves the
                    // mesh version it watches, so tell it (a preview toggled with P on).
                    InvalidateProviderPositions(owner.Id);
                    CompositeGeneration++;
                    changed = true;
                }
                else if (owner.LocalData.PositionsOverride != null)
                {
                    // Dropping a composite changes the visible surface, so the mesh still needs
                    // the plain scattered positions written once: the split positions as the
                    // scatter left them. Not ApplyToMeshRaw, which expands the owner's WELDED copy
                    // again, and the scatter does not refresh that copy (above): inside a panel
                    // view it still held the target being left, so picking a shape that was
                    // previewed at 100 put the old target on the renderer while the wire showed
                    // the new one (the owner's report, 2.0.56).
                    owner.LocalData.PositionsOverride = null;
                    owner.LocalData.WritePositionsToMesh(owner.WorkingMesh, true);
                    owner.CompositeOnMesh = false;
                    owner.CompositeHeld = false;
                    owner.ForgetUpload();   // S3: written here, not by the scatter
                    owner.LocalData.MarkBVHDirty();
                    InvalidateProviderPositions(owner.Id);
                    CompositeGeneration++;
                    changed = true;
                }
            }
            return changed;
        }

        /// <summary>How many times a mesh's preview composite was uploaded or dropped. The picture's rest signature reads it.</summary>
        internal int CompositeGeneration { get; private set; }

        /// <summary>Exactly equal, component by component (Vector3's == is approximate).</summary>
        static bool SamePositions(Vector3[] a, Vector3[] b)
        {
            if (b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i].x != b[i].x || a[i].y != b[i].y || a[i].z != b[i].z) return false;
            return true;
        }

        void InvalidateProviderPositions(int ownerId)
        {
            if (_displayProviders.TryGetValue(ownerId, out var provider)) provider.InvalidatePositions();
        }

        // All existing sculpt/transform ApplyToMesh calls arrive here through the aggregate
        // buffer. Use its expanded split positions so partial apply retains its dirty semantics.
        void ScatterWorkingPositions(bool recalculateBounds)
        {
            foreach (var owner in _owners)
            {
                int splitStart = Data.OwnerSplitOffsets[owner.Id];
                int weldedStart = Data.OwnerWeldedOffsets[owner.Id];
                var local = owner.LocalData;
                int weldedCount = local.Weld.WeldedCount;
                MeshEditorCounters.ScatteredVertices += local.VertexCount;
                // An owner that defines the edit space needs no conversion at all. That is
                // every single-mesh session, where this used to cost a matrix multiply per
                // vertex on each partial apply — once per mouse-move during a drag.
                if (owner.EditToLocal.isIdentity)
                    Array.Copy(Data.Positions, splitStart, local.Positions, 0, local.VertexCount);
                else
                {
                    Matrix4x4 matrix = owner.EditToLocal;
                    for (int s = 0; s < local.VertexCount; s++)
                        local.Positions[s] = matrix.MultiplyPoint3x4(Data.Positions[splitStart + s]);
                }
                // owner.LocalData.WeldedPositions is deliberately not refreshed here. While the
                // aggregate is being edited the aggregate's own welded buffer is the authority,
                // and nothing reads the owner mirror; the only consumer is an owner-local panel
                // view, which refills it from the aggregate on entry. Maintaining it here cost
                // a second full transform pass per owner on every mouse-move.
                _ = weldedStart; _ = weldedCount;
                // Positions are already the scattered values; ApplyToMeshRaw would expand
                // welded to split again only to write back what is there.
                if (SpeedPaths.UploadMovedMeshesOnly && _owners.Count > 1)
                    WriteIfMoved(owner, recalculateBounds);
                else
                {
                    local.WritePositionsToMesh(owner.WorkingMesh, recalculateBounds);
                    MeshEditorCounters.MeshUploads++;
                    owner.ForgetUpload();
                }
                owner.CompositeOnMesh = false;
                owner.CompositeHeld = false;
                RecordScatter(owner);
            }
            _marking = false;
            _scatteredVersion = Data.MeshVersion;
        }

        /// <summary>The last scatter was a marked one (2.0.87): composites may be held (MeshEditOwner.CompositeHeld).</summary>
        bool _marking;

        static void RecordScatter(MeshEditOwner owner)
        {
            owner.ScatteredWith = owner.EditToLocal;
            owner.ScatteredLocalVersion = owner.LocalData.MeshVersion;
            owner.ScatteredValid = true;
        }

        // ── The marked scatter (2.0.87, Docs/35 A; SpeedPaths.ApplyMarkedOnly) ──
        //
        // EditableMeshData.ApplyMarkedToMesh's output. The full scatter above turns every split
        // vertex of every mesh into its mesh's space, compares every mesh with its last upload and
        // uploads the meshes that differ: 22 ms a tick on the owner's avatar, whatever the brush.
        // This turns only the marked vertices' copies, which leaves each mesh's array as the full
        // turn would while the mesh's matrix is the one its last scatter used and nothing else has
        // written the mesh's own data since (MeshEditOwner, THE LAST SCATTER); a mesh where either
        // fails takes the full turn. The upload decision is WriteIfMoved's, with its comparison and
        // its record narrowed to the marked copies where the record already matched the rest.

        List<int>[] _markedSplits = Array.Empty<List<int>>();

        void ScatterMarked(HashSet<int> marked, bool recalculateBounds)
        {
            int ownerCount = _owners.Count;
            if (_markedSplits.Length < ownerCount)
            {
                Array.Resize(ref _markedSplits, ownerCount);
                for (int o = 0; o < ownerCount; o++) _markedSplits[o] ??= new List<int>();
            }
            for (int o = 0; o < ownerCount; o++) _markedSplits[o].Clear();
            if (marked != null)
            {
                int[] owners = Data.WeldedOwners;
                int[][] toSplit = Data.Weld.WeldedToOriginal;
                foreach (int w in marked)
                {
                    List<int> list = _markedSplits[owners[w]];
                    int[] copies = toSplit[w];
                    for (int c = 0; c < copies.Length; c++) list.Add(copies[c]);
                }
            }

            foreach (var owner in _owners)
            {
                int splitStart = Data.OwnerSplitOffsets[owner.Id];
                var local = owner.LocalData;
                List<int> splits = _markedSplits[owner.Id];
                Matrix4x4 matrix = owner.EditToLocal;
                bool identity = matrix.isIdentity;
                bool kept = owner.ScatteredValid && owner.ScatteredLocalVersion == local.MeshVersion
                    && !VectorBits.Differ(owner.ScatteredWith, matrix);
                if (kept && splits.Count == 0 && owner.CompositeHeld && owner.CompositeOnMesh)
                {
                    // Nothing of this mesh moved, and its working mesh holds its preview composite:
                    // writing the plain positions over it, only for the display hook to build and
                    // upload the same composite again, is what the full scatter did. It stays.
                    RecordScatter(owner);
                    continue;
                }
                owner.CompositeHeld = false;
                MeshEditorCounters.ScatteredVertices += kept ? splits.Count : local.VertexCount;
                if (kept)
                {
                    for (int i = 0; i < splits.Count; i++)
                    {
                        int s = splits[i];
                        local.Positions[s - splitStart] = identity ? Data.Positions[s] : matrix.MultiplyPoint3x4(Data.Positions[s]);
                    }
                }
                else if (identity)
                    Array.Copy(Data.Positions, splitStart, local.Positions, 0, local.VertexCount);
                else
                {
                    for (int s = 0; s < local.VertexCount; s++)
                        local.Positions[s] = matrix.MultiplyPoint3x4(Data.Positions[splitStart + s]);
                }

                if (SpeedPaths.UploadMovedMeshesOnly && _owners.Count > 1)
                    WriteIfMoved(owner, recalculateBounds, kept ? splits : null, splitStart);
                else
                {
                    local.WritePositionsToMesh(owner.WorkingMesh, recalculateBounds);
                    MeshEditorCounters.MeshUploads++;
                    owner.ForgetUpload();
                }
                owner.CompositeOnMesh = false;
                RecordScatter(owner);
            }
            _marking = true;
            _scatteredVersion = Data.MeshVersion;
        }

        /// <summary>
        /// S3 (SpeedPaths.UploadMovedMeshesOnly), several meshes: the scatter's write of one
        /// mesh, without the upload when the mesh already holds exactly these positions. Every
        /// other effect of <see cref="EditableMeshData.WritePositionsToMesh"/> stays: the mesh's
        /// versions move as before, so its posed display refreshes on the same frames as before
        /// (its provider then finds nothing moved and skins nothing), and the bounds are
        /// recalculated when this write asks for it and the last upload left them.
        ///
        /// WHY THE MESH ENDS THE SAME. Skipped only when the record is trusted (MeshEditOwner, THE
        /// LAST UPLOAD: nothing else wrote the mesh since) and the positions equal the uploaded
        /// ones bit for bit, so <c>SetVertices</c> would write what is there. Unity's
        /// <c>SetVertices</c> leaves the bounds alone; <c>RecalculateBounds</c> over the same
        /// vertices gives the same box, so it runs only where it can change something.
        /// </summary>
        /// <param name="markedSplits">
        /// The marked scatter (2.0.87): the aggregate split indices it turned, when it turned only
        /// those, or null. Every other position is then the one the last scatter left, and that
        /// scatter left the record equal to the positions wherever the record was trusted, so only
        /// these can differ from it: they alone are compared, and on an upload they alone are
        /// copied into the record. An untrusted record is compared and copied whole, as before.
        /// </param>
        /// <param name="splitStart">The owner's first index in the aggregate split buffer.</param>
        void WriteIfMoved(MeshEditOwner owner, bool recalculateBounds, List<int> markedSplits = null, int splitStart = 0)
        {
            EditableMeshData local = owner.LocalData;
            Mesh mesh = owner.WorkingMesh;
            Vector3[] positions = local.Positions;
            bool trusted = owner.UploadValid && mesh != null && ReferenceEquals(owner.UploadedTo, mesh)
                && !owner.CompositeOnMesh
                && local.MeshVersion == owner.UploadedVersion
                && UnityEditor.EditorUtility.GetDirtyCount(mesh) == owner.UploadedDirtyCount
                && owner.UploadedPositions != null && owner.UploadedPositions.Length == positions.Length;
            bool narrow = trusted && markedSplits != null;
            bool same = trusted && (narrow
                ? SameBitsAt(positions, owner.UploadedPositions, markedSplits, splitStart)
                : SameBits(positions, owner.UploadedPositions));
            if (same)
            {
                local.WritePositionsToMesh(null, recalculateBounds);   // the versions and the dirty set, as the write
                if (recalculateBounds && owner.UploadedBoundsPending)
                {
                    mesh.RecalculateBounds();
                    owner.UploadedBoundsPending = false;
                }
                MeshEditorCounters.MeshUploadsSkipped++;
            }
            else
            {
                local.WritePositionsToMesh(mesh, recalculateBounds);
                MeshEditorCounters.MeshUploads++;
                if (narrow)
                {
                    for (int i = 0; i < markedSplits.Count; i++)
                    {
                        int s = markedSplits[i] - splitStart;
                        owner.UploadedPositions[s] = positions[s];
                    }
                }
                else
                {
                    if (owner.UploadedPositions == null || owner.UploadedPositions.Length != positions.Length)
                        owner.UploadedPositions = new Vector3[positions.Length];
                    Array.Copy(positions, owner.UploadedPositions, positions.Length);
                }
                owner.UploadedTo = mesh;
                owner.UploadedBoundsPending = !recalculateBounds;
                owner.UploadValid = mesh != null;
            }
            owner.UploadedVersion = local.MeshVersion;
            if (mesh != null) owner.UploadedDirtyCount = UnityEditor.EditorUtility.GetDirtyCount(mesh);
        }

        /// <summary>Every position the same bits (VectorBits); a NaN counts as moved.</summary>
        static bool SameBits(Vector3[] a, Vector3[] b)
        {
            for (int i = 0; i < a.Length; i++)
                if (VectorBits.Differ(a[i], b[i])) return false;
            return true;
        }

        /// <summary>The same rule at the given aggregate split indices only (less <paramref name="splitStart"/>).</summary>
        static bool SameBitsAt(Vector3[] a, Vector3[] b, List<int> splits, int splitStart)
        {
            for (int i = 0; i < splits.Count; i++)
            {
                int s = splits[i] - splitStart;
                if (VectorBits.Differ(a[s], b[s])) return false;
            }
            return true;
        }

        /// <summary>
        /// Rebuild the skin of every owner whose bone groups changed in a weight gesture that has
        /// since finished. Rebuilding is a full pass over the mesh and every bone group, so it
        /// runs once per stroke rather than per tick — the same point a single-mesh stroke commits.
        /// Anything that reads a working mesh's skin calls this first.
        /// </summary>
        /// <returns>True when at least one owner was rebuilt.</returns>
        internal bool FlushSkinSync()
        {
            bool any = false;
            foreach (var owner in _owners)
            {
                if (!owner.SkinSyncPending) continue;
                owner.SkinSyncPending = false;
                if (!(owner.Renderer is SkinnedMeshRenderer)) continue;
                MarkSkinWeightsChanged(owner.Id);
                owner.Groups.IsDirty = true;
                any = true;
            }
            return any;
        }

        /// <summary>Only an actual skin-weight operation opts an owner into weight projection.</summary>
        public void MarkSkinWeightsChanged(int ownerId)
        {
            var owner = _owners[ownerId];
            if (!(owner.Renderer is SkinnedMeshRenderer))
                throw new InvalidOperationException("This mesh has no skin-weight destination.");
            owner.SkinWeightsDirty = true;
            owner.Groups.SyncBoneGroupsToMesh(owner.WorkingMesh, owner.LocalData.Weld);
            if (_displayProviders.TryGetValue(ownerId, out var provider)) provider.InvalidateBoneWeights();
        }
    }
}
