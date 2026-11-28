using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.Shapes;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// Writing the Mesh Editor's results. Every write is the same three steps: commit what
    /// should be saved into the document, build a clean mesh from it, hand that to
    /// <see cref="MeshSaveService"/>, which writes through the safe writer
    /// (<see cref="SafeMeshWriter"/>). Nothing here reads the working mesh's vertex buffer.
    ///
    /// The only way a user writes is the exit review (<see cref="MeshEditorSession.RequestExit"/>),
    /// which lists every change first. There is deliberately no public save entry point: the
    /// toolbar quick-save, Save As and per-shape saves that used to be here wrote versions
    /// without that review and were removed in 2.0.11.
    ///
    /// Vertex groups belong to a version (Docs/24, group files schema 2): a kept group change is
    /// written as a new version with its own group file. The groups-only save that rewrote the
    /// lineage's shared file next to the original mesh is gone (2.0.30).
    /// </summary>
    public static class MeshEditorPersistence
    {
        /// <summary>
        /// Save everything unsaved (basis and every shape) as a new version and keep the session
        /// open. Shapes added this session that are still empty are dropped first, as the exit
        /// review would: they were never on the mesh. No UI calls this; tests use it to reach
        /// the state after an earlier save.
        /// </summary>
        internal static string SaveAll(MeshEditorSession session, string overrideFolder = null)
        {
            if (session == null || !MeshEditorSession.IsActive) return null;
            if (session.EditSet.Owners.Count > 1 && !session.InOwnerContext) {
                string last = null;
                // Sequential, not a transaction: say which meshes reached disk before the stop,
                // so the user is not left assuming the whole set was written.
                var written = new List<string>();
                foreach (var owner in session.EditSet.Owners) {
                    string ownerPath = null;
                    session.RunForOwner(owner.Id, () => ownerPath = SaveAll(session, overrideFolder));
                    if (string.IsNullOrEmpty(ownerPath)) {
                        string done = written.Count == 0 ? "none" : string.Join(", ", written);
                        Debug.LogError($"[Mesh Editor] Save All stopped at '{owner.Renderer.name}'. " +
                                       $"Already written: {done}. The session is still open and nothing was rolled back.");
                        session.Log?.Line($"save all: stopped at {owner.Renderer.name}; written = {done}");
                        return null;
                    }
                    written.Add(ownerPath);
                    last = ownerPath;
                }
                return last;
            }
            // What the exit review would leave out, left out here too: a shape added this
            // session and never sculpted was never on the mesh.
            session.DropEmptyNewShapes();
            session.CommitAll();
            string path = WriteVersion(session, overrideFolder);
            if (!string.IsNullOrEmpty(path))
                session.ResetAfterSave();
            return path;
        }

        /// <summary>
        /// The save request for the session's focused mesh (inside a mesh view for several):
        /// its committed document as a clean mesh, its groups in its own weld, its polygons, the
        /// asset it started from. <paramref name="clean"/> is the caller's to destroy.
        /// </summary>
        internal static MeshSaveRequest BuildSaveRequest(MeshEditorSession session, string overrideFolder, out Mesh clean)
        {
            if (session.Log != null && session.Log.IsWriting)
            {
                var text = new System.Text.StringBuilder();
                foreach (ShapeChange change in session.GetShapeChanges())
                {
                    if (text.Length > 0) text.Append(", ");
                    text.Append(change.Kind).Append(" ").Append(change.Name);
                }
                session.Log.Line("writing version; changes against the baseline: " + (text.Length > 0 ? text.ToString() : "none"));
            }

            clean = session.BuildCleanMesh();
            if (clean == null) return null;
            return RequestFor(session, overrideFolder, clean);
        }

        /// <summary>
        /// The request a save of the focused mesh would make, with its working mesh standing in for
        /// the clean mesh: the same triangles and vertex count, so the safe writer plans the same
        /// paths (<see cref="MeshSaveService.PlanMeshVersions"/>). Builds nothing, writes nothing.
        /// </summary>
        internal static MeshSaveRequest BuildPlanRequest(MeshEditorSession session, string overrideFolder)
        {
            Mesh working = session.EditSet.Owners[session.FocusedOwnerId].WorkingMesh;
            return working == null ? null : RequestFor(session, overrideFolder, working);
        }

        static MeshSaveRequest RequestFor(MeshEditorSession session, string overrideFolder, Mesh mesh)
        {
            MeshEditOwner owner = session.EditSet.Owners[session.FocusedOwnerId];
            // A new mesh goes to the folder its operation chose (Docs/36). A mesh whose faces changed starts
            // a lineage of its own in this save's folder for it (G-5). Everything else: the layout.
            string newFolder = null, modelGuid = "", branchName = null;
            bool branch = !owner.WritesNewLineage && owner.TopologyChanged;
            if (owner.WritesNewLineage) newFolder = session.NewMeshFolder(owner, out modelGuid);
            else if (branch) newFolder = session.BranchFolder(owner, out modelGuid, out branchName);
            return new MeshSaveRequest
            {
                Reason = MeshSaveReason.EditorAutoSave,
                SourceMesh = mesh,
                OriginalMesh = session.OriginalMesh,
                // The lineage is joined by identity (Docs/24, rule 8): from the version saved
                // earlier in this session, or from the asset the session opened. A new mesh's
                // first version starts a lineage of its own under its object's name, with the mesh
                // it was made from as its parent (Docs/24, Files).
                FromMesh = session.SavedMesh != null ? session.SavedMesh : owner.IsNew ? owner.NewFrom : session.OriginalMesh,
                IsNewMesh = owner.WritesNewLineage,
                StartsLineage = branch,
                LineageName = owner.IsNew && owner.Renderer != null ? owner.Renderer.name : branchName,
                TargetRenderer = null,   // the renderer is repointed on Exit through SavedMesh
                OverrideFolder = overrideFolder,
                Directory = newFolder,
                ModelGuid = modelGuid,
                FileTag = session.SharedSourceTag(owner),
                Groups = session.VertexGroups,
                GroupsSplitToWelded = owner.LocalData.Weld.OriginalToWelded,
                // Guessed faces (Docs/29) are the session's only: the polygon record stays the author's.
                // (the debug mode Guess Quads on Every Mesh sets the author's aside: they are written).
                Polygons = owner.RealPolygonsGuessed ? null : owner.RealPolygons,
                PolygonSource = owner.RealPolygonsGuessed ? null : owner.AuthorPolygons != null ? owner.AuthorPolygonSourceInfo : owner.PolygonSourceInfo,
                // What made this version: the last topology operation not yet written, else an edit.
                Operation = owner.TopologyChanged ? owner.UnsavedOperations[owner.UnsavedOperations.Count - 1].Operation : MeshOperation.Edit,
                // The weld record (Docs/24, rule 5): the session's weld kept with the version, so
                // the next entry does not weld by distance again (a Split piece would weld shut).
                Weld = owner.LocalData.Weld.OriginalToWelded,
                // A Join records every input (2.1.0, Docs/46), not only the one it was made from.
                JoinedInputs = JoinedInputMeshes(owner)
            };
        }

        /// <summary>
        /// A Join's inputs, as their saved meshes when the Join was made (each once); null when none. Not read from the input
        /// renderers at the save: after Ctrl+Z and Ctrl+Y across the Join they show working meshes with no file (a review, 2.1.0).
        /// </summary>
        static Mesh[] JoinedInputMeshes(MeshEditOwner owner)
        {
            if (owner?.JoinedFromMeshes == null || owner.JoinedFromMeshes.Length == 0) return null;
            var meshes = new List<Mesh>();
            foreach (Mesh m in owner.JoinedFromMeshes) if (m != null && !meshes.Contains(m)) meshes.Add(m);
            return meshes.Count > 0 ? meshes.ToArray() : null;
        }

        /// <summary>
        /// Write the document's committed state as the next version of the session's mesh
        /// lineage. Does not reset the session; the caller decides.
        /// </summary>
        internal static string WriteVersion(MeshEditorSession session, string overrideFolder)
        {
            MeshSaveRequest request = BuildSaveRequest(session, overrideFolder, out Mesh clean);
            if (request == null)
            {
                session.LastSaveFailure = "The mesh could not be prepared for saving; nothing was written.";
                return null;
            }
            try
            {
                List<MeshSaveResult> results = MeshSaveService.SaveMeshVersions(new[] { request }, out string failure);
                MeshSaveResult result = results[0];
                if (result == null)
                {
                    // The writer's own words say what reached the disk before the stop.
                    session.LastSaveFailure = "The version was not saved: " + failure;
                    Debug.LogError("[Mesh Editor] The version was not saved: " + failure);
                    session.Log?.Line("version written: (failed) " + failure);
                    return null;
                }
                session.SetSavedMesh(result.SavedMesh);
                session.Log?.Line("version written: " + result.AssetPath +
                                  (result.GroupsPath != null ? "; groups " + result.GroupsPath : "; no groups"));
                session.Log?.Summary("saved " + result.AssetPath);
                // A write drops the undo across topology operations (Docs/24, rule 10).
                MeshEditorTopologyStack.DropAfterWrite(session);
                return result.AssetPath;
            }
            finally
            {
                Object.DestroyImmediate(clean);
            }
        }
    }
}
