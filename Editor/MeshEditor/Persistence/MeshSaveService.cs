using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The Mesh Editor's way to the safe writer (<see cref="SafeMeshWriter"/>, Docs/24 rule 7): it
    /// turns the session's requests into writer requests and reports back. The writer names the
    /// version, checks every path, writes the mesh with its polygon and weld records, its group
    /// file and its lineage record, and never overwrites or deletes a file.
    ///
    /// | Step | Where |
    /// |---|---|
    /// | Clone each source mesh (the caller keeps editing its own) | Here |
    /// | Plan every output, check every path against the disk and against each other, write | <see cref="SafeMeshWriter.Write(IReadOnlyList{MeshWriteRequest})"/> |
    /// | Repoint the target renderers, only when every output was written | Here |
    ///
    /// Until 2.0.30 this service also had an overwrite path (<c>CopySerialized</c> over an existing
    /// version) and an explicit Save As path (<c>CreateAsset</c> at any path); nothing called them
    /// and both could replace a file other prefabs use, so they are gone.
    /// </summary>
    public static class MeshSaveService
    {
        /// <summary>
        /// Write one new versioned mesh asset. See <see cref="MeshSaveRequest"/>. Null when the save
        /// was refused or failed; the Console says why.
        /// </summary>
        public static MeshSaveResult SaveMeshVersion(MeshSaveRequest req)
        {
            if (req == null || req.SourceMesh == null)
            {
                Debug.LogWarning("[Mesh Editor] SaveMeshVersion: null request or source mesh.");
                return null;
            }
            List<MeshSaveResult> results = SaveMeshVersions(new[] { req }, out string failure);
            if (failure != null) Debug.LogError("[Mesh Editor] The save failed: " + failure);
            return results[0];
        }

        /// <summary>
        /// One save of several meshes: every planned path is checked against the disk and against
        /// the other meshes' outputs before anything is written. Returns one result per request,
        /// null for a mesh that was not written. <paramref name="failure"/> is null when every mesh
        /// was written; otherwise it says why the save stopped and what was already on disk
        /// (nothing is rolled back: a written file is never deleted).
        /// </summary>
        /// <summary>
        /// The Console's one line for a save (2.0.93): the file for one mesh, the count and folders for
        /// several. Each file's own line is detail (<see cref="BaviLog"/>), in the run log.
        /// </summary>
        internal static string SavedLine(IReadOnlyList<MeshSaveResult> results)
        {
            var paths = new List<string>();
            int fresh = 0;
            foreach (MeshSaveResult r in results)
            {
                if (r == null) continue;
                paths.Add(r.AssetPath);
                if (r.Version == 1) fresh++;
            }
            if (paths.Count == 0) return "[Mesh Editor] Nothing was saved.";
            if (paths.Count == 1) return $"[Mesh Editor] Saved '{paths[0]}'.";
            var folders = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths) folders.Add(GeneratedLayout.FolderOf(path));
            // The folder every file is under: the operation's or the mesh's for one, their model's for several.
            string shared = GeneratedLayout.FolderOf(paths[0]);
            foreach (string folder in folders)
                while (!string.IsNullOrEmpty(shared) && !(folder + "/").StartsWith(shared + "/", System.StringComparison.OrdinalIgnoreCase))
                    shared = GeneratedLayout.FolderOf(shared);
            if (string.IsNullOrEmpty(shared)) shared = "Assets";
            string newPart = fresh > 0 ? $" ({fresh} new)" : "";
            string where = folders.Count == 1 ? $"in '{shared}'" : $"in {folders.Count} folders under '{shared}'";
            return $"[Mesh Editor] Saved {paths.Count} meshes{newPart} {where}." + (RunLog.Enabled ? " Each file is in the run log." : "");
        }

        public static List<MeshSaveResult> SaveMeshVersions(IReadOnlyList<MeshSaveRequest> requests, out string failure)
        {
            var results = new List<MeshSaveResult>();
            var writes = new List<MeshWriteRequest>();
            var clones = new List<Mesh>();
            failure = null;
            if (requests == null || requests.Count == 0) return results;

            foreach (MeshSaveRequest req in requests)
            {
                results.Add(null);
                Mesh clone = Object.Instantiate(req.SourceMesh);
                clones.Add(clone);
                writes.Add(ToWriteRequest(req, clone));
            }

            MeshWriteResult written;
            try
            {
                written = SafeMeshWriter.Write(writes);
            }
            finally
            {
                // A clone that was not written stays a plain object: give it back.
                foreach (Mesh clone in clones)
                    if (clone != null && !EditorUtility.IsPersistent(clone)) Object.DestroyImmediate(clone);
            }

            for (int i = 0; i < requests.Count && i < written.Outputs.Count; i++)
            {
                MeshWriteOutput output = written.Outputs[i];
                // Saved only when its group file and lineage record were written too: a mesh file
                // whose record failed is an orphan, and taking it for saved would mark the session's
                // groups and edits as saved when they are not on disk.
                if (!output.Complete) continue;
                MeshSaveRequest req = requests[i];
                var result = new MeshSaveResult
                {
                    AssetPath = output.AssetPath,
                    SavedMesh = output.Mesh,
                    Lineage = output.Lineage,
                    Version = output.Version,
                    LineageBaseName = output.LineageBaseName,
                    GroupsPath = output.GroupsPath
                };
                foreach (string warning in written.Warnings)
                    if (warning.Contains(output.AssetPath)) result.Warnings.Add(warning);
                results[i] = result;
                if (req.Groups != null) req.Groups.IsDirty = false;
                req.OnSaved?.Invoke(output.Mesh);
                BaviLog.Detail($"[Mesh Editor] Saved '{output.AssetPath}' (lineage='{output.LineageBaseName}', v={output.Version}, reason={req.Reason}).");
            }
            Debug.Log(SavedLine(results));
            foreach (string warning in written.Warnings) Debug.LogWarning("[Mesh Editor] " + warning);

            if (!written.Success)
            {
                failure = written.Failure;
                return results;
            }

            // The scene changes only after every file is written (Docs/24, Files: the order).
            for (int i = 0; i < requests.Count; i++)
                if (requests[i].TargetRenderer != null && results[i] != null)
                    RepointRenderer(requests[i].TargetRenderer, results[i].SavedMesh, UndoLabelFor(requests[i].Reason));
            return results;
        }

        /// <summary>
        /// The writer's request for one of the session's, with <paramref name="mesh"/> as the mesh to
        /// write. The one translation, so the review's Files section (<see cref="PlanMeshVersions"/>)
        /// names exactly the paths the save then writes.
        /// </summary>
        static MeshWriteRequest ToWriteRequest(MeshSaveRequest req, Mesh mesh)
        {
            Mesh original = req.OriginalMesh != null ? req.OriginalMesh : req.SourceMesh;
            string baseName = !string.IsNullOrEmpty(req.LineageName) ? req.LineageName : MeshNaming.LineageBaseName(original);
            return new MeshWriteRequest
            {
                Mesh = mesh,
                From = req.FromMesh != null ? req.FromMesh : req.OriginalMesh,
                // A new mesh: its operation's folder. Otherwise the generated layout decides (Docs/36),
                // with the folder the user chose as its root.
                Directory = string.IsNullOrEmpty(req.Directory) ? null : req.Directory,
                Root = req.OverrideFolder,
                ModelGuid = req.ModelGuid ?? "",
                FileTag = req.FileTag ?? "",
                BaseName = string.IsNullOrEmpty(baseName) ? "UntitledMesh" : baseName,
                Operation = req.Operation,
                IsNewMesh = req.IsNewMesh,
                StartsLineage = req.StartsLineage,
                Groups = req.Groups?.Groups,
                GroupsSplitToWelded = req.GroupsSplitToWelded,
                Polygons = req.Polygons,
                PolygonSource = req.PolygonSource,
                // Guarded by the writer: a null weld writes no record.
                Weld = req.Weld,
                JoinedInputs = req.JoinedInputs
            };
        }

        /// <summary>
        /// What <see cref="SaveMeshVersions"/> would write for <paramref name="requests"/>, planned by
        /// the safe writer with nothing written and no folder made (<see cref="SafeMeshWriter.Plan"/>):
        /// the review's Files section. Each request's <see cref="MeshSaveRequest.SourceMesh"/> only
        /// has to have the triangles and vertex count of the mesh the save will build (the working
        /// mesh does); it is read, never changed.
        /// </summary>
        public static MeshWriteResult PlanMeshVersions(IReadOnlyList<MeshSaveRequest> requests)
        {
            var writes = new List<MeshWriteRequest>();
            if (requests != null)
                foreach (MeshSaveRequest req in requests)
                    if (req != null && req.SourceMesh != null) writes.Add(ToWriteRequest(req, req.SourceMesh));
            return SafeMeshWriter.Plan(writes);
        }

        static void RepointRenderer(Renderer renderer, Mesh mesh, string undoLabel)
        {
            if (renderer is SkinnedMeshRenderer smr)
            {
                Undo.RecordObject(smr, undoLabel);
                smr.sharedMesh = mesh;
            }
            else if (renderer is MeshRenderer)
            {
                var mf = renderer.GetComponent<MeshFilter>();
                if (mf != null)
                {
                    Undo.RecordObject(mf, undoLabel);
                    mf.sharedMesh = mesh;
                }
            }
        }

        static string UndoLabelFor(MeshSaveReason reason)
        {
            switch (reason)
            {
                case MeshSaveReason.MixerBake: return "Mesh Editor Combine Shapes";
                case MeshSaveReason.MirrorBake: return "Mesh Editor Mirror Shape";
                case MeshSaveReason.MergeBake: return "Mesh Editor Merge L+R";
                case MeshSaveReason.ApplyToBasisBake: return "Mesh Editor Apply to Basis";
                case MeshSaveReason.SplitBake: return "Mesh Editor Split L+R";
                default: return "Mesh Editor Save";
            }
        }
    }
}
