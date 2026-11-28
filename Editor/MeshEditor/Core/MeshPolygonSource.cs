using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// WHERE A MESH'S POLYGONS COME FROM at entry (Docs/25). The owner's decision of 2026-10-09:
    /// the polygons are kept with the mesh, and the FBX is read only for a mesh that has none yet.
    ///
    /// | Order | Source | Used when |
    /// |---|---|---|
    /// | 1 | The record saved inside the mesh's own file (<see cref="MeshPolygons"/>) | It passes its identity check against this mesh's triangles |
    /// | 2 | The FBX the mesh was imported from | The mesh is one of the FBX's own meshes: its positions are the file's, so they can be matched |
    /// | 3 | The FBX the mesh's lineage started from | A version saved before polygons were kept: the FBX mesh whose triangles are exactly this mesh's is matched, never this mesh's own (possibly sculpted) positions |
    /// | 4 | None | The mesh's triangles are its faces; the reason is kept for the run log and the window |
    ///
    /// The transform from the file's points to Unity's vertices comes from the importer's settings
    /// (<see cref="FbxImportTransform"/>), never from a search: a mirror-symmetric part would match
    /// its own mirror image as well (Docs/25, critique F8). A mesh that does not fit is refused,
    /// with the reason, rather than guessed.
    /// </summary>
    public static class MeshPolygonSource
    {
        /// <summary>The matcher's version, stored with every match so a later fix can tell old records from new.</summary>
        public const int MatcherVersion = 1;

        /// <summary>One read of each FBX per entry, however many meshes come from it (17 from one outfit file).</summary>
        public sealed class FileCache
        {
            internal readonly Dictionary<string, FbxDocument> Documents = new Dictionary<string, FbxDocument>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, string> Failures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, ulong> ContentHashes = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
            /// <summary>Milliseconds spent reading files.</summary>
            public double ReadMilliseconds;
        }

        /// <summary>The polygons of <paramref name="mesh"/>, or null; <paramref name="description"/> says where they came from or why there are none.</summary>
        public static PolygonData Resolve(Mesh mesh, FileCache cache, out PolygonSourceInfo source, out string description)
        {
            source = null;
            if (mesh == null) { description = "no mesh"; return null; }
            cache ??= new FileCache();

            // 1. The record kept with the mesh.
            string stored = null;
            MeshPolygons record = MeshPolygons.FindIn(mesh);
            if (record != null)
            {
                if (record.TryRead(mesh, out PolygonData data, out string problem))
                {
                    source = record.Source;
                    description = $"kept with the mesh ({record.Source?.Describe() ?? "source unknown"})";
                    return data;
                }
                stored = $"the record kept with the mesh was not used: {problem}";
            }

            // 2. One of the FBX's own meshes.
            string path = AssetDatabase.GetAssetPath(mesh);
            if (IsFbx(path))
            {
                PolygonData data = FromFbx(path, mesh, cache, out source, out description);
                if (stored != null) description = $"{stored}; {description}";
                return data;
            }

            // 3. A version saved before polygons were kept: its lineage's FBX, through identical triangles.
            // By identity first (a lineage that records this mesh as one of its versions), then by name.
            MeshLineage lineage = string.IsNullOrEmpty(path) ? null : MeshLineage.FindRecordOf(mesh, out _) ?? MeshLineage.TryLoad(mesh);
            string fbxPath = lineage != null && !string.IsNullOrEmpty(lineage.SourceAssetGuid)
                ? AssetDatabase.GUIDToAssetPath(lineage.SourceAssetGuid) : null;
            if (IsFbx(fbxPath))
            {
                Mesh twin = FindSameTriangles(fbxPath, mesh);
                if (twin != null)
                {
                    PolygonData data = FromFbx(fbxPath, twin, cache, out source, out description);
                    description = $"{(stored != null ? stored + "; " : "")}from its lineage's FBX, whose mesh '{twin.name}' has the same triangles: {description}";
                    return data;
                }
                description = $"{(stored != null ? stored + "; " : "")}no mesh in its lineage's FBX ({fbxPath}) has the same triangles any more";
                return null;
            }

            description = stored ?? (string.IsNullOrEmpty(path)
                ? "the mesh is not saved in the project, and no FBX is known for it"
                : "no FBX is known for this mesh (it was not imported from one, and no polygons were kept with it)");
            return null;
        }

        static bool IsFbx(string path) => !string.IsNullOrEmpty(path) && path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);

        /// <summary>The mesh in <paramref name="fbxPath"/> whose triangles are exactly <paramref name="mesh"/>'s (its topology hash), or null.</summary>
        static Mesh FindSameTriangles(string fbxPath, Mesh mesh)
        {
            ulong hash = MeshTopologyHash.V1(mesh);
            foreach (UnityEngine.Object o in AssetDatabase.LoadAllAssetsAtPath(fbxPath))
                if (o is Mesh m && m.vertexCount == mesh.vertexCount && m.subMeshCount == mesh.subMeshCount && MeshTopologyHash.V1(m) == hash)
                    return m;
            return null;
        }

        /// <summary>Match <paramref name="fbxMesh"/>, one of the FBX's own meshes, to the file's polygons.</summary>
        static PolygonData FromFbx(string fbxPath, Mesh fbxMesh, FileCache cache, out PolygonSourceInfo source, out string description)
        {
            source = null;
            var importer = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
            if (importer == null) { description = $"{fbxPath} has no model importer"; return null; }
            if (importer.meshCompression != ModelImporterMeshCompression.Off)
            {
                description = $"{fbxPath} is imported with Mesh Compression ({importer.meshCompression}), which moves vertices; turn it off to get its polygons";
                return null;
            }
            if (importer.keepQuads)
            {
                description = $"{fbxPath} is imported with Keep Quads";
                return null;
            }

            FbxDocument document = Read(fbxPath, cache, out string failure);
            if (document == null) { description = failure; return null; }

            List<FbxMeshModel> candidates = document.MeshModelsForUnityMesh(fbxMesh.name);
            if (candidates.Count == 0)
            {
                description = $"no model named '{fbxMesh.name}' in {fbxPath}" +
                    (fbxMesh.name.Contains("_MeshPart") ? " (the mesh was split by the 16-bit index format)" : "");
                return null;
            }

            Matrix4x4 transform = FbxImportTransform.For(importer, document);
            var uv = new List<Vector2>();
            fbxMesh.GetUVs(0, uv);
            Vector3[] vertices = fbxMesh.vertices;
            int[] triangles = fbxMesh.triangles;
            int triangleCount = triangles.Length / 3;

            PolygonMatchResult best = null;
            FbxMeshModel bestModel = null;
            string lastProblem = null;
            foreach (FbxMeshModel model in candidates)
            {
                FbxPolygonMesh polygons;
                try { polygons = model.PolygonMesh; }
                catch (FbxFormatException e) { lastProblem = e.Message; continue; }
                if (polygons == null) { lastProblem = $"model '{model.Name}' has no mesh geometry"; continue; }

                // Blender's import leaves out polygons with fewer than 3 corners (loose edges), and
                // so does Unity's; the order of the rest is kept, which the walks depend on.
                KeepFaces(polygons, out int[] start, out int[] points, out float[] cornerUv, out int fileTriangles);
                if (fileTriangles < triangleCount)
                {
                    lastProblem = $"model '{model.Name}' has {fileTriangles} triangles' worth of polygons; the mesh has {triangleCount}";
                    continue;
                }
                PolygonMatchResult result;
                try
                {
                    result = PolygonMatcher.Match(polygons.Points, start, points, cornerUv, transform, vertices, uv.ToArray(), triangles);
                }
                catch (ArgumentException e) { lastProblem = $"model '{model.Name}': {e.Message}"; continue; }
                if (best == null || result.StandaloneTriangleCount < best.StandaloneTriangleCount)
                {
                    best = result;
                    bestModel = model;
                }
                if (result.Complete) break;
            }
            if (best == null || best.Data == null)
            {
                description = lastProblem ?? $"the polygons of {fbxPath} did not match the mesh '{fbxMesh.name}'";
                return null;
            }

            source = new PolygonSourceInfo
            {
                FbxGuid = AssetDatabase.AssetPathToGUID(fbxPath),
                FbxContentHash = cache.ContentHashes.TryGetValue(fbxPath, out ulong hash) ? hash : 0,
                ModelName = bestModel.Name,
                FbxModelId = bestModel.ModelId,
                Transform = FormatMatrix(transform),
                ImportSettings = string.Format(CultureInfo.InvariantCulture,
                    "convert units {0}, scale factor {1}, bake axis conversion {2}, weld {3}, optimize {4}/{5}, index format {6}",
                    importer.useFileScale, importer.globalScale, importer.bakeAxisConversion, importer.weldVertices,
                    importer.optimizeMeshPolygons, importer.optimizeMeshVertices, importer.indexFormat),
                PolygonCount = best.PolygonCount,
                TrianglesMatched = best.MatchedTriangleCount,
                StandaloneTriangles = best.StandaloneTriangleCount,
                MatcherVersion = MatcherVersion,
                MatchedAtUtc = PolygonSourceInfo.FormatUtc(DateTime.UtcNow),
            };
            description = $"matched from {fbxPath}, model '{bestModel.Name}': {best.Summary}";
            return best.Data;
        }

        static FbxDocument Read(string fbxPath, FileCache cache, out string failure)
        {
            failure = null;
            if (cache.Documents.TryGetValue(fbxPath, out FbxDocument document)) return document;
            if (cache.Failures.TryGetValue(fbxPath, out failure)) return null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                byte[] bytes = File.ReadAllBytes(Path.GetFullPath(fbxPath));
                document = FbxReader.Read(bytes);
                cache.ContentHashes[fbxPath] = Fnv1a64.OfBytes(bytes);
                cache.Documents[fbxPath] = document;
                return document;
            }
            catch (Exception e) when (e is FbxFormatException || e is IOException || e is UnauthorizedAccessException)
            {
                failure = $"{fbxPath} could not be read: {e.Message}";
                cache.Failures[fbxPath] = failure;
                return null;
            }
            finally
            {
                cache.ReadMilliseconds += clock.Elapsed.TotalMilliseconds;
            }
        }

        /// <summary>The file's polygons with 3 or more corners, in file order, with their corner UVs.</summary>
        static void KeepFaces(FbxPolygonMesh polygons, out int[] start, out int[] points, out float[] cornerUv, out int triangles)
        {
            var startList = new List<int> { 0 };
            var pointList = new List<int>(polygons.CornerCount);
            var uvList = polygons.CornerUv != null ? new List<float>(polygons.CornerCount * 2) : null;
            triangles = 0;
            for (int p = 0; p < polygons.PolygonCount; p++)
            {
                int size = polygons.PolygonSize(p);
                if (size < 3) continue;
                int first = polygons.PolygonStart[p];
                for (int i = first; i < first + size; i++)
                {
                    pointList.Add(polygons.PolygonPoints[i]);
                    if (uvList != null) { uvList.Add(polygons.CornerUv[2 * i]); uvList.Add(polygons.CornerUv[2 * i + 1]); }
                }
                startList.Add(pointList.Count);
                triangles += size - 2;
            }
            start = startList.ToArray();
            points = pointList.ToArray();
            cornerUv = uvList?.ToArray();
        }

        static string FormatMatrix(Matrix4x4 m) => string.Format(CultureInfo.InvariantCulture,
            "[{0:G6} {1:G6} {2:G6} {3:G6}; {4:G6} {5:G6} {6:G6} {7:G6}; {8:G6} {9:G6} {10:G6} {11:G6}]",
            m.m00, m.m01, m.m02, m.m03, m.m10, m.m11, m.m12, m.m13, m.m20, m.m21, m.m22, m.m23);
    }
}
