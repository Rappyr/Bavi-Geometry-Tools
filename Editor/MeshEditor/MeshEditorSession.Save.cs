using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.UI;
using BaviGeometry.Shapes;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The exit and save flow. Saving is: decide what to keep, commit it into the document,
    /// build a clean mesh from the document, write it. The working mesh is never saved.
    /// </summary>
    public partial class MeshEditorSession
    {
        /// <summary>
        /// True when the shapes are in a different order than the saved mesh has them. The order
        /// is written with every save, but on its own it produces no row, so it needs asking for
        /// separately or moving a shape and leaving would lose the move.
        /// </summary>
        internal bool OrderChanged =>
            Shapes != null && ShapeBaseline != null && ShapeChangeLog.OrderOfSurvivorsDiffers(Shapes, ShapeBaseline);

        /// <summary>Anything unsaved: shape edits, structure, basis, vertex groups, or history.</summary>
        public bool HasUnsavedChanges()
        {
            if (EditSet.Owners.Count > 1 && !InOwnerContext) {
                bool dirty = false;
                foreach (var owner in EditSet.Owners) RunForOwner(owner.Id, () => dirty |= HasUnsavedChanges());
                return dirty;
            }
            // A shape added this session and still empty is not something to save on its own.
            if (Shapes != null && (IsCursorDirty() || ShapeChangeLog.HasChangesToSave(Shapes, ShapeBaseline) || OrderChanged))
                return true;
            if (VertexGroups != null && VertexGroups.IsDirty)
                return true;
            if (ComputeVertexGroupChanges().Count > 0)
                return true;
            // A topology operation is a change of its own, also when it is the only one (Docs/24, rule 9).
            if (TopologyChanged)
                return true;
            return _undoStack.Count > 0;
        }

        /// <summary>The mesh in view has topology operations not yet written (Docs/24, rule 9).</summary>
        internal bool TopologyChanged => EditSet != null && EditSet.Owners[FocusedOwnerId].TopologyChanged;

        /// <summary>The Geometry lines of the review for the mesh in view: one per operation not yet written, oldest first.</summary>
        internal List<string> GeometryLines() => EditSet == null ? new List<string>() : GeometryLinesOf(EditSet.Owners[FocusedOwnerId]);

        /// <summary>The Geometry lines of one mesh: "Shirt: Delete Faces -1,234 faces, -640 vertices", oldest first.</summary>
        internal static List<string> GeometryLinesOf(MeshEditOwner owner)
        {
            var lines = new List<string>();
            foreach (TopologyOperationRecord record in owner.UnsavedOperations)
                lines.Add((owner.Renderer != null ? owner.Renderer.name + ": " : "") + record.ReviewLine());
            return lines;
        }

        /// <summary>
        /// Exit with an unsaved-changes guard. Shows the save dialog when needed. Returns true
        /// when the session ended (saved or discarded), false when the user cancelled.
        /// </summary>
        public static bool RequestExit()
        {
            if (_instance == null) return true;
            MeshEditorSession s = _instance;
            if (s.EditSet.Owners.Count > 1) return s.RequestExitSet();

            List<ShapeChange> shapeChanges = s.GetShapeChanges();
            List<VertexGroupChange> vertexGroupChanges = s.ComputeVertexGroupChanges();
            bool dirtyGroups = vertexGroupChanges.Count > 0 || (s.VertexGroups != null && s.VertexGroups.IsDirty);

            List<SaveDialogRow> rows = SaveDialogRowBuilder.Build(s.Shapes, s.ShapeBaseline, shapeChanges);
            // A topology operation counts, also when it is the only change (Docs/24, rule 9): leaving
            // without the review would put the origin mesh back and lose it without a question.
            if (!SaveDialogRowBuilder.HasAnythingToSave(rows) && !dirtyGroups && !s.OrderChanged && !s.TopologyChanged)
            {
                s.Log?.Line("exit: nothing unsaved");
                Exit();
                return true;
            }

            SaveChangesResult result = null;
            // The mesh's family (its header and Geometry rows) and the files the save would create (Docs/24).
            SaveReview review = s.BuildReview(rows, vertexGroupChanges, MeshOutputFolder.ForSaving);
            SaveChangesDialog.Show(rows, dirtyGroups, vertexGroupChanges, r => { result = r; }, review);
            s.Log?.Line($"exit requested: {rows.Count} shape row(s), {vertexGroupChanges.Count} vertex-group change(s), " +
                        $"{review.Families.Count} mesh(es) in the review, " +
                        $"choice={(result == null ? "Cancel" : result.Choice.ToString())}" +
                        (result != null && result.LeftAsItWas.Count > 0 ? $", {result.LeftAsItWas.Count} left as it was" : ""));

            if (result == null || result.Choice == SaveChangesChoice.Cancel)
                return false;

            if (result.Choice == SaveChangesChoice.DiscardAll)
            {
                Exit();
                return true;
            }

            // The project's output folder (Docs/24, D7), or null for next to the mesh.
            if (!s.ApplySaveSelection(result, rows, vertexGroupChanges, MeshOutputFolder.ForSaving))
            {
                // Say so: the review closed, and without this the user saw nothing happen.
                EditorUtility.DisplayDialog("Mesh Editor", s.SaveFailureDialogText(), "OK");
                return false;
            }

            Exit();
            return true;
        }

        /// <summary>
        /// Why the last save from the exit review stopped, in plain words, with every file it had
        /// already written; null after a save that wrote everything. The exit review's failure
        /// dialog shows it (<see cref="SaveFailureDialogText"/>).
        /// </summary>
        internal string LastSaveFailure { get; set; }

        /// <summary>The failure dialog's text: why the save stopped, what reached the disk, and that edit mode stayed open.</summary>
        internal string SaveFailureDialogText() =>
            (string.IsNullOrEmpty(LastSaveFailure) ? "Saving stopped." : LastSaveFailure) +
            "\n\nEdit mode stayed open, so nothing is lost. No file was overwritten or deleted, and the scene was not changed. " +
            "The Console has the details.";

        /// <summary>
        /// Apply the user's ticks (see <see cref="ApplySaveDecisions"/>), then write whatever
        /// needs writing. Returns false when a write was needed and failed, or when a decision
        /// could not be applied; the session then stays open and the Console says why.
        ///
        /// A kept vertex-group change writes a new version too: groups belong to a version, in a
        /// group file its record names (Docs/24, group files schema 2). Until 2.0.30 a groups-only
        /// change rewrote the lineage's shared file next to the original mesh instead.
        /// </summary>
        internal bool ApplySaveSelection(SaveChangesResult result, List<SaveDialogRow> rows,
            List<VertexGroupChange> vertexGroupChanges, string overrideFolder)
        {
            LastSaveFailure = null;
            // "Leave as it was" (Docs/24, the exit review): nothing of the mesh is written, and the
            // exit puts the mesh it had back on its renderer.
            MeshEditOwner focused = EditSet.Owners[FocusedOwnerId];
            if (result.LeftAsItWas != null && result.LeftAsItWas.Contains(focused.FamilyParentId))
            {
                Log?.Line($"save decision: {OwnerName(focused)} left as it was; nothing of it is written");
                return true;
            }
            bool meshChanged, groupsKept;
            try
            {
                (meshChanged, groupsKept) = ApplySaveDecisions(result, rows, vertexGroupChanges);
            }
            catch (InvalidOperationException e)
            {
                LastSaveFailure = "The save stopped before anything was written: " + e.Message;
                Debug.LogError("[Mesh Editor] " + LastSaveFailure);
                Log?.Line("save stopped: " + e.Message);
                return false;
            }

            if (meshChanged || groupsKept)
            {
                string path = MeshEditorPersistence.WriteVersion(this, overrideFolder);
                if (string.IsNullOrEmpty(path))
                    return false;
                ResetAfterSave();
            }

            return true;
        }

        /// <summary>
        /// The in-memory half of saving: revert unticked rows to the baseline, commit ticked
        /// rows, apply vertex-group reverts, strip empties if asked. Returns whether the mesh
        /// asset needs writing and whether any vertex-group change was kept. No disk access,
        /// so tests can drive it directly.
        /// </summary>
        internal (bool meshChanged, bool groupsKept) ApplySaveDecisions(SaveChangesResult result,
            List<SaveDialogRow> rows, List<VertexGroupChange> vertexGroupChanges)
        {
            CaptureCursor();
            rows ??= new List<SaveDialogRow>();
            vertexGroupChanges ??= new List<VertexGroupChange>();

            if (Log != null && Log.IsWriting)
            {
                foreach (SaveDialogRow row in rows)
                {
                    bool keepRow = row.Kind == SaveRowKind.BaseMesh ? !result.RevertBasis : !result.RevertedShapes.Contains(row.Id);
                    string renamed = row.RenamedFrom != null ? " (was " + row.RenamedFrom + ")" : "";
                    Log.Line($"save decision: {row.Kind} {row.DisplayName}{renamed} -> {(keepRow ? "keep" : "revert")}");
                }
                Log.Line($"save decision: vertex groups -> {(result.SaveVertexGroups ? "keep" : "revert")}, " +
                         $"strip empty shapes = {result.StripEmptyBlendShapes}");
            }

            // 1. Reverts first (they need the baseline), then commits.
            foreach (SaveDialogRow row in rows)
            {
                bool keep = row.Kind == SaveRowKind.BaseMesh ? !result.RevertBasis : !result.RevertedShapes.Contains(row.Id);
                if (keep) continue;
                RevertRow(row);
            }

            if (!result.RevertBasis)
                ShapeCommands.CommitBasisWorking(Shapes);

            foreach (SaveDialogRow row in rows)
            {
                if (row.Kind == SaveRowKind.BaseMesh || row.Kind == SaveRowKind.Removed) continue;
                if (result.RevertedShapes.Contains(row.Id)) continue;
                if (Shapes.FindById(row.Id) != null)
                    ShapeCommands.CommitWorking(Shapes, row.Id);
            }

            // The edit buffer still holds the sculpt the reverts above took out of the document,
            // and the drop below captures the cursor. Reload the buffer first, or that capture
            // puts the reverted sculpt back and the mesh is written after the user said no.
            AfterDocumentChanged(reloadCursor: true);

            // A shape added this session and still empty is dropped, not saved as an empty
            // shape, unless its row was ticked to keep it. A new shape whose sculpt committed to
            // nothing counts as ticked too: its row was ticked, it just was not empty back then.
            var keepEmpty = new HashSet<ShapeId>(result.KeptEmptyShapes);
            foreach (SaveDialogRow row in rows)
                if (row.Kind == SaveRowKind.NewBaked && !row.IsEmptyAddition && !result.RevertedShapes.Contains(row.Id))
                    keepEmpty.Add(row.Id);
            DropEmptyNewShapes(keepEmpty);

            // 2. Vertex groups.
            if (!result.SaveVertexGroups)
            {
                result.VertexGroupChangesToRevert ??= new HashSet<VertexGroupChange>();
                foreach (VertexGroupChange change in vertexGroupChanges)
                    result.VertexGroupChangesToRevert.Add(change);
            }
            if (result.VertexGroupChangesToRevert != null && result.VertexGroupChangesToRevert.Count > 0)
                ApplyVertexGroupReversions(result.VertexGroupChangesToRevert);

            // Only shapes the mesh already had: a new empty shape is the review's decision, above.
            int strippedCount = result.StripEmptyBlendShapes ? ShapeCommands.StripEmpty(Shapes, ShapeBaseline).Count : 0;
            // A new mesh's shapes that move none of its vertices (2.0.93; set per mesh by the batch save).
            if (result.StripEmptyOnNewMeshes && EditSet != null && EditSet.Owners[FocusedOwnerId].WritesNewLineage)
                strippedCount += ShapeCommands.StripAllEmpty(Shapes).Count;

            AfterDocumentChanged(reloadCursor: true);

            // 3. What needs writing?
            bool groupsKept = false, bonesKept = false;
            foreach (VertexGroupChange change in vertexGroupChanges)
            {
                if (result.VertexGroupChangesToRevert != null && result.VertexGroupChangesToRevert.Contains(change)) continue;
                groupsKept = true;
                if (change.Kind == VertexGroupChangeKind.BoneWeightsChanged) bonesKept = true;
            }

            // A topology operation alone needs a version (Docs/24, rule 9): the triangles changed.
            bool meshChanged = ShapeChangeLog.HasChanges(Shapes, ShapeBaseline) || OrderChanged || bonesKept || strippedCount > 0
                || TopologyChanged;
            Log?.Line($"save decisions applied: meshChanged={meshChanged} groupsKept={groupsKept} strippedEmpty={strippedCount}");
            return (meshChanged, groupsKept);
        }

        void RevertRow(SaveDialogRow row)
        {
            switch (row.Kind)
            {
                case SaveRowKind.BaseMesh:
                    // A revert that cannot happen must stop the save: writing the unreverted basis
                    // after the user unticked it would be a silent loss (Docs/24, silent drops).
                    if (!ShapeCommands.RevertBasis(Shapes, ShapeBaseline))
                        throw new InvalidOperationException("the basis could not be put back: the session has no baseline to revert to.");
                    break;
                case SaveRowKind.Removed:
                    ShapeCommands.RestoreRemoved(Shapes, ShapeBaseline, row.Id);
                    break;
                case SaveRowKind.NewBaked:
                    ShapeCommands.Delete(Shapes, row.Id);
                    break;
                case SaveRowKind.Existing:
                default:
                    ShapeCommands.RevertChannel(Shapes, ShapeBaseline, row.Id);
                    break;
            }
        }

        /// <summary>
        /// A clean mesh built from the document's committed state: the basis as vertices, the
        /// committed frames as blendshapes, everything else copied from the working mesh
        /// (bone weights, UVs, bind poses). Caller owns and must destroy it.
        /// </summary>
        public Mesh BuildCleanMesh()
        {
            if (Shapes == null || ActiveMesh == null) return null;
            FlushOwnerSkinSync();
            CaptureCursor();
            Mesh clean = ShapeMeshProjection.BuildPersistMesh(Shapes, ActiveMesh);
            clean.name = OriginalMesh != null ? OriginalMesh.name : ActiveMesh.name;
            return clean;
        }

        /// <summary>Commit everything (basis working delta and every channel's working delta).</summary>
        public void CommitAll()
        {
            if (Shapes == null) return;
            CaptureCursor();
            ShapeCommands.CommitBasisWorking(Shapes);
            for (int i = 0; i < Shapes.Channels.Count; i++)
            {
                ShapeChannel c = Shapes.Channels[i];
                if (c.HasWorkingDelta) ShapeCommands.CommitWorking(Shapes, c.Id);
            }
            AfterDocumentChanged(reloadCursor: true);
        }

        /// <summary>Commit one channel's working delta (and the basis working delta it depends on).</summary>
        public void CommitShape(ShapeId id)
        {
            if (Shapes == null) return;
            CaptureCursor();
            ShapeCommands.CommitBasisWorking(Shapes);
            if (Shapes.FindById(id) != null) ShapeCommands.CommitWorking(Shapes, id);
            AfterDocumentChanged(reloadCursor: true);
        }

        /// <summary>After a successful write: the document's committed state is the new baseline.</summary>
        public void ResetAfterSave() {
            if (EditSet.Owners.Count > 1 && !InOwnerContext) { using (UseOwnerContext()) ResetAfterSave(); return; }
            // The version just written has this mesh's topology: its operations are saved.
            EditSet.Owners[FocusedOwnerId].UnsavedOperations.Clear();
            if (Shapes != null)
            {
                ShapeBaseline = Shapes.TakeSnapshot();
                EditSet.Owners[FocusedOwnerId].Baseline = ShapeBaseline;
            }
            if (VertexGroups != null)
                VertexGroups.IsDirty = false;
            RefreshVertexGroupSnapshot();

            if (EditData != null)
            {
                if (_cleanPositions == null || _cleanPositions.Length != EditData.VertexCount)
                    _cleanPositions = new Vector3[EditData.VertexCount];
                Array.Copy(EditData.Positions, _cleanPositions, EditData.VertexCount);
                NoteCleanWritten();
            }

            ClearHistory();
            ConfigureSmrWeightsForEdit();
            RebuildDisplayComposite();
            Proportional?.MarkDirty();
        }
    }
}
