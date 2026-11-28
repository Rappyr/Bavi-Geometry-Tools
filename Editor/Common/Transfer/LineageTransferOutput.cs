using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.Common
{
    /// <summary>
    /// How the transfers and the bakes write their outputs: through the safe writer
    /// (<see cref="SafeMeshWriter"/>), like the Mesh Editor, so they never overwrite or delete a
    /// file, join lineages by identity, and keep the source's records.
    ///
    /// | Output | Rule |
    /// |---|---|
    /// | File | <c>{lineage}{_Renderer}_vN.mesh</c>: the renderer name is added when it tells two targets of one source apart (shirt and skirt cloned from Body) |
    /// | Mesh object name | Shape and Weight Transfer and the bakes: the lineage name ("Body") when written; Unity renames it after the file on a reimport, so outputs are told by their label and lineages found by identity, never by this name. Simple Shape Transfer: the file name, like a Mesh Editor save |
    /// | Lineage | The source's lineage when it admits the source (rule 8), otherwise one of its own; a version record with operation Transfer or Bake |
    /// | Records | The source's polygon and weld records, and its vertex-group file, carried when the output has the source's triangles: a transfer changes shapes and weights, never triangles |
    /// | Label | <see cref="TransferOutputLabel"/> on Shape and Weight Transfer and bake outputs |
    ///
    /// Until 2.0.30 each writer deleted whatever was at its computed path, used
    /// <c>GenerateUniqueAssetPath</c> on a clash inside one batch (names like <c>X_v2 1.mesh</c>),
    /// and joined the lineage and copied the group file by name.
    /// </summary>
    public static class LineageTransferOutput
    {
        internal const string TransferOutputLabel = "BaviGeometry.TransferOutput";

        // Pre-Round-21 (when the suite was "Bavi-BlendShape") generated meshes were
        // stamped with this label. We still detect it here so an upgraded project's
        // existing transfer outputs keep round-tripping (revert, lineage, mask
        // resolution) without forcing the user to re-run anything. New writes use
        // TransferOutputLabel only. (The one-shot menu that rewrote old labels went in 2.0.69:
        // both labels are accepted, so it only changed how the labels read.)
        internal const string LegacyTransferOutputLabel = "BaviBlendShape.TransferOutput";

        // Where an output goes is the generated layout's question since 2.0.92 (GeneratedLayout, Docs/36):
        // a request names no folder unless the user chose one, and the writer asks the layout. 2.0.90's
        // GeneratedFolderFor (a flat Bavi-Generated beside the model) is gone with it.

        /// <summary>
        /// The path a transfer output would get now (a preview: nothing is written, no folder is
        /// made). The write itself plans again, so a file that appears in between is never replaced.
        /// Null when the write would be refused (a folder outside Assets).
        /// </summary>
        /// <param name="originalMesh">The mesh the output is made from.</param>
        /// <param name="outputFolder">The folder the user chose (the layout's root), or null for Bavi-Generated beside the model (Docs/36).</param>
        /// <param name="rendererName">The renderer's name, added to the file name to tell targets apart.</param>
        /// <param name="includeRendererTag">False for single-target writes (Simple Shape Transfer).</param>
        public static string ResolveAssetPath(Mesh originalMesh, string outputFolder, string rendererName, bool includeRendererTag)
        {
            string path = SafeMeshWriter.PreviewPath(Request(null, originalMesh, outputFolder, rendererName, includeRendererTag), out string problem);
            if (path == null) Debug.LogWarning($"[Bavi-Geometry] No output path for '{(originalMesh != null ? originalMesh.name : "?")}': {problem}.");
            return path;
        }

        /// <summary>
        /// Write <paramref name="newMesh"/>, made from <paramref name="from"/>, as a new version
        /// (class summary). Warnings (a record not carried) go to the Console. On failure nothing
        /// is overwritten or deleted, and the caller must not repoint a renderer.
        /// </summary>
        public static MeshWriteResult Write(Mesh newMesh, Mesh from, string outputFolder, string rendererName,
            bool includeRendererTag, bool objectNamedAfterLineage, bool markAsTransferOutput, MeshOperation operation)
        {
            MeshWriteRequest request = Request(newMesh, from, outputFolder, rendererName, includeRendererTag);
            request.ObjectNamedAfterLineage = objectNamedAfterLineage;
            request.Operation = operation;
            request.CarryRecordsFromFrom = true;
            if (markAsTransferOutput) request.Labels = new[] { TransferOutputLabel };
            MeshWriteResult result = SafeMeshWriter.Write(request);
            foreach (string warning in result.Warnings) Debug.LogWarning("[Bavi-Geometry] " + warning);
            return result;
        }

        static MeshWriteRequest Request(Mesh newMesh, Mesh from, string outputFolder, string rendererName, bool includeRendererTag)
        {
            string baseName = MeshNaming.LineageBaseName(from);
            if (string.IsNullOrEmpty(baseName)) baseName = "UntitledMesh";
            baseName = MeshNaming.SanitiseFileName(baseName);
            string tag = "";
            if (includeRendererTag && !string.IsNullOrEmpty(rendererName))
            {
                string safeRenderer = MeshNaming.SanitiseFileName(MeshNaming.CanonicalBaseName(rendererName));
                if (ShouldAppendRendererTag(baseName, safeRenderer)) tag = "_" + safeRenderer;
            }
            return new MeshWriteRequest
            {
                Mesh = newMesh,
                From = from,
                // No folder: the layout decides (a version continues its lineage where it is; a model's
                // mesh goes to Bavi-Generated/<Model>/<Mesh>/). A folder the user chose is the layout's root.
                Directory = null,
                Root = string.IsNullOrEmpty(outputFolder) ? null : outputFolder,
                BaseName = baseName,
                FileTag = tag
            };
        }

        /// <summary>
        /// The serialized mesh object name for transfer outputs: the source's lineage base, so
        /// renderer-only disambiguation suffixes do not leak into it. The writer names the object
        /// after the lineage it actually joins (<see cref="MeshWriteRequest.ObjectNamedAfterLineage"/>).
        /// </summary>
        public static string ResolveMeshObjectName(Mesh originalMesh)
        {
            string baseName = MeshNaming.LineageBaseName(originalMesh);
            if (string.IsNullOrEmpty(baseName)) baseName = "UntitledMesh";
            return MeshNaming.SanitiseFileName(baseName);
        }

        /// <summary>
        /// Mark a persistent mesh asset as having been generated by the transfer pipeline so reruns
        /// can distinguish it from ordinary Mesh Editor saves.
        /// </summary>
        public static void MarkTransferOutput(Mesh mesh)
        {
            if (mesh == null) return;

            var labels = AssetDatabase.GetLabels(mesh);
            for (int i = 0; i < labels.Length; i++)
            {
                if (string.Equals(labels[i], TransferOutputLabel, StringComparison.Ordinal))
                    return;
            }

            var updated = new string[labels.Length + 1];
            Array.Copy(labels, updated, labels.Length);
            updated[labels.Length] = TransferOutputLabel;
            AssetDatabase.SetLabels(mesh, updated);
        }

        /// <summary>Returns true when the mesh asset carries the transfer output label.</summary>
        public static bool IsTransferOutput(Mesh mesh)
        {
            if (mesh == null) return false;

            var labels = AssetDatabase.GetLabels(mesh);
            for (int i = 0; i < labels.Length; i++)
            {
                if (string.Equals(labels[i], TransferOutputLabel, StringComparison.Ordinal)
                    || string.Equals(labels[i], LegacyTransferOutputLabel, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// A transfer's or a bake's own output: labelled, or a versioned <c>.mesh</c> whose object
        /// name is its lineage's and not its file's (a Mesh Editor save names the object after the file).
        /// </summary>
        public static bool IsGeneratedOutput(Mesh mesh)
        {
            if (IsTransferOutput(mesh))
                return true;

            string path = AssetDatabase.GetAssetPath(mesh);
            if (string.IsNullOrEmpty(path)) return false;
            if (!string.Equals(Path.GetExtension(path), ".mesh", StringComparison.OrdinalIgnoreCase))
                return false;

            string stem = Path.GetFileNameWithoutExtension(path);
            if (MeshNaming.ParseVersion(stem) < 1)
                return false;
            return !string.Equals(mesh.name, stem, StringComparison.Ordinal);
        }

        /// <summary>
        /// THE CACHED-ORIGINAL GUARD (Docs/24, hazards): may a transfer window put
        /// <paramref name="original"/>, the mesh it cached before its first run, back on a renderer
        /// that shows <paramref name="current"/>? Only while nothing has moved on from the window's
        /// own output:
        ///
        /// | Holds | Why |
        /// |---|---|
        /// | <paramref name="current"/> is a transfer's or bake's own output | Anything else (a Mesh Editor save, a Delete, a Separate) is work the user made after the transfer |
        /// | It is its lineage's latest, and no recorded version was made from it | A later version made from it (in any operation) would be thrown away |
        /// | It has the original's triangles | A topology version would be undone; after a Separate the faces would exist twice |
        ///
        /// False, with the reason, otherwise: the caller then keeps the renderer's mesh and transfers onto it.
        /// </summary>
        public static bool MayReturnTo(Mesh current, Mesh original, out string why)
        {
            why = null;
            if (current == null || original == null) { why = "a mesh is missing"; return false; }
            if (current == original) return true;
            if (!IsGeneratedOutput(current))
            {
                why = $"the renderer shows '{current.name}', which no transfer wrote (a Mesh Editor save, or another mesh)";
                return false;
            }
            if (!MeshIdentity.TryGet(current, out string guid, out long localId))
            {
                why = $"'{current.name}' is not saved in the project";
                return false;
            }
            MeshLineage lineage = MeshLineage.FindRecordOf(current, out MeshVersionRecord record) ?? MeshLineage.TryLoad(current);
            if (lineage == null)
            {
                why = $"no lineage records '{current.name}'";
                return false;
            }
            // Its lineage's latest. Two targets of one source share a lineage, and its latest may
            // be the other target's output, which was not made from this one: with version
            // records, what counts is whether a version was made FROM it. Without a record of it
            // (or only a migrated one, from before 2.0.30) only the lineage's latest can be trusted.
            MeshVersionRecord derived = MeshLineage.FindVersionMadeFrom(current, out MeshLineage derivedLineage);
            if (derived != null)
            {
                why = $"version {derived.Version} of '{derivedLineage.BaseName}' was made from '{AssetDatabase.GetAssetPath(current)}'";
                return false;
            }
            if ((record == null || record.Migrated) && !string.Equals(lineage.LatestMeshGuid, guid, StringComparison.OrdinalIgnoreCase))
            {
                why = $"a newer version of '{lineage.BaseName}' was written after '{AssetDatabase.GetAssetPath(current)}'";
                return false;
            }
            if (current.vertexCount != original.vertexCount || current.subMeshCount != original.subMeshCount
                || MeshTopologyHash.V1(current) != MeshTopologyHash.V1(original))
            {
                why = $"'{current.name}' has other triangles than '{original.name}' (a topology edit)";
                return false;
            }
            return true;
        }

        // ──────────────────────────────────────────────────

        static bool ShouldAppendRendererTag(string baseName, string safeRenderer)
        {
            if (string.IsNullOrEmpty(baseName) || string.IsNullOrEmpty(safeRenderer))
                return false;

            if (string.Equals(baseName, safeRenderer, StringComparison.OrdinalIgnoreCase))
                return false;

            string suffix = "_" + safeRenderer;
            return !baseName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        }
    }
}
