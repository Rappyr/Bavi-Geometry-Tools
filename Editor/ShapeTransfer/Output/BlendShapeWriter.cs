using BaviGeometry.Common;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// Creates new mesh assets with transferred blendshapes.
    /// Clones the target mesh, adds blendshape frames, saves as a new asset,
    /// and re-points the SkinnedMeshRenderer. Original mesh is never modified.
    /// </summary>
    public static class BlendShapeWriter
    {
        /// <summary>
        /// Check if a mesh is a persistent transfer output under the current versioned
        /// <c>.mesh</c> scheme (<see cref="LineageTransferOutput.IsGeneratedOutput"/>).
        /// </summary>
        public static bool IsGeneratedMesh(Mesh mesh) => LineageTransferOutput.IsGeneratedOutput(mesh);

        /// <summary>
        /// THE MESH BEFORE THE SHAPE TRANSFERS ON IT: what <paramref name="currentMesh"/> was before the transfers that only
        /// added shapes to it. It tells the mesh's own shapes from the ones a transfer added, and nothing else: a run never
        /// goes back to it (the owner, 2026-11-20: transfers compound; until then the window's Apply started from this mesh,
        /// and a second run with other shapes dropped the first run's).
        ///
        /// | Rule | Why |
        /// |---|---|
        /// | Back through the version records' parents, one version at a time, over transfer outputs with the same vertices and bone weights as the one after them | A Shape Transfer adds shapes only. A Weight Transfer result or a Mesh Editor edit is where it stops: what the mesh has there is its own |
        /// | A lineage without version records (before 2.0.30) falls back to its source mesh, with the same check | Nothing names its parent |
        /// | Returns <paramref name="currentMesh"/> when it is not a transfer output, or when no earlier mesh is found | Every shape it has is then its own |
        /// | Whether a later version was made from the mesh is not asked | Nothing is put back on a renderer here. After Revert Last Run the renderer shows a version another was made from, and its transferred shapes are still a transfer's |
        ///
        /// <paramref name="quiet"/>: no Console lines (the viewer's preview asks often).
        /// </summary>
        public static Mesh MeshBeforeTransfers(Mesh currentMesh, SkinnedMeshRenderer renderer, bool quiet = false)
        {
            if (currentMesh == null || !IsGeneratedMesh(currentMesh))
                return currentMesh;

            string rendererName = renderer != null ? renderer.gameObject.name : currentMesh.name;

            // Back one recorded version at a time, over versions that only added shapes (2.1.0, a test): a Weight Transfer
            // result is a transfer output too, and the lineage's first mesh lies before it and before any Mesh Editor edit.
            Mesh walked = currentMesh;
            bool recorded = true;
            for (int step = 0; step < 256 && IsGeneratedMesh(walked); step++)
            {
                MeshLineage.FindRecordOf(walked, out MeshVersionRecord record);
                if (record == null || record.Migrated || record.Parents == null || record.Parents.Count != 1)
                {
                    recorded = walked != currentMesh;   // a version from before 2.0.30 has no parent link
                    break;
                }
                Mesh parent = MeshIdentity.Load(record.Parents[0].MeshGuid, record.Parents[0].LocalId);
                if (parent == null || parent == walked || !SameVerticesAndWeights(walked, parent)) break;
                walked = parent;
            }
            // A version made from a mesh that is not a file (a scene mesh): no record can name that mesh, so the write
            // noted it for this session (MadeFromSceneMesh).
            if (MadeFromSceneMesh.TryGetValue(walked, out Mesh sceneMesh) && sceneMesh != null && SameVerticesAndWeights(walked, sceneMesh))
                return sceneMesh;
            if (recorded) return walked;

            // No version record (a lineage from before 2.0.30): its source mesh, when nothing but shapes differ.
            var lineage = MeshLineage.FindRecordOf(currentMesh, out _) ?? MeshLineage.TryLoad(currentMesh);
            if (lineage == null || string.IsNullOrEmpty(lineage.SourceAssetGuid))
            {
                if (!quiet) Debug.LogWarning($"[Shape Transfer] '{rendererName}': what '{currentMesh.name}' was before its transfers is not known " +
                                 "(its lineage names no source), so every shape on it counts as its own.");
                return currentMesh;
            }

            string sourcePath = AssetDatabase.GUIDToAssetPath(lineage.SourceAssetGuid);
            if (string.IsNullOrEmpty(sourcePath))
            {
                if (!quiet) Debug.LogWarning($"[Shape Transfer] '{rendererName}': what '{currentMesh.name}' was before its transfers is not known " +
                                 "(its lineage's source is no longer in the project), so every shape on it counts as its own.");
                return currentMesh;
            }

            Mesh resolved = null;
            var subAssets = AssetDatabase.LoadAllAssetsAtPath(sourcePath);
            if (lineage.SourceLocalId != 0)
            {
                // Schema 2 names the mesh inside the file: an FBX holds several (C1 1.5).
                foreach (var sub in subAssets)
                    if (sub is Mesh subMesh && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(subMesh, out _, out long localId)
                        && localId == lineage.SourceLocalId)
                        resolved = subMesh;
            }
            else
            {
                Mesh directMesh = AssetDatabase.LoadAssetAtPath<Mesh>(sourcePath);
                if (directMesh != null && directMesh != currentMesh && directMesh.vertexCount == currentMesh.vertexCount)
                    resolved = directMesh;
                else
                    foreach (var sub in subAssets)
                        if (resolved == null && sub is Mesh subMesh && subMesh != currentMesh && subMesh.vertexCount == currentMesh.vertexCount)
                            resolved = subMesh;
            }

            if (resolved == null || resolved == currentMesh)
            {
                if (!quiet) Debug.LogWarning($"[Shape Transfer] '{rendererName}': what '{currentMesh.name}' was before its transfers is not known " +
                                 $"('{sourcePath}' has no mesh that fits it), so every shape on it counts as its own.");
                return currentMesh;
            }
            // Other vertices or bone weights: more than shapes changed since, so what it has is its own.
            return SameVerticesAndWeights(currentMesh, resolved) ? resolved : currentMesh;
        }

        /// <summary>
        /// A transfer's version → the mesh it was made from, when that mesh is not a file (a mesh that lives in the scene only):
        /// a version record names its parent by file, so nothing on disk can say what such a version was made from. Kept for
        /// this Unity session, as the window's own list of first meshes was until 2026-11-20. After a restart every shape on
        /// such a version counts as its own, and a run again keeps it unless Replace existing shapes is on.
        /// </summary>
        static readonly Dictionary<Mesh, Mesh> MadeFromSceneMesh = new Dictionary<Mesh, Mesh>();

        /// <summary>
        /// The names of the shapes <paramref name="shown"/> had before the Shape Transfers on it (<see cref="MeshBeforeTransfers"/>):
        /// its own. Replace existing shapes off keeps these; a shape a transfer added is written again when it is run again.
        /// </summary>
        public static HashSet<string> OwnShapeNames(Mesh shown, SkinnedMeshRenderer renderer)
        {
            var names = new HashSet<string>();
            Mesh before = MeshBeforeTransfers(shown, renderer, quiet: true);
            for (int i = 0; before != null && i < before.blendShapeCount; i++) names.Add(before.GetBlendShapeName(i));
            return names;
        }

        /// <summary>
        /// Two meshes with the same vertex positions and bone weights: one was made from the other by adding shapes only.
        /// True when one cannot be read (the write's own check stops it).
        /// </summary>
        internal static bool SameVerticesAndWeights(Mesh a, Mesh b)
        {
            if (a == null || b == null || a.vertexCount != b.vertexCount) return false;
            if (!a.isReadable || !b.isReadable) return true;
            Vector3[] va = a.vertices, vb = b.vertices;
            for (int i = 0; i < va.Length; i++) if ((va[i] - vb[i]).sqrMagnitude > 1e-12f) return false;
            BoneWeight[] wa = a.boneWeights, wb = b.boneWeights;
            if (wa.Length != wb.Length) return false;
            for (int i = 0; i < wa.Length; i++) if (!wa[i].Equals(wb[i])) return false;
            return true;
        }

        /// <summary>
        /// Put <paramref name="original"/>, the mesh a renderer showed before a run (Revert Last Run) or before its transfers
        /// (Copy to Component's revert), back on <paramref name="renderer"/>, only when the cached-original guard allows it
        /// (<see cref="LineageTransferOutput.MayReturnTo"/>). Returns the renderer's mesh after the
        /// call: <paramref name="original"/> when it went back, otherwise the mesh it keeps. No run calls this before it
        /// writes: a run writes onto what the renderer shows (the owner, 2026-11-20).
        /// <paramref name="carry"/>: when it goes back, the slider values the renderer had are kept there first (a renderer
        /// already in it keeps its earlier values), for a write that follows (<see cref="TransferRequest.CarriedWeights"/>).
        /// </summary>
        public static Mesh ReturnToOriginal(SkinnedMeshRenderer renderer, Mesh original, string undoLabel,
            Dictionary<SkinnedMeshRenderer, Dictionary<string, float>> carry = null)
        {
            if (renderer == null) return null;
            Mesh current = renderer.sharedMesh;
            if (original == null || current == original) return current;
            if (!LineageTransferOutput.MayReturnTo(current, original, out string why))
            {
                Debug.Log($"[Shape Transfer] '{renderer.name}' keeps '{(current != null ? current.name : "no mesh")}' " +
                          $"instead of going back to '{original.name}': {why}.");
                return current;
            }
            if (carry != null && !carry.ContainsKey(renderer)) carry[renderer] = ShapeWeightsByName.Read(renderer);
            if (!string.IsNullOrEmpty(undoLabel)) Undo.RecordObject(renderer, undoLabel);
            ShapeWeightsByName.SetMesh(renderer, original);   // weights by name: an Override moved shapes (2.1.0)
            return original;
        }

        /// <summary>
        /// Add blendshapes to a target mesh and save as a new asset.
        /// Returns the mapping for later revert operations, or null if skipped.
        /// When baseMesh is provided, the clone is made from that mesh instead of
        /// the renderer's current sharedMesh (the callers pass the mesh the renderer shows:
        /// transfers compound, the owner, 2026-11-20). The mapping's original is that mesh,
        /// so a revert goes back to the result before this write.
        /// The output is always a new version (<see cref="SafeMeshWriter"/>): nothing is
        /// overwritten, so <paramref name="overwriteAsset"/>, <paramref name="usedOutputPaths"/> and
        /// <paramref name="deferSave"/> no longer change anything. Returns null when the write
        /// failed; the renderer is then left as it was. <paramref name="carriedWeights"/>: the slider values from before the
        /// run went back to its start mesh (<see cref="TransferRequest.CarriedWeights"/>); each shape takes its name's value
        /// there first, then the renderer's.
        /// </summary>
        public static MeshAssetMapping WriteBlendShapes(
            SkinnedMeshRenderer targetRenderer,
            List<(string name, float weight, Vector3[] deltaVerts, Vector3[] deltaNormals, Vector3[] deltaTangents)> blendShapes,
            bool overrideExisting,
            string outputFolder = null,
            Mesh baseMesh = null,
            bool overwriteAsset = true,
            HashSet<string> usedOutputPaths = null,
            bool deferSave = false,
            IReadOnlyDictionary<string, float> carriedWeights = null)
        {
            Mesh originalMesh = baseMesh != null ? baseMesh : targetRenderer.sharedMesh;

            // Clone the mesh. The file name advances on the source's lineage, with the renderer
            // name added only when it tells two targets apart; the mesh object is named after the
            // lineage, which is how a transfer output is told from a Mesh Editor save.
            Mesh newMesh = Object.Instantiate(originalMesh);
            newMesh.name = LineageTransferOutput.ResolveMeshObjectName(originalMesh);

            // Add or override blendshapes.
            // When overriding multiple shapes, do ONE rebuild that excludes all of them
            // instead of rebuilding the mesh once per shape (previously O(K·N) frame copies
            // for K overrides on a mesh with N shapes).
            if (overrideExisting && blendShapes.Count > 0)
            {
                var overrideNames = new HashSet<string>();
                for (int i = 0; i < blendShapes.Count; i++)
                    overrideNames.Add(blendShapes[i].name);

                var excludeIndices = new HashSet<int>();
                for (int i = 0; i < newMesh.blendShapeCount; i++)
                {
                    if (overrideNames.Contains(newMesh.GetBlendShapeName(i)))
                        excludeIndices.Add(i);
                }
                if (excludeIndices.Count > 0)
                    newMesh = RebuildMeshWithoutBlendShapes(newMesh, excludeIndices);

                foreach (var (name, weight, deltaVerts, deltaNormals, deltaTangents) in blendShapes)
                    newMesh.AddBlendShapeFrame(name, weight, deltaVerts, deltaNormals, deltaTangents);
            }
            else
            {
                // SkipExisting path — only add shapes not already present.
                var existingNames = new HashSet<string>();
                for (int i = 0; i < newMesh.blendShapeCount; i++)
                    existingNames.Add(newMesh.GetBlendShapeName(i));

                foreach (var (name, weight, deltaVerts, deltaNormals, deltaTangents) in blendShapes)
                {
                    if (existingNames.Contains(name)) continue;
                    newMesh.AddBlendShapeFrame(name, weight, deltaVerts, deltaNormals, deltaTangents);
                }
            }

            // The safe writer picks the next free version, checks every path and never replaces a
            // file, so there is nothing to skip (overwriteAsset) or to make unique (usedOutputPaths):
            // a second target of one batch sees the first one's file on disk. It carries the source's
            // polygon and weld records and its vertex-group file into the output.
            MeshWriteResult written = LineageTransferOutput.Write(newMesh, originalMesh, outputFolder,
                targetRenderer.gameObject.name, includeRendererTag: true, objectNamedAfterLineage: true,
                markAsTransferOutput: true, MeshOperation.Transfer);
            if (!written.Success)
            {
                Debug.LogError($"[Shape Transfer] '{targetRenderer.gameObject.name}' was not written: {written.Failure}");
                if (!EditorUtility.IsPersistent(newMesh)) Object.DestroyImmediate(newMesh);
                return null;
            }
            string assetPath = written.Outputs[0].AssetPath;
            usedOutputPaths?.Add(assetPath.ToLowerInvariant());
            // Made from a mesh that is not a file: noted for this session, so its own shapes can still be told (MeshBeforeTransfers).
            if (!EditorUtility.IsPersistent(originalMesh)) MadeFromSceneMesh[newMesh] = originalMesh;

            // Re-point renderer
            Undo.RecordObject(targetRenderer, "BlendShape Transfer");
            ShapeWeightsByName.SetMesh(targetRenderer, newMesh, carriedWeights);   // weights by name: Override moves the replaced shapes to the end; Apply again carries (2.1.0)

            return new MeshAssetMapping
            {
                Renderer = targetRenderer,
                OriginalMesh = originalMesh,
                GeneratedMesh = newMesh,
                GeneratedAssetPath = assetPath
            };
        }

        /// <summary>
        /// Add blendshapes to a target mesh in memory without creating asset files.
        /// Used during VRChat build/upload where the hierarchy is a temporary clone.
        /// Returns the new mesh instance (caller assigns to renderer.sharedMesh).
        /// </summary>
        /// <remarks>
        /// This path intentionally bypasses <see cref="LineageTransferOutput"/>:
        /// build-mode runs against a throwaway avatar clone that is destroyed
        /// post-upload, so writing versioned <c>.mesh</c> files would leak
        /// disk artifacts and bump version numbers without any user-facing
        /// benefit. The renderer's mask reference (<c>MaskSpec.MaskName</c>)
        /// resolves through <c>VertexGroupAsset.Read</c> on the source
        /// mesh — that lookup uses the renderer's currently-assigned mesh,
        /// which at build time is whichever versioned asset the user authored
        /// against, so the group file survives without any extra wiring.
        /// Do NOT add lineage/sidecar copying here.
        /// </remarks>
        public static Mesh WriteBlendShapesInMemory(
            Mesh baseMesh,
            List<(string name, float weight, Vector3[] deltaVerts, Vector3[] deltaNormals, Vector3[] deltaTangents)> blendShapes,
            bool overrideExisting)
        {
            Mesh newMesh = Object.Instantiate(baseMesh);
            newMesh.name = LineageTransferOutput.ResolveMeshObjectName(baseMesh);

            // Single-pass override: rebuild excluding all override targets at once,
            // then add the new shapes (avoids O(K·N) frame copies on large meshes).
            if (overrideExisting && blendShapes.Count > 0)
            {
                var overrideNames = new HashSet<string>();
                for (int i = 0; i < blendShapes.Count; i++)
                    overrideNames.Add(blendShapes[i].name);

                var excludeIndices = new HashSet<int>();
                for (int i = 0; i < newMesh.blendShapeCount; i++)
                {
                    if (overrideNames.Contains(newMesh.GetBlendShapeName(i)))
                        excludeIndices.Add(i);
                }
                if (excludeIndices.Count > 0)
                    newMesh = RebuildMeshWithoutBlendShapes(newMesh, excludeIndices);

                foreach (var (name, weight, deltaVerts, deltaNormals, deltaTangents) in blendShapes)
                    newMesh.AddBlendShapeFrame(name, weight, deltaVerts, deltaNormals, deltaTangents);
            }
            else
            {
                var existingNames = new HashSet<string>();
                for (int i = 0; i < newMesh.blendShapeCount; i++)
                    existingNames.Add(newMesh.GetBlendShapeName(i));

                foreach (var (name, weight, deltaVerts, deltaNormals, deltaTangents) in blendShapes)
                {
                    if (existingNames.Contains(name)) continue;
                    newMesh.AddBlendShapeFrame(name, weight, deltaVerts, deltaNormals, deltaTangents);
                }
            }

            return newMesh;
        }

        /// <summary>
        /// Put the renderer back on the mesh the transfer started from, only while it still shows
        /// this transfer's output and the cached-original guard allows it (<see cref="ReturnToOriginal"/>).
        /// The generated file is kept: files are never deleted (Docs/24, rule 7); a Mesh Editor
        /// version may have been made from it since.
        /// </summary>
        public static void Revert(MeshAssetMapping mapping)
        {
            if (mapping?.Renderer == null || mapping.OriginalMesh == null) return;
            if (mapping.Renderer.sharedMesh != mapping.GeneratedMesh)
            {
                Debug.Log($"[Shape Transfer] '{mapping.Renderer.name}' no longer shows the transfer's output " +
                          $"'{mapping.GeneratedAssetPath}', so it was left as it is.");
                return;
            }
            ReturnToOriginal(mapping.Renderer, mapping.OriginalMesh, "Revert BlendShape Transfer");
        }

        /// <summary>
        /// Rebuild a mesh excluding a specific blendshape index.
        /// This is necessary because Unity doesn't support removing individual blendshapes.
        /// </summary>
        private static Mesh RebuildMeshWithoutBlendShape(Mesh source, int excludeIndex)
        {
            var single = new HashSet<int> { excludeIndex };
            return RebuildMeshWithoutBlendShapes(source, single);
        }

        /// <summary>
        /// Rebuild a mesh excluding any blendshape whose index is in <paramref name="excludeIndices"/>.
        /// One pass over the source's shapes, regardless of how many are excluded — avoids the
        /// quadratic blow-up caused by calling <see cref="RebuildMeshWithoutBlendShape"/> per shape.
        /// </summary>
        private static Mesh RebuildMeshWithoutBlendShapes(Mesh source, HashSet<int> excludeIndices)
        {
            Mesh result = Object.Instantiate(source);
            result.ClearBlendShapes();

            int vertCount = source.vertexCount;
            int shapeCount = source.blendShapeCount;
            for (int i = 0; i < shapeCount; i++)
            {
                if (excludeIndices.Contains(i)) continue;

                string name = source.GetBlendShapeName(i);
                int frameCount = source.GetBlendShapeFrameCount(i);

                for (int f = 0; f < frameCount; f++)
                {
                    float weight = source.GetBlendShapeFrameWeight(i, f);
                    var dv = new Vector3[vertCount];
                    var dn = new Vector3[vertCount];
                    var dt = new Vector3[vertCount];
                    source.GetBlendShapeFrameVertices(i, f, dv, dn, dt);
                    result.AddBlendShapeFrame(name, weight, dv, dn, dt);
                }
            }

            return result;
        }

    }
}
