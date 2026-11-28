using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.Shapes;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The session's shape side: the document, the cursor, and the bridge between the edit
    /// buffer and the document.
    ///
    /// The contract is simple. The edit buffer (<see cref="EditData"/>) always shows the
    /// cursor target. Before anything reads the document, <see cref="CaptureCursor"/> stores
    /// the buffer's difference from the basis into the cursor channel as its working delta.
    /// After anything changes the document, <see cref="AfterDocumentChanged"/> re-projects the
    /// frames onto the working mesh and reloads the cursor into the buffer. Nothing else
    /// writes blendshape data anywhere.
    /// </summary>
    public partial class MeshEditorSession
    {
        /// <summary>Sentinel for <see cref="SwitchBlendShape"/>: edit the basis.</summary>
        public const int BasisTarget = -1;

        /// <summary>The single source of truth for blendshapes in this session.</summary>
        public ShapeDocument Shapes { get; private set; }

        /// <summary>Committed state at the last save (or at Enter). Changes are measured against it.</summary>
        public ShapeSnapshot ShapeBaseline { get; private set; }

        public ShapeCursor Cursor => Shapes != null ? Shapes.Cursor : ShapeCursor.Basis;

        /// <summary>The channel under the cursor, or null when the cursor is on the basis.</summary>
        public ShapeChannel CursorChannel => Cursor.IsChannel ? Shapes?.FindById(Cursor.Id) : null;

        /// <summary>
        /// True when this shape was added this session and is still empty. Saving leaves such a
        /// shape out unless its row in the exit review is ticked: it is what pressing Tab leaves
        /// behind when nothing was sculpted.
        /// </summary>
        public bool IsEmptyNewShape(ShapeId id)
        {
            ShapeChannel c = Shapes?.FindById(id);
            if (c == null || ShapeBaseline == null || ShapeBaseline.Contains(id) || !c.IsEmpty) return false;
            // The sculpt of the shape being edited only reaches the channel when the cursor is
            // captured, so ask the edit buffer directly for that one.
            bool sculpting = Cursor.IsChannel && Cursor.Id == id;
            return sculpting ? !IsCursorDirty() : !c.Dirty;
        }

        // ──────────────────────────────────────────────────
        // Facade used by toolbars, shortcuts, and the window
        // ──────────────────────────────────────────────────

        public EditingMode Mode => CursorChannel == null ? EditingMode.ModifyBaseMesh : EditingMode.ModifyBlendShape;

        /// <summary>Mesh index of the cursor shape; -1 for the basis.</summary>
        public int ActiveBlendShapeIndex
        {
            get
            {
                ShapeChannel c = CursorChannel;
                return c == null ? -1 : MeshIndexOf(c.Id);
            }
        }

        /// <summary>Name of the cursor shape; null for the basis.</summary>
        public string ActiveBlendShapeName => CursorChannel?.Name;

        /// <summary>True when the shape stack differs structurally from the baseline (add, remove, rename, basis).</summary>
        public bool MeshStructureDirty
        {
            get
            {
                if (Shapes == null) return false;
                foreach (ShapeChange c in ShapeChangeLog.Diff(Shapes, ShapeBaseline))
                {
                    if (c.Kind == ShapeChangeKind.Added || c.Kind == ShapeChangeKind.Removed
                        || c.Kind == ShapeChangeKind.Renamed || c.Kind == ShapeChangeKind.Reordered)
                        return true;
                    if (c.Kind == ShapeChangeKind.BasisChanged && Shapes.Basis.Version != ShapeBaseline.BasisVersion)
                        return true;
                }
                return false;
            }
        }

        // ──────────────────────────────────────────────────
        // Mesh index <-> id (every channel is projected onto the working mesh, in order)
        // ──────────────────────────────────────────────────

        public int MeshIndexOf(ShapeId id) => Shapes?.IndexOf(id) ?? -1;

        public ShapeId IdAtMeshIndex(int meshIndex) => Shapes?.IdAt(meshIndex) ?? ShapeId.None;

        /// <summary>Resolve a <see cref="SwitchBlendShape"/> target (the basis sentinel or a mesh index) to a cursor.</summary>
        public ShapeCursor CursorForTarget(int target)
        {
            if (target == BasisTarget) return ShapeCursor.Basis;
            ShapeId id = IdAtMeshIndex(target);
            return id.IsValid ? ShapeCursor.Channel(id) : ShapeCursor.Basis;
        }

        // ──────────────────────────────────────────────────
        // Cursor: capture and load
        // ──────────────────────────────────────────────────

        /// <summary>
        /// Store the edit buffer's current state into the cursor target as its working delta.
        /// Cheap (one array subtraction). Called before every document read or command.
        /// </summary>
        internal void CaptureCursor()
        {
            if (Shapes != null && EditData != null) { SyncOwnerContext(); EditSet.CaptureAllCursors(); }
        }

        /// <summary>
        /// Fill the edit buffer with the cursor target: effective basis, plus the channel's
        /// effective delta when the cursor is on a channel. Also resets the clean positions
        /// the Erase brush returns to.
        /// </summary>
        void LoadCursor(ShapeCursor cursor)
        {
            if (Shapes == null || EditData == null) return;

            EditSet.LoadCursor(FocusedOwnerId);
            if (InOwnerContext)
            {
                // Inside a panel view EditData is this mesh's own copy, made from the aggregate
                // when the view opened, so it still holds the target being left. The aggregate
                // writes every renderer; the copy is then refilled from it. Applying the copy
                // instead put the old target back on the renderer, so a shape picked from the
                // shape list seemed not to change (the owner's report of 2026-10-09).
                EditSet.ApplyWorkingPositions();
                RefillOwnerMirror();
            }
            else EditData.ApplyToMesh(ActiveMesh);
            EditData.MarkBVHDirty();

            if (_cleanPositions == null || _cleanPositions.Length != EditData.VertexCount)
                _cleanPositions = new Vector3[EditData.VertexCount];
            int offset = InOwnerContext ? 0 : EditData.OwnerSplitOffsets[FocusedOwnerId];
            int count = InOwnerContext ? EditData.VertexCount : EditData.OwnerSplitOffsets[FocusedOwnerId + 1] - offset;
            Array.Copy(EditData.Positions, offset, _cleanPositions, offset, count);
            NoteCleanWritten();

            Proportional?.MarkDirty();
            ConfigureSmrWeightsForEdit();
        }

        /// <summary>Move the cursor. <paramref name="target"/> is a mesh index or one of the sentinels.</summary>
        public void SwitchBlendShape(int target, string name)
        {
            SwitchTo(CursorForTarget(target));
        }

        public void SwitchTo(ShapeCursor cursor)
        {
            if (Shapes == null || EditData == null) return;
            if (cursor.IsChannel && Shapes.FindById(cursor.Id) == null) cursor = ShapeCursor.Basis;

            CaptureCursor();
            Shapes.Cursor = cursor;
            LoadCursor(cursor);

            if (EditSet.Owners.Count == 1) Selection.ResetForContextSwitch();
            OnMeshModified?.Invoke();
            RequestCursorSync(FocusedOwnerId, cursor);
        }

        // ──────────────────────────────────────────────────
        // Creating shapes
        // ──────────────────────────────────────────────────

        /// <summary>Add an empty shape to the mesh and put the cursor on it. Returns its mesh index.</summary>
        public int CreateEmptyBlendShape(string suggestedName)
        {
            if (Shapes == null) return -1;
            string name = string.IsNullOrWhiteSpace(suggestedName) ? GenerateNewShapeName() : suggestedName;
            ShapeId id = RunShapeCommand(() => ShapeCommands.AddEmpty(Shapes, name), reloadCursor: false);
            SwitchTo(ShapeCursor.Channel(id));
            return MeshIndexOf(id);
        }

        /// <summary>
        /// The first "<paramref name="baseName"/>", "<paramref name="baseName"/> 1", … that no
        /// mesh of the set already has. Pressing Tab starts every mesh on a new shape, so that
        /// shape must carry one name across the whole set: a per-mesh name would make the
        /// by-name target sync and the batch rename skip the meshes whose name differs.
        /// </summary>
        internal static string FirstFreeShapeName(IReadOnlyList<MeshEditOwner> owners, string baseName)
        {
            string wanted = string.IsNullOrWhiteSpace(baseName) ? "New Shape" : baseName.Trim();
            for (int n = 0; n < 10000; n++)
            {
                string candidate = n == 0 ? wanted : $"{wanted} {n}";
                bool free = true;
                foreach (MeshEditOwner owner in owners)
                    if (owner.Shapes.ContainsName(candidate)) { free = false; break; }
                if (free) return candidate;
            }
            return $"{wanted} {Guid.NewGuid():N}";
        }

        /// <summary>
        /// One empty shape per mesh, all under the same free name, and every mesh's cursor moved
        /// onto it. This is what pressing Tab starts with. The shape is a normal shape: it has a
        /// preview, a slider and the full row menu. What stays special is that saving leaves it
        /// out while it is still empty, unless the exit review keeps it.
        /// Returns the first mesh's new shape.
        /// </summary>
        internal ShapeId CreateEntryShapes(string baseName)
        {
            string name = FirstFreeShapeName(EditSet.Owners, baseName);
            ShapeId first = RunShapeCommand(() => ShapeCommands.AddEmpty(Shapes, name), reloadCursor: false);
            for (int ownerId = 1; ownerId < EditSet.Owners.Count; ownerId++)
                RunForOwner(ownerId, () =>
                {
                    ShapeId id = RunShapeCommand(() => ShapeCommands.AddEmpty(Shapes, name), reloadCursor: false);
                    SwitchTo(ShapeCursor.Channel(id));
                });
            return first;
        }

        /// <summary>First unused "New Shape" name against a mesh's existing blendshape names.</summary>
        public static string GenerateNewShapeName(Mesh mesh)
        {
            const string baseName = "New Shape";
            if (mesh == null || mesh.GetBlendShapeIndex(baseName) < 0) return baseName;
            for (int i = 1; i < 10000; i++)
            {
                string candidate = $"{baseName} {i}";
                if (mesh.GetBlendShapeIndex(candidate) < 0) return candidate;
            }
            return $"{baseName} {Guid.NewGuid():N}";
        }

        /// <summary>"New Shape", "New Shape 1", "New Shape 2", …, first unused.</summary>
        public string GenerateNewShapeName()
        {
            const string baseName = "New Shape";
            if (Shapes == null || !Shapes.ContainsName(baseName)) return baseName;
            for (int i = 1; i < 10000; i++)
            {
                string candidate = $"{baseName} {i}";
                if (!Shapes.ContainsName(candidate)) return candidate;
            }
            return $"{baseName} {Guid.NewGuid():N}";
        }

        // ──────────────────────────────────────────────────
        // Dirty state and per-shape discard
        // ──────────────────────────────────────────────────

        /// <summary>
        /// True when the edit buffer differs from what the cursor target has committed.
        ///
        /// Read in place, nothing copied (2.0.89). The Geometry Editor window asks this for the
        /// edited row on every layout and every repaint; it used to copy the mesh's positions, the
        /// basis and the shape's committed delta first (three arrays of the mesh's size, about
        /// 2.5 MB a call on the Trousers), and that garbage made the editor collect it again and
        /// again: the owner's stall between strokes. Each term is worked out as the copies held it,
        /// in the same order, so the answer is the same to the bit.
        /// </summary>
        public bool IsCursorDirty()
        {
            if (Shapes == null || EditData == null) return false;
            Vector3[] positions;
            int start, n;
            Matrix4x4 toLocal = Matrix4x4.identity;
            bool aggregate = !InOwnerContext;
            if (aggregate)
            {
                EditableMeshData data = EditSet.Data;
                if (data.OwnerWeldedOffsets == null || FocusedOwnerId < 0 || FocusedOwnerId >= data.OwnerWeldedOffsets.Length - 1)
                    throw new ArgumentOutOfRangeException(nameof(FocusedOwnerId));
                positions = data.WeldedPositions;
                start = data.OwnerWeldedOffsets[FocusedOwnerId];
                n = data.OwnerWeldedOffsets[FocusedOwnerId + 1] - start;
                toLocal = EditSet.Owners[FocusedOwnerId].EditToLocal;
            }
            else
            {
                positions = EditData.WeldedPositions;
                start = 0;
                n = positions.Length;
            }

            Vector3[] basis = Shapes.BasisWelded;
            if (Cursor.IsBasis)
            {
                for (int w = 0; w < n; w++)
                {
                    Vector3 local = aggregate ? toLocal.MultiplyPoint3x4(positions[start + w]) : positions[w];
                    if ((local - basis[w]).sqrMagnitude > 1e-10f) return true;
                }
                return false;
            }

            ShapeChannel c = CursorChannel;
            if (c == null) return false;
            // ShapeDocument.GetEffectiveBasisWelded: the basis plus its working delta, when it has one.
            Vector3[] working = Shapes.Basis.WorkingWeldedDelta;
            bool withWorking = working != null && working.Length == basis.Length;
            // ShapeDocument.GetCommittedWeldedDelta: each welded vertex's first copy of the final frame, else zero.
            Vector3[] split = Shapes.GetCommittedSplitDelta(c.Id);
            WeldMap weld = Shapes.Weld;
            for (int w = 0; w < n; w++)
            {
                Vector3 local = aggregate ? toLocal.MultiplyPoint3x4(positions[start + w]) : positions[w];
                Vector3 effectiveBasis = basis[w];
                if (withWorking) effectiveBasis += working[w];
                Vector3 committed = Vector3.zero;
                if (split != null && weld != null)
                {
                    int[] copies = weld.WeldedToOriginal[w];
                    if (copies != null && copies.Length > 0 && copies[0] < split.Length) committed = split[copies[0]];
                }
                if ((local - effectiveBasis - committed).sqrMagnitude > 1e-10f) return true;
            }
            return false;
        }

        /// <summary>Unsaved edits on a target (mesh index or the basis sentinel)? The cursor target is checked live.</summary>
        public bool IsShapeDirty(int target)
        {
            ShapeCursor cursor = CursorForTarget(target);
            if (cursor == Cursor) return IsCursorDirty();
            if (cursor.IsBasis) return Shapes != null && Shapes.Basis.HasWorkingDelta;
            ShapeChannel c = Shapes?.FindById(cursor.Id);
            return c != null && c.Dirty;
        }

        public bool IsShapeDirty(ShapeId id)
        {
            if (Cursor.IsChannel && Cursor.Id == id) return IsCursorDirty();
            ShapeChannel c = Shapes?.FindById(id);
            return c != null && c.Dirty;
        }

        /// <summary>
        /// Removes the shapes of the mesh in view that were added this session and are still
        /// empty, except the ones named in <paramref name="keep"/>. Every path that writes a
        /// mesh calls this first: such a shape was never on the mesh, and only the exit review
        /// can decide to keep one. Returns how many were removed.
        /// </summary>
        internal int DropEmptyNewShapes(ICollection<ShapeId> keep = null)
        {
            if (Shapes == null || ShapeBaseline == null) return 0;
            // An uncaptured sculpt still lives in the edit buffer; without this the shape being
            // worked on would look empty and be dropped.
            CaptureCursor();
            int removed = 0;
            for (int i = Shapes.Channels.Count - 1; i >= 0; i--)
            {
                ShapeChannel c = Shapes.Channels[i];
                if (keep != null && keep.Contains(c.Id)) continue;
                if (!IsEmptyNewShape(c.Id)) continue;
                if (ShapeCommands.Delete(Shapes, c.Id)) removed++;
            }
            return removed;
        }

        /// <summary>Drop the unsaved edits of a target (mesh index or the basis sentinel).</summary>
        public void DiscardShapeChanges(int target)
        {
            if (Shapes == null) return;
            ShapeCursor cursor = CursorForTarget(target);
            bool isCursor = cursor == Cursor;

            if (cursor.IsBasis)
            {
                ShapeCommands.ClearBasisWorkingDelta(Shapes);
            }
            else
            {
                ShapeChannel c = Shapes.FindById(cursor.Id);
                if (c == null) return;
                ShapeCommands.ClearWorkingDelta(Shapes, c.Id);
            }

            if (isCursor) LoadCursor(Cursor);
            // The undo steps go with the edits they would bring back (2.0.77, the owner's call), as
            // they do at a save: a discard is not an undo step, and the memory is let go.
            ClearHistory();
            RebuildDisplayComposite();
            OnMeshModified?.Invoke();
        }

        // ──────────────────────────────────────────────────
        // Reads used by tools, the composite, and tests
        // ──────────────────────────────────────────────────

        /// <summary>Committed basis positions (split space). Do not modify.</summary>
        public Vector3[] GetBasisPositionsSplit() => InOwnerContext ? Shapes?.Basis.PositionsSplit : EditSet?.GetBasisPositionsSplit();

        /// <summary>Committed basis normals (split space). Do not modify.</summary>
        public Vector3[] GetBasisNormalsSplit() => Shapes?.Basis.NormalsSplit;

        /// <summary>
        /// The shape's delta as the user sees it (split space): the live edit buffer for the
        /// cursor shape, the working delta for shapes edited earlier this session, otherwise
        /// the committed frame.
        /// </summary>
        public Vector3[] GetFinalSplitShapeDelta(int meshIndex)
        {
            ShapeId id = IdAtMeshIndex(meshIndex);
            if (!id.IsValid) return null;
            if (Cursor.IsChannel && Cursor.Id == id && EditData != null)
            {
                Vector3[] effectiveBasis = Shapes.GetEffectiveBasisWelded();
                var owner = EditSet.Owners[FocusedOwnerId];
                Vector3[] local = InOwnerContext ? EditData.WeldedPositions : EditSet.Data.ExtractOwnerWelded(FocusedOwnerId, owner.EditToLocal);
                int n = local.Length;
                var welded = new Vector3[n];
                for (int w = 0; w < n; w++) welded[w] = local[w] - effectiveBasis[w];
                return ShapeDocument.ExpandWeldedToSplit(welded, Shapes.Weld, Shapes.SplitCount);
            }
            return Shapes.GetEffectiveSplitDelta(id);
        }

        /// <summary>Every difference between the document (cursor included) and the baseline.</summary>
        public List<ShapeChange> GetShapeChanges()
        {
            CaptureCursor();
            return ShapeChangeLog.Diff(Shapes, ShapeBaseline);
        }

        // ──────────────────────────────────────────────────
        // Command funnel
        // ──────────────────────────────────────────────────

        /// <summary>
        /// Run a document command with the session bookkeeping around it: capture the cursor
        /// first, then re-project and reload afterwards. Every structural change goes through
        /// here.
        /// </summary>
        public T RunShapeCommand<T>(Func<T> command, bool reloadCursor = true)
        {
            if (EditSet.Owners.Count > 1 && !InOwnerContext) { using (UseOwnerContext()) return RunShapeCommand(command, reloadCursor); }
            if (Shapes == null) throw new InvalidOperationException("No shape document.");
            CaptureCursor();
            T result = command();
            AfterDocumentChanged(reloadCursor);
            return result;
        }

        public void RunShapeCommand(Action command, bool reloadCursor = true)
        {
            RunShapeCommand(() => { command(); return true; }, reloadCursor);
        }

        /// <summary>Re-project the document onto the working mesh and refresh everything derived from it.</summary>
        internal void AfterDocumentChanged(bool reloadCursor)
        {
            if (Shapes == null) return;

            if (Cursor.IsChannel && Shapes.FindById(Cursor.Id) == null)
                Shapes.Cursor = ShapeCursor.Basis;

            EditSet.RefreshOwnerShapes(FocusedOwnerId, reloadCursor: false);

            if (reloadCursor)
                LoadCursor(Cursor);

            PruneHistory();
            RebuildDisplayComposite();
            OnMeshModified?.Invoke();
        }

    }
}
