using BaviGeometry.Common;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// Builds the output mesh and writes it. The target mesh asset is never changed: the output
    /// is a clone with the shapes rebuilt once, replaced shapes kept in their place.
    /// </summary>
    /// <remarks>
    /// The file is named like a Mesh Editor save (<c>{lineage}_vN.mesh</c>, mesh name equal to
    /// the file name) and carries no transfer label, so Advanced Shape Transfer counts the shapes
    /// added here as the mesh's own: with Replace existing shapes off it keeps them. (Until
    /// 2026-11-20 its window went back past labelled outputs before a run, which would have
    /// dropped these shapes; it now writes onto the mesh the renderer shows.)
    /// </remarks>
    public static class SimpleShapeWriter
    {
        /// <summary>One shape in the output: taken from a source shape, or the basis difference.</summary>
        internal sealed class ShapeJob
        {
            public string Name;
            public int SourceIndex = -1;
            public Vector3[] BasisDifference;
        }

        /// <summary>The shapes a request adds, in source order, with the basis difference last.</summary>
        internal static List<ShapeJob> Jobs(SimpleTransferRequest request)
        {
            var jobs = new List<ShapeJob>();
            var names = new HashSet<string>();
            foreach (int index in request.ShapeIndices)
            {
                if (index < 0 || index >= request.SourceMesh.blendShapeCount) continue;
                string name = request.SourceMesh.GetBlendShapeName(index);
                if (names.Add(name)) jobs.Add(new ShapeJob { Name = name, SourceIndex = index });
            }
            if (request.AddBasisDifference && !string.IsNullOrWhiteSpace(request.BasisDifferenceName))
            {
                string name = request.BasisDifferenceName.Trim();
                jobs.RemoveAll(j => j.Name == name);
                jobs.Add(new ShapeJob { Name = name });
            }
            return jobs;
        }

        /// <summary>
        /// The mesh the transfer would write, in memory. The caller owns (and destroys) it.
        /// The target keeps its shape order: a replaced shape stays where it was, new shapes follow.
        /// </summary>
        public static Mesh BuildMesh(SimpleTransferRequest request)
        {
            var jobs = Jobs(request);
            Mesh original = request.TargetMesh;
            Mesh result = Object.Instantiate(original);
            result.name = original.name;

            var byName = new Dictionary<string, ShapeJob>();
            foreach (var job in jobs) byName[job.Name] = job;
            bool replacesAny = false;
            for (int i = 0; i < original.blendShapeCount && !replacesAny; i++)
                replacesAny = byName.ContainsKey(original.GetBlendShapeName(i));

            int n = original.vertexCount;
            var buffers = new Buffers(request.SourceMesh.vertexCount, n);
            var written = new HashSet<string>();
            if (request.ClearExistingShapes || replacesAny)
            {
                result.ClearBlendShapes();
                if (!request.ClearExistingShapes)
                {
                    for (int i = 0; i < original.blendShapeCount; i++)
                    {
                        string name = original.GetBlendShapeName(i);
                        if (byName.TryGetValue(name, out var job))
                        {
                            AddJob(result, request, job, buffers);
                            written.Add(name);
                            continue;
                        }
                        for (int f = 0; f < original.GetBlendShapeFrameCount(i); f++)
                        {
                            original.GetBlendShapeFrameVertices(i, f, buffers.TargetDeltas, buffers.TargetNormals, buffers.TargetTangents);
                            result.AddBlendShapeFrame(name, original.GetBlendShapeFrameWeight(i, f),
                                buffers.TargetDeltas, buffers.TargetNormals, buffers.TargetTangents);
                        }
                    }
                }
            }
            foreach (var job in jobs)
                if (written.Add(job.Name)) AddJob(result, request, job, buffers);
            result.RecalculateBounds();
            return result;
        }

        sealed class Buffers
        {
            public readonly Vector3[] SourceDeltas, SourceNormals, SourceTangents;
            public readonly Vector3[] TargetDeltas, TargetNormals, TargetTangents;

            public Buffers(int sourceCount, int targetCount)
            {
                SourceDeltas = new Vector3[sourceCount];
                SourceNormals = new Vector3[sourceCount];
                SourceTangents = new Vector3[sourceCount];
                TargetDeltas = new Vector3[targetCount];
                TargetNormals = new Vector3[targetCount];
                TargetTangents = new Vector3[targetCount];
            }
        }

        static void AddJob(Mesh result, SimpleTransferRequest request, ShapeJob job, Buffers b)
        {
            if (job.SourceIndex < 0)
            {
                job.BasisDifference ??= ShapeDeltaMapper.BasisDifference(request.Map, request.Source, request.Target);
                System.Array.Clear(b.TargetNormals, 0, b.TargetNormals.Length);
                System.Array.Clear(b.TargetTangents, 0, b.TargetTangents.Length);
                result.AddBlendShapeFrame(job.Name, 100f, job.BasisDifference, b.TargetNormals, b.TargetTangents);
                return;
            }
            Mesh source = request.SourceMesh;
            for (int f = 0; f < source.GetBlendShapeFrameCount(job.SourceIndex); f++)
            {
                source.GetBlendShapeFrameVertices(job.SourceIndex, f, b.SourceDeltas, b.SourceNormals, b.SourceTangents);
                ShapeDeltaMapper.Map(request.Map, request.Source, b.SourceDeltas, b.SourceNormals, b.SourceTangents,
                    request.DeltaRotation, request.EffectiveDeltaScale, b.TargetDeltas, b.TargetNormals, b.TargetTangents);
                result.AddBlendShapeFrame(job.Name, source.GetBlendShapeFrameWeight(job.SourceIndex, f),
                    b.TargetDeltas, b.TargetNormals, b.TargetTangents);
            }
        }

        /// <summary>
        /// The path the write would use, without creating folders: the same plan the write makes
        /// (<see cref="LineageTransferOutput.ResolveAssetPath"/>), which plans again at write time,
        /// so a file that appears in between is never replaced. Null when the write would be refused.
        /// </summary>
        public static string PreviewPath(Mesh target, string outputFolder)
            => LineageTransferOutput.ResolveAssetPath(target, outputFolder, null, false);

        /// <summary>
        /// Builds, writes through the safe writer (<see cref="SafeMeshWriter"/>) and, when a renderer
        /// is given, repoints. A failed write throws with the reason (the run reports it), leaves
        /// the renderer as it was and replaces no file. The target's polygon and weld records and
        /// its vertex-group file go with the output.
        /// </summary>
        public static SimpleTransferResult Write(SimpleTransferRequest request) => Write(request, null);

        /// <summary>
        /// Writes <paramref name="generated"/> (the mesh Generate built, written as it is) or, when null, a mesh built here.
        /// A generated mesh is never destroyed on a failed write: the window still shows it.
        ///
        /// | Case | What is written | Why |
        /// |---|---|---|
        /// | The generated mesh was never written | That mesh itself | What the viewer showed is what is on disk |
        /// | It is a file already (Apply, then Ctrl+Z or Restore…, then Apply again) | A copy of it, as the next version | A version is a new object: the save system refuses a mesh that is already an asset, and the first file is never changed (2026-11-20: the second Apply failed with "already an asset") |
        /// </summary>
        public static SimpleTransferResult Write(SimpleTransferRequest request, Mesh generated)
        {
            var result = new SimpleTransferResult();
            bool writtenBefore = generated != null && EditorUtility.IsPersistent(generated);
            Mesh built = generated == null ? BuildMesh(request) : writtenBefore ? Object.Instantiate(generated) : generated;
            bool heldByTheWindow = generated != null && !writtenBefore;   // in memory, HideAndDontSave until now
            if (heldByTheWindow) generated.hideFlags = HideFlags.None;
            if (writtenBefore) built.name = generated.name;   // Instantiate adds "(Clone)"
            MeshWriteResult written = LineageTransferOutput.Write(built, request.TargetMesh, request.OutputFolder, null,
                includeRendererTag: false, objectNamedAfterLineage: false, markAsTransferOutput: false, MeshOperation.Transfer);
            if (!written.Success)
            {
                // The window's own mesh stays in memory for another try. A saved version is never hidden or kept from
                // saving (2026-11-20: the failed second Apply marked the first Apply's file HideAndDontSave).
                if (heldByTheWindow) generated.hideFlags = HideFlags.HideAndDontSave;
                else if (!EditorUtility.IsPersistent(built)) Object.DestroyImmediate(built);
                throw new System.InvalidOperationException(written.Failure);
            }
            result.AssetPath = written.Outputs[0].AssetPath;
            result.Mesh = built;
            result.ShapesWritten = Jobs(request).Count;
            result.RendererRepointed = Repoint(request.TargetRenderer, built);
            result.Success = true;
            return result;
        }

        static bool Repoint(Renderer renderer, Mesh mesh)
        {
            Component changed;
            switch (renderer)
            {
                case SkinnedMeshRenderer skinned:
                    Undo.RecordObject(skinned, "Simple Shape Transfer");
                    // The sliders by name (2.1.0, Docs/46): with Clear existing shapes the new mesh has other shapes in other
                    // places, and Unity keeps the values by place (Smile's 100 went to Big).
                    ShapeWeightsByName.SetMesh(skinned, mesh);
                    changed = skinned;
                    break;
                case MeshRenderer plain:
                    var filter = plain.GetComponent<MeshFilter>();
                    if (filter == null) return false;
                    Undo.RecordObject(filter, "Simple Shape Transfer");
                    filter.sharedMesh = mesh;
                    changed = filter;
                    break;
                default:
                    return false;
            }
            // A prefab instance keeps the change only as a recorded override; a prefab asset only
            // when marked dirty. Without this, an avatar prefab would lose the new mesh.
            if (PrefabUtility.IsPartOfPrefabInstance(changed))
                PrefabUtility.RecordPrefabInstancePropertyModifications(changed);
            if (EditorUtility.IsPersistent(changed))
            {
                EditorUtility.SetDirty(changed);
                AssetDatabase.SaveAssets();
            }
            return true;
        }
    }
}
