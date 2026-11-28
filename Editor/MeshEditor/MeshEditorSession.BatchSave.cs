using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.UI;
using BaviGeometry.Shapes;
using UnityEditor;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        internal void CollectOwnerSaveRows(out List<SaveDialogRow> rows, out List<VertexGroupChange> groups)
        {
            var allRows = new List<SaveDialogRow>();
            var allGroups = new List<VertexGroupChange>();
            foreach (var owner in EditSet.Owners)
                RunForOwner(owner.Id, () =>
                {
                    foreach (var row in SaveDialogRowBuilder.Build(Shapes, ShapeBaseline, GetShapeChanges()))
                    {
                        row.OwnerId = owner.Id;
                        row.ShapeName = row.DisplayName;
                        row.DisplayName = owner.Renderer.name + " / " + row.DisplayName;
                        allRows.Add(row);
                    }
                    foreach (var change in ComputeVertexGroupChanges())
                    {
                        var qualified = change;
                        qualified.OwnerId = owner.Id;
                        qualified.OwnerName = owner.Renderer.name;
                        allGroups.Add(qualified);
                    }
                });
            rows = allRows; groups = allGroups;
        }

        bool RequestExitSet()
        {
            CollectOwnerSaveRows(out var rows, out var groups);
            if (!SetHasAnythingToSave(rows, groups)) { Exit(); return true; }
            SaveChangesResult result = null;
            // One family per mesh with something to save, with its Geometry rows, and the files the
            // save would create (Docs/24, the exit review).
            SaveReview review = BuildReview(rows, groups, MeshOutputFolder.ForSaving);
            SaveChangesDialog.Show(rows, groups.Count > 0, groups, r => result = r, review);
            Log?.Line($"exit requested: {rows.Count} shape row(s), {groups.Count} vertex-group change(s), {review.Families.Count} mesh(es) in the review, " +
                      $"choice={(result == null ? "Cancel" : result.Choice.ToString())}" +
                      (result != null && result.LeftAsItWas.Count > 0 ? $", {result.LeftAsItWas.Count} left as it was" : ""));
            if (result == null || result.Choice == SaveChangesChoice.Cancel) return false;
            if (result.Choice == SaveChangesChoice.DiscardAll) { Exit(); return true; }
            // The project's output folder (Docs/24, D7), or null for next to each mesh.
            if (!ApplyBatchSaveSelection(result, rows, groups, MeshOutputFolder.ForSaving))
            {
                // Why it stopped and which meshes are already saved, in the dialog itself: the
                // review has closed, and the Console is easy to miss.
                EditorUtility.DisplayDialog("Mesh Editor", SaveFailureDialogText(), "OK");
                return false;
            }
            Exit(); return true;
        }

        /// <summary>
        /// Whether the set has anything worth reviewing: the same question the single-mesh exit
        /// asks. A shape added this session and left empty is not something to save, and neither
        /// is a history entry that changed nothing.
        /// </summary>
        internal bool SetHasAnythingToSave(List<SaveDialogRow> rows, List<VertexGroupChange> groups)
        {
            if (SaveDialogRowBuilder.HasAnythingToSave(rows)) return true;
            if (groups != null && groups.Count > 0) return true;
            // A topology operation counts on its own (Docs/24, rule 9).
            foreach (var owner in EditSet.Owners) if (owner.TopologyChanged) return true;
            bool dirty = false;
            foreach (var owner in EditSet.Owners)
                RunForOwner(owner.Id, () => dirty |= (VertexGroups != null && VertexGroups.IsDirty) || OrderChanged);
            return dirty;
        }

        /// <summary>
        /// The multi-mesh save: every mesh's ticks first, in memory, then ONE save of every mesh
        /// that needs a version (<see cref="WriteOwnerVersions"/>), so each planned path is checked
        /// against the disk and against the other meshes' outputs before anything is written
        /// (Docs/24, rule 7). Returns false when a decision could not be applied or a write failed.
        /// </summary>
        internal bool ApplyBatchSaveSelection(SaveChangesResult result, List<SaveDialogRow> rows,
            List<VertexGroupChange> groups, string folder)
        {
            LastSaveFailure = null;
            var toWrite = new List<int>();
            foreach (var owner in EditSet.Owners)
            {
                // "Leave as it was" (Docs/24, the exit review): no decision applied, nothing written;
                // the exit puts the mesh it had back on its renderer.
                if (result.LeftAsItWas != null && result.LeftAsItWas.Contains(owner.FamilyParentId))
                {
                    Log?.Line($"save decision: {owner.Renderer.name} left as it was; nothing of it is written");
                    continue;
                }
                var ownerRows = rows.FindAll(r => r.OwnerId == owner.Id);
                var ownerGroups = groups.FindAll(g => g.OwnerId == owner.Id);
                // Shape ids are local to a document. Pass down only the ids unticked for this
                // owner; a bare id would also match another owner's unrelated shape.
                var ownerReverted = new HashSet<ShapeId>();
                foreach (OwnerShapeReference reference in result.RevertedOwnerShapes)
                    if (reference.OwnerId == owner.Id) ownerReverted.Add(reference.ShapeId);
                var ownerKeptEmpty = new HashSet<ShapeId>();
                foreach (OwnerShapeReference reference in result.KeptEmptyOwnerShapes)
                    if (reference.OwnerId == owner.Id) ownerKeptEmpty.Add(reference.ShapeId);
                var decision = new SaveChangesResult {
                    Choice = result.Choice, RevertedShapes = ownerReverted,
                    RevertedOwnerShapes = result.RevertedOwnerShapes,
                    KeptEmptyShapes = ownerKeptEmpty, KeptEmptyOwnerShapes = result.KeptEmptyOwnerShapes,
                    RevertBasis = result.RevertedBasisOwners.Contains(owner.Id),
                    SaveVertexGroups = result.SaveVertexGroups,
                    VertexGroupChangesToRevert = new HashSet<VertexGroupChange>(ownerGroups.FindAll(g => result.VertexGroupChangesToRevert.Contains(g))),
                    StripEmptyBlendShapes = result.StripEmptyBlendShapes,
                    StripEmptyOnNewMeshes = result.StripEmptyOnNewMeshes && owner.WritesNewLineage
                };
                bool write = false;
                string stopped = null;
                RunForOwner(owner.Id, () =>
                {
                    try
                    {
                        var (meshChanged, groupsKept) = ApplySaveDecisions(decision, ownerRows, ownerGroups);
                        write = meshChanged || groupsKept;
                    }
                    catch (InvalidOperationException e) { stopped = e.Message; }
                });
                if (stopped != null)
                {
                    LastSaveFailure = $"The save stopped at '{owner.Renderer.name}' before anything was written: {stopped}";
                    UnityEngine.Debug.LogError($"[Mesh Editor] The save stopped at '{owner.Renderer.name}' before anything was written: {stopped}");
                    Log?.Line($"save stopped at {owner.Renderer.name}: {stopped}");
                    return false;
                }
                if (write) toWrite.Add(owner.Id);
            }
            return WriteOwnerVersions(toWrite, folder);
        }

        /// <summary>
        /// Write the next version of each of <paramref name="ownerIds"/> in one save. Each mesh
        /// saved completely (its file, its group file and its lineage record) takes its saved state
        /// as its new baseline, even when a later one failed: what is on disk is what the next
        /// review measures against. A mesh whose file was written but whose record was not keeps
        /// its unsaved state, and the next save writes it again under a new number. Returns false
        /// when the save stopped, with the reason and the files already written in
        /// <see cref="LastSaveFailure"/> and the Console. Renderers are not touched either way.
        /// </summary>
        internal bool WriteOwnerVersions(List<int> ownerIds, string folder)
        {
            if (ownerIds == null || ownerIds.Count == 0) return true;
            var requests = new List<MeshSaveRequest>();
            var cleans = new List<UnityEngine.Mesh>();
            try
            {
                foreach (int id in ownerIds)
                    RunForOwner(id, () =>
                    {
                        MeshSaveRequest request = MeshEditorPersistence.BuildSaveRequest(this, folder, out UnityEngine.Mesh clean);
                        if (clean != null) cleans.Add(clean);
                        requests.Add(request);
                    });
                if (requests.Contains(null))
                {
                    LastSaveFailure = "A mesh of the set could not be prepared for saving; nothing was written.";
                    UnityEngine.Debug.LogError("[Mesh Editor] A mesh of the set could not be prepared for saving; nothing was written.");
                    return false;
                }

                List<MeshSaveResult> saved = MeshSaveService.SaveMeshVersions(requests, out string failure);
                var written = new List<string>();
                for (int i = 0; i < ownerIds.Count; i++)
                {
                    MeshSaveResult one = saved[i];
                    if (one == null) continue;
                    written.Add(one.AssetPath);
                    RunForOwner(ownerIds[i], () =>
                    {
                        SetSavedMesh(one.SavedMesh);
                        ResetAfterSave();
                    });
                    Log?.Line($"version written: {one.AssetPath}" + (one.GroupsPath != null ? "; groups " + one.GroupsPath : "; no groups"));
                }
                // Any successful write, a partial one too, drops the undo across topology operations
                // (Docs/24, rule 10): a session from before it no longer matches the files.
                if (written.Count > 0) MeshEditorTopologyStack.DropAfterWrite(this);
                if (failure != null)
                {
                    string done = written.Count == 0 ? "none" : string.Join(", ", written);
                    // The writer's message names every file that reached the disk (an orphan mesh
                    // whose record failed among them); "saved" names the meshes now saved for good.
                    LastSaveFailure = $"Saving stopped: {failure}\n\nSaved: {(written.Count == 0 ? "no mesh" : done)}.";
                    UnityEngine.Debug.LogError($"[Mesh Editor] Saving stopped: {failure} Written meshes: {done}. " +
                                   "The session is still open; nothing was overwritten or deleted.");
                    Log?.Line($"save stopped: {failure}; written = {done}");
                    return false;
                }
                foreach (string path in written) Log?.Summary("saved " + path);
                return true;
            }
            finally
            {
                foreach (UnityEngine.Mesh clean in cleans) UnityEngine.Object.DestroyImmediate(clean);
            }
        }

        // Two meshes of one save that share a source no longer get folders of their own (until 2.0.92:
        // "<Name>_<Renderer>_<owner id>/"): both go into the one lineage, the later one's files tagged with
        // its renderer's name (SharedSourceTag, MeshEditorSession.GeneratedFolders.cs; Docs/36).
    }
}
