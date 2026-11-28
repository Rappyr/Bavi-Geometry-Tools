using System;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE POLYGON RECORD: a mesh version's own polygons (Docs/25, the owner's decision 1),
    /// kept as a hidden sub-asset inside the version's <c>.mesh</c> file. Being in the same file,
    /// it moves, copies, renames and exports with the mesh; a renderer's reference to the mesh
    /// does not change. Matching to the source FBX is how a mesh gets its polygons the first time;
    /// after that the record is the authority.
    ///
    /// | Field | What |
    /// |---|---|
    /// | <see cref="SchemaVersion"/> | 1. A record with another schema is not read |
    /// | <see cref="VertexCount"/>, <see cref="SubMeshCount"/>, <see cref="TriangleCount"/>, <see cref="TopologyHash"/> | The identity of the triangles the record was made for |
    /// | <see cref="Packed"/> | The <see cref="PolygonData"/>, packed (<see cref="PolygonPacking"/>) |
    /// | <see cref="Source"/> | Where the polygons came from; never part of the identity |
    /// | <see cref="Owner"/> | The Mesh in the same file. A reference inside one file stays local, so a copy's record points at the copy's mesh |
    ///
    /// THE IDENTITY CHECK (<see cref="TryRead"/>): the record's polygons belong to a mesh when
    ///
    /// | Rule | Holds when |
    /// |---|---|
    /// | 1 | The schema is one this code reads |
    /// | 2 | The vertex and submesh counts equal the mesh's, and every submesh holds triangles |
    /// | 3 | The triangle count equals the mesh's (<c>mesh.triangles.Length / 3</c>) |
    /// | 4 | <see cref="TopologyHash"/> equals <see cref="MeshTopologyHash.V1(Mesh)"/> of the mesh |
    /// | 5 | The packed data is for that many triangles, unpacks, and passes <see cref="PolygonData.Validate"/> |
    ///
    /// A record that fails is not used and is never deleted or rewritten: the caller falls back
    /// to the source FBX or to triangles and says which rule failed. The check never throws and
    /// logs nothing: damaged bytes, a hostile stream and a mesh with line or point submeshes all
    /// come back as a refusal with its reason (Unity logs an error when <c>mesh.triangles</c> meets
    /// a line submesh, so rule 2 refuses those first).
    ///
    /// | Rule for code | Why |
    /// |---|---|
    /// | Find records with <see cref="FindIn"/>, never <c>LoadAssetAtPath&lt;MeshPolygons&gt;</c> | A hidden sub-asset is invisible to <c>LoadAssetAtPath&lt;T&gt;</c> (measured: it returns null) |
    /// | Ask <c>GetAssetPath</c> which file holds a record, not <c>IsSubAsset</c> | <c>IsSubAsset</c> is false for the hidden record (measured) |
    /// | Treat a loaded record as read-only; use what <see cref="TryRead"/> returns | A loaded record edited in memory keeps the edit through a reimport (measured) |
    /// | A saved version is never opened again to add a record | Versions are written once (Docs/24); <see cref="Attach"/> belongs to the writer that just made the file |
    /// | Never change this script's GUID (<c>464ea6a0dca14002aec1f64c5cd93bbd</c>), class name, namespace or field names | Stored records find their class by the GUID and class name, and their values by the field names; a change orphans or empties every record in every project (a test pins the GUID and class) |
    /// | Compare records by their unpacked data, never by <see cref="Packed"/> bytes across Unity versions | Deflate's output may differ between runtimes; the data cannot |
    ///
    /// WITHOUT THE PACKAGE (removed, or this script missing) the record is an orphan inside the
    /// file: the mesh still loads and renders, nothing is logged, a re-save keeps the orphan, and
    /// the record is valid again once the script is back (measured; a test pins it).
    /// </summary>
    public sealed class MeshPolygons : ScriptableObject
    {
        public const int CurrentSchemaVersion = 1;

        public int SchemaVersion;
        public int VertexCount;
        public int SubMeshCount;
        public int TriangleCount;
        public ulong TopologyHash;
        [HideInInspector] public byte[] Packed;
        public PolygonSourceInfo Source = new PolygonSourceInfo();
        public Mesh Owner;

        /// <summary>
        /// A new record for <paramref name="mesh"/>'s triangles, not yet in any file. Throws when
        /// <paramref name="data"/> has another triangle count or fails <see cref="PolygonData.Validate"/>:
        /// a record is never made from data that would fail its own check.
        /// </summary>
        public static MeshPolygons Create(Mesh mesh, PolygonData data, PolygonSourceInfo source)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (!Fits(mesh, data, out int[] triangles, out string problem)) throw new ArgumentException(problem, nameof(data));
            return Build(mesh, triangles, data, source);
        }

        static MeshPolygons Build(Mesh mesh, int[] triangles, PolygonData data, PolygonSourceInfo source)
        {
            var record = CreateInstance<MeshPolygons>();
            record.SchemaVersion = CurrentSchemaVersion;
            record.VertexCount = mesh.vertexCount;
            record.SubMeshCount = mesh.subMeshCount;
            record.TriangleCount = triangles.Length / 3;
            record.TopologyHash = MeshTopologyHash.V1(mesh, triangles);
            record.Packed = PolygonPacking.Pack(data);
            record.Source = source != null ? source.Copy() : new PolygonSourceInfo();
            record.Owner = mesh;
            record.name = mesh.name + " Polygons";
            record.hideFlags = HideFlags.HideInHierarchy;
            return record;
        }

        /// <summary>
        /// The identity check (class summary, rules 1 to 5). True with the polygons, freshly
        /// unpacked (the caller owns them), when the record belongs to <paramref name="mesh"/>.
        /// False with the first failed rule in plain words in <paramref name="problem"/>.
        /// <see cref="Owner"/> is not part of it: a record fits any mesh with the same triangles.
        /// </summary>
        public bool TryRead(Mesh mesh, out PolygonData data, out string problem)
        {
            data = null;
            if (mesh == null) { problem = "there is no mesh to check the record against"; return false; }

            if (SchemaVersion != CurrentSchemaVersion)
            {
                problem = $"Rule 1 (schema): the record has schema {SchemaVersion}; this version of Bavi-Geometry reads schema {CurrentSchemaVersion}.";
                return false;
            }
            if (VertexCount != mesh.vertexCount)
            {
                problem = $"Rule 2 (vertices): stored for {N(VertexCount)} vertices, the mesh has {N(mesh.vertexCount)}.";
                return false;
            }
            if (SubMeshCount != mesh.subMeshCount)
            {
                problem = $"Rule 2 (submeshes): stored for {N(SubMeshCount)} submeshes, the mesh has {N(mesh.subMeshCount)}.";
                return false;
            }
            // Before mesh.triangles, which logs an error for a line or point submesh (measured).
            if (!AllTriangles(mesh, out string notTriangles))
            {
                problem = $"Rule 2 (submeshes): {notTriangles}.";
                return false;
            }
            int[] triangles = mesh.triangles;
            if (TriangleCount != triangles.Length / 3)
            {
                problem = $"Rule 3 (triangles): stored for {N(TriangleCount)} triangles, the mesh has {N(triangles.Length / 3)}.";
                return false;
            }
            if (TopologyHash != MeshTopologyHash.V1(mesh, triangles))
            {
                problem = "Rule 4 (topology hash): the counts agree, but the triangles are not the ones the record was made for " +
                          "(a triangle uses other vertices, its corners in another order, or sits elsewhere or in another submesh).";
                return false;
            }
            // The triangle count goes in, so a stream for other triangles is refused at its header,
            // before any array is made.
            if (!PolygonPacking.TryUnpack(Packed, TriangleCount, out PolygonData unpacked, out string why))
            {
                problem = $"Rule 5 (data): {why}.";
                return false;
            }
            data = unpacked;
            problem = null;
            return true;
        }

        /// <summary>
        /// The record kept for <paramref name="mesh"/> in its own file (the one whose
        /// <see cref="Owner"/> it is, since an <c>.asset</c> can hold several meshes), or null when
        /// there is none. Looks only in native asset files (<c>.mesh</c>, <c>.asset</c>), with
        /// <c>LoadAllAssetsAtPath</c>: on an FBX path that would load every mesh, material and
        /// prefab the model holds, and an FBX can never hold a record. Does not check the record;
        /// call <see cref="TryRead"/>.
        /// </summary>
        public static MeshPolygons FindIn(Mesh mesh)
        {
            if (mesh == null) return null;
            string path = AssetDatabase.GetAssetPath(mesh);
            if (!IsNativeAssetPath(path)) return null;
            foreach (UnityEngine.Object o in AssetDatabase.LoadAllAssetsAtPath(path))
                if (o is MeshPolygons record && record.Owner == mesh) return record;
            return null;
        }

        /// <summary>
        /// Adds a record of <paramref name="data"/> to the file of <paramref name="savedMeshAsset"/>,
        /// a version the caller has just written, then reads it back from disk and runs
        /// <see cref="TryRead"/> on it. False, with the reason in <paramref name="problem"/> and the
        /// file as it was, when:
        ///
        /// | Refused | Why |
        /// |---|---|
        /// | The mesh is not saved, or lives in an imported model (an FBX) | Only native asset files can hold a record |
        /// | The file already holds a record, or an object whose script is missing | Versions are written once and never rewritten; a missing script may be a record of another Bavi-Geometry version, and a second record beside it would be ambiguous once the script is back |
        /// | The data does not fit the mesh | A record is never written that would fail its own check |
        /// | The file could not be written, or what was read back differs from what was written | The written record is removed again |
        ///
        /// Only this file is saved (<c>SaveAssetIfDirty</c>), not every unsaved asset in the project.
        /// The read-back is what proves the save: when Unity cannot write the file it only logs an
        /// error, and <c>EditorUtility.IsDirty</c> is false all the same (measured with a locked file).
        /// Never throws: an exception while writing or reading back is a refusal too.
        /// </summary>
        public static bool Attach(Mesh savedMeshAsset, PolygonData data, PolygonSourceInfo source, out string problem)
        {
            if (savedMeshAsset == null) { problem = "there is no mesh to attach polygons to"; return false; }
            if (data == null) { problem = "there are no polygons to attach"; return false; }
            string path = AssetDatabase.GetAssetPath(savedMeshAsset);
            if (string.IsNullOrEmpty(path))
            {
                problem = $"the mesh '{savedMeshAsset.name}' is not saved in an asset file yet";
                return false;
            }
            if (!IsNativeAssetPath(path))
            {
                problem = $"'{path}' is an imported file; polygons can only be kept in a .mesh or .asset file";
                return false;
            }
            foreach (UnityEngine.Object o in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (o is MeshPolygons)
                {
                    problem = $"'{path}' already has a polygon record; a saved version is never rewritten";
                    return false;
                }
                // LoadAllAssetsAtPath gives null for an object whose script is missing (measured).
                if (ReferenceEquals(o, null))
                {
                    problem = $"'{path}' contains an object whose script is missing (it may be a polygon " +
                              "record of another Bavi-Geometry version); a saved version is never rewritten";
                    return false;
                }
            }
            if (!Fits(savedMeshAsset, data, out int[] triangles, out string misfit))
            {
                problem = $"the polygons do not fit '{path}': {misfit}";
                return false;
            }

            MeshPolygons record = Build(savedMeshAsset, triangles, data, source);
            byte[] written = record.Packed;
            string failure;
            try
            {
                AssetDatabase.AddObjectToAsset(record, savedMeshAsset);
                AssetDatabase.SaveAssetIfDirty(savedMeshAsset);
                MeshPolygons reloaded = ReloadFromDisk(record, savedMeshAsset);
                if (reloaded == null) failure = "the record was not found in the file after saving";
                else if (!SameBytes(reloaded.Packed, written)) failure = "the record read back from disk differs from the one written";
                else if (!reloaded.TryRead(savedMeshAsset, out PolygonData readBack, out string why)) failure = "the record read back from disk fails its check: " + why;
                else if (!SameData(readBack, data, out string difference)) failure = "the polygons read back from disk differ from the ones written: " + difference;
                else failure = null;
            }
            catch (Exception e)
            {
                failure = "writing the record or reading it back failed: " + e.Message;
            }

            if (failure != null)
            {
                problem = failure + TakeBack(savedMeshAsset, record);
                return false;
            }
            problem = null;
            return true;
        }

        /// <summary><see cref="RemoveJustWritten"/> for a failed <see cref="Attach"/>, as the end of its message; never throws.</summary>
        static string TakeBack(Mesh savedMeshAsset, MeshPolygons record)
        {
            try
            {
                // Never added to the file (AddObjectToAsset threw): only the object itself to destroy.
                if (record != null && !EditorUtility.IsPersistent(record)) DestroyImmediate(record);
                RemoveJustWritten(savedMeshAsset);
                return "; it was removed again";
            }
            catch (Exception e)
            {
                return "; removing it again failed too (" + e.Message + ")";
            }
        }

        /// <summary>
        /// <see cref="Attach"/> taking back its own write when the read-back fails: removes the
        /// mesh's record from the file and saves the file. Nothing else may call it, because a
        /// saved version's record is never deleted.
        /// </summary>
        internal static void RemoveJustWritten(Mesh savedMeshAsset)
        {
            string path = AssetDatabase.GetAssetPath(savedMeshAsset);
            if (!IsNativeAssetPath(path)) return;
            foreach (UnityEngine.Object o in AssetDatabase.LoadAllAssetsAtPath(path))
                if (o is MeshPolygons record && record.Owner == savedMeshAsset)
                {
                    AssetDatabase.RemoveObjectFromAsset(record);
                    DestroyImmediate(record, true);
                }
            // RemoveObjectFromAsset alone leaves the file clean in Unity's eyes, so the save would skip it (measured).
            EditorUtility.SetDirty(savedMeshAsset);
            AssetDatabase.SaveAssetIfDirty(savedMeshAsset);
        }

        /// <summary>
        /// The record as the file on disk holds it: the loaded copy is unloaded, then found again,
        /// which makes Unity read it from the file. A reimport alone would not (measured: an
        /// in-memory edit survives <c>ImportAsset</c> with <c>ForceUpdate</c>).
        /// </summary>
        internal static MeshPolygons ReloadFromDisk(MeshPolygons record, Mesh owner)
        {
            if (record != null) Resources.UnloadAsset(record);
            return FindIn(owner);
        }

        /// <summary>A <c>.mesh</c> or <c>.asset</c> file: the only files that can hold a record.</summary>
        internal static bool IsNativeAssetPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string extension = Path.GetExtension(path);
            return string.Equals(extension, ".mesh", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".asset", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether <paramref name="data"/> may be stored for <paramref name="mesh"/>, with the mesh's
        /// triangles when it may. The mesh must hold triangles only (as the Mesh Editor requires),
        /// and the data must pass <see cref="PolygonData.Validate"/> and have a point count of 0 or
        /// more: Validate lets a negative count through, and packing refuses it with an exception.
        /// </summary>
        static bool Fits(Mesh mesh, PolygonData data, out int[] triangles, out string problem)
        {
            triangles = null;
            if (!AllTriangles(mesh, out problem)) return false;
            if (data.PointCount < 0)
            {
                problem = $"the polygons have a point count of {N(data.PointCount)}";
                return false;
            }
            triangles = mesh.triangles;
            if (data.TriangleCount != triangles.Length / 3)
            {
                problem = $"the polygons cover {N(data.TriangleCount)} triangles, the mesh '{mesh.name}' has {N(triangles.Length / 3)}";
                return false;
            }
            return data.Validate(out problem);
        }

        /// <summary>True when every submesh holds triangles; otherwise the first that does not, in plain words.</summary>
        static bool AllTriangles(Mesh mesh, out string problem)
        {
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                MeshTopology topology = mesh.GetTopology(s);
                if (topology != MeshTopology.Triangles)
                {
                    problem = $"submesh {s} holds {topology}, not triangles; polygons are kept for triangle meshes only";
                    return false;
                }
            }
            problem = null;
            return true;
        }

        static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static bool SameData(PolygonData a, PolygonData b, out string difference)
        {
            difference = a.PointCount != b.PointCount ? "the point count"
                : !SameInts(a.TrianglePolygon, b.TrianglePolygon) ? "the polygon of a triangle"
                : !SameInts(a.CornerSlot, b.CornerSlot) ? "a corner slot"
                : !SameInts(a.PolygonStart, b.PolygonStart) ? "a polygon size"
                : !SameInts(a.PolygonPoints, b.PolygonPoints) ? "a polygon corner"
                : null;
            return difference == null;
        }

        static bool SameInts(int[] a, int[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static string N(int value) => value.ToString("N0", CultureInfo.InvariantCulture);
    }
}
