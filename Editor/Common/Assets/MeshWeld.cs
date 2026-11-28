using System;
using System.Globalization;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE MESH'S WELD, KEPT WITH IT (Docs/24, rule 5): which welded vertex each split vertex
    /// belongs to, saved as a hidden record inside each version's <c>.mesh</c>, beside the polygon
    /// record (<see cref="MeshPolygons"/>). Without it every entry welds by distance again, so a Split
    /// Faces piece would weld shut at the next Tab and two Join parts that touch would weld together.
    ///
    /// The record is used only when its identity (schema, vertex count, <see cref="MeshTopologyHash.V1"/>)
    /// matches the mesh. The caller then checks that each welded vertex's split copies still coincide
    /// and splits apart any that do not (a writer may have moved them).
    ///
    /// The script's GUID must never change: stored records find their class by it.
    ///
    /// | Field | What |
    /// |---|---|
    /// | <see cref="SchemaVersion"/> | 1. A record with another schema is not read |
    /// | <see cref="VertexCount"/>, <see cref="SubMeshCount"/>, <see cref="TopologyHash"/> | The identity of the mesh the weld was made for |
    /// | <see cref="WeldedCount"/> | How many welded vertices the ids name; checked against the packed data |
    /// | <see cref="Packed"/> | The welded id of every split vertex, packed (<see cref="WeldPacking"/>) |
    /// | <see cref="Owner"/> | The Mesh in the same file. A reference inside one file stays local, so a copy's record points at the copy's mesh |
    ///
    /// The fields are internal, not public: a loaded record is read-only (use what
    /// <see cref="TryRead(Mesh, out int[], out string)"/> returns), and the public surface
    /// stays the three methods below. Unity stores them by their names all the same
    /// (<c>[SerializeField]</c>).
    ///
    /// THE IDENTITY CHECK (<see cref="TryRead(Mesh, out int[], out string)"/>): the record's
    /// weld belongs to a mesh when
    ///
    /// | Rule | Holds when |
    /// |---|---|
    /// | 1 | The schema is one this code reads |
    /// | 2 | The vertex and submesh counts equal the mesh's, and every submesh holds triangles |
    /// | 3 | <see cref="TopologyHash"/> equals <see cref="MeshTopologyHash.V1(Mesh)"/> of the mesh |
    /// | 4 | The packed data unpacks to one id per vertex, the ids run from 0 to <see cref="WeldedCount"/> - 1 without a gap |
    ///
    /// Positions are not part of the identity, so a sculpted version keeps its weld. That is why
    /// the caller's coincidence check (<see cref="WeldMap.FromSplitToWelded(int[], Vector3[], float, out int, out int, out float)"/>,
    /// within the distance rule's epsilon) exists: it is the only thing that sees copies a writer
    /// moved apart.
    ///
    /// A record that fails is not used and is never deleted or rewritten: the caller welds by
    /// distance, as before records existed, and says which rule failed. The check never throws
    /// and logs nothing: damaged bytes, a hostile stream and a mesh with line or point submeshes
    /// all come back as a refusal with its reason.
    ///
    /// The rules for code are the polygon record's (<see cref="MeshPolygons"/>, measured there):
    ///
    /// | Rule for code | Why |
    /// |---|---|
    /// | Find records with <see cref="FindIn"/>, never <c>LoadAssetAtPath&lt;MeshWeld&gt;</c> | A hidden sub-asset is invisible to <c>LoadAssetAtPath&lt;T&gt;</c> |
    /// | A saved version is never opened again to add a record | Versions are written once (Docs/24); <see cref="Attach"/> belongs to the writer that just made the file |
    /// | Never change this script's GUID (<c>88e0e3829497481c98967a36c9edbd5d</c>), class name, namespace or field names | Stored records find their class by the GUID and class name, and their values by the field names (a test pins the GUID and class) |
    /// | Compare records by their unpacked ids, never by <see cref="Packed"/> bytes across Unity versions | Deflate's output may differ between runtimes; the ids cannot |
    ///
    /// WITHOUT THE PACKAGE the record is an orphan inside the file, as the polygon record is: the
    /// mesh still loads and renders, and the record is valid again once the script is back.
    /// </summary>
    public sealed class MeshWeld : ScriptableObject
    {
        internal const int CurrentSchemaVersion = 1;

        [SerializeField] internal int SchemaVersion;
        [SerializeField] internal int VertexCount;
        [SerializeField] internal int SubMeshCount;
        [SerializeField] internal int WeldedCount;
        [SerializeField] internal ulong TopologyHash;
        [SerializeField, HideInInspector] internal byte[] Packed;
        [SerializeField] internal Mesh Owner;

        /// <summary>The record kept for <paramref name="mesh"/> in its own native asset file, or null.</summary>
        /// <remarks>
        /// The one whose <see cref="Owner"/> it is, since an <c>.asset</c> can hold several meshes.
        /// Looks only in native asset files (<c>.mesh</c>, <c>.asset</c>), with
        /// <c>LoadAllAssetsAtPath</c>: on an FBX path that would load every mesh, material and
        /// prefab the model holds, and an FBX can never hold a record. Entry calls this for every
        /// mesh, so an FBX mesh costs one path lookup. Does not check the record; call
        /// <see cref="TryRead(Mesh, out int[], out string)"/>.
        /// </remarks>
        public static MeshWeld FindIn(Mesh mesh)
        {
            if (mesh == null) return null;
            string path = AssetDatabase.GetAssetPath(mesh);
            if (!MeshPolygons.IsNativeAssetPath(path)) return null;
            foreach (UnityEngine.Object o in AssetDatabase.LoadAllAssetsAtPath(path))
                if (o is MeshWeld record && record.Owner == mesh) return record;
            return null;
        }

        /// <summary>
        /// The welded id of each split vertex, when the record belongs to <paramref name="mesh"/>;
        /// false with the failed rule in <paramref name="problem"/>.
        /// </summary>
        /// <remarks>
        /// The identity check (class summary, rules 1 to 4). The ids are freshly unpacked (the
        /// caller owns them). <see cref="Owner"/> is not part of it: a record fits any mesh with the
        /// same triangles; <see cref="FindIn"/> is the gate that picks the mesh's own.
        /// </remarks>
        public bool TryRead(Mesh mesh, out int[] splitToWelded, out string problem)
        {
            splitToWelded = null;
            if (mesh == null) { problem = "there is no mesh to check the record against"; return false; }
            if (!CheckCounts(mesh, out problem)) return false;
            // After the submesh check, which keeps mesh.triangles away from a line or point submesh
            // (Unity logs an error there, measured for the polygon record).
            return TryReadChecked(mesh, mesh.triangles, out splitToWelded, out problem);
        }

        /// <summary>
        /// <see cref="TryRead(Mesh, out int[], out string)"/> with <c>mesh.triangles</c> already in hand,
        /// so entry, which reads them anyway, does not read and copy them twice.
        /// <paramref name="triangles"/> must be the mesh's own <c>mesh.triangles</c>.
        /// </summary>
        internal bool TryRead(Mesh mesh, int[] triangles, out int[] splitToWelded, out string problem)
        {
            splitToWelded = null;
            if (mesh == null) { problem = "there is no mesh to check the record against"; return false; }
            if (triangles == null) { problem = "there are no triangles to check the record against"; return false; }
            if (!CheckCounts(mesh, out problem)) return false;
            return TryReadChecked(mesh, triangles, out splitToWelded, out problem);
        }

        /// <summary>Rules 1 and 2.</summary>
        bool CheckCounts(Mesh mesh, out string problem)
        {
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
            if (!AllTriangles(mesh, out string notTriangles))
            {
                problem = $"Rule 2 (submeshes): {notTriangles}.";
                return false;
            }
            problem = null;
            return true;
        }

        /// <summary>Rules 3 and 4, after rules 1 and 2 held.</summary>
        bool TryReadChecked(Mesh mesh, int[] triangles, out int[] splitToWelded, out string problem)
        {
            splitToWelded = null;
            if (TopologyHash != MeshTopologyHash.V1(mesh, triangles))
            {
                problem = "Rule 3 (topology hash): the counts agree, but the triangles are not the ones the record was made for " +
                          "(a triangle uses other vertices, its corners in another order, or sits elsewhere or in another submesh).";
                return false;
            }
            // The vertex count goes in, so a stream for another mesh is refused at its header,
            // before any array is made.
            if (!WeldPacking.TryUnpack(Packed, VertexCount, out int[] ids, out int welded, out string why))
            {
                problem = $"Rule 4 (data): {why}.";
                return false;
            }
            if (welded != WeldedCount)
            {
                problem = $"Rule 4 (data): the packed data holds {N(welded)} welded vertices, the record says {N(WeldedCount)}.";
                return false;
            }
            splitToWelded = ids;
            problem = null;
            return true;
        }

        /// <summary>
        /// Add a record of <paramref name="splitToWelded"/> to the file of a version the caller has just
        /// written, read it back from disk and check it. Never throws; false with the reason.
        /// </summary>
        /// <remarks>
        /// False, with the reason in <paramref name="problem"/> and the file as it was, when:
        ///
        /// | Refused | Why |
        /// |---|---|
        /// | The mesh is not saved, or lives in an imported model (an FBX) | Only native asset files can hold a record |
        /// | The file already holds a weld record, or an object whose script is missing | Versions are written once and never rewritten; a missing script may be a record of another Bavi-Geometry version, and a second record beside it would be ambiguous once the script is back |
        /// | The ids do not fit the mesh: another count, not a weld (<see cref="WeldMap.TryCountWelded"/>), or a submesh that is not triangles | A record is never written that would fail its own check |
        /// | The file could not be written, or what was read back differs from what was written | The written record is removed again |
        ///
        /// A polygon record in the same file is no reason to refuse: the two live side by side,
        /// and each finds only its own type. Positions are not checked: a weld whose copies a
        /// writer has moved apart is still written, and the next entry splits them and says so.
        ///
        /// Only this file is saved (<c>SaveAssetIfDirty</c>), not every unsaved asset in the
        /// project. The read-back is what proves the save: when Unity cannot write the file it only
        /// logs an error (measured for the polygon record with a locked file).
        /// </remarks>
        public static bool Attach(Mesh savedMeshAsset, int[] splitToWelded, out string problem)
        {
            if (savedMeshAsset == null) { problem = "there is no mesh to attach a weld to"; return false; }
            if (splitToWelded == null) { problem = "there is no weld to attach"; return false; }
            string path;
            int[] triangles;
            try
            {
                path = AssetDatabase.GetAssetPath(savedMeshAsset);
                if (string.IsNullOrEmpty(path))
                {
                    problem = $"the mesh '{savedMeshAsset.name}' is not saved in an asset file yet";
                    return false;
                }
                if (!MeshPolygons.IsNativeAssetPath(path))
                {
                    problem = $"'{path}' is an imported file; a weld can only be kept in a .mesh or .asset file";
                    return false;
                }
                foreach (UnityEngine.Object o in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    if (o is MeshWeld)
                    {
                        problem = $"'{path}' already has a weld record; a saved version is never rewritten";
                        return false;
                    }
                    // LoadAllAssetsAtPath gives null for an object whose script is missing (measured).
                    if (ReferenceEquals(o, null))
                    {
                        problem = $"'{path}' contains an object whose script is missing (it may be a weld record " +
                                  "of another Bavi-Geometry version); a saved version is never rewritten";
                        return false;
                    }
                }
                if (!Fits(savedMeshAsset, splitToWelded, out triangles, out _, out string misfit))
                {
                    problem = $"the weld does not fit '{path}': {misfit}";
                    return false;
                }
            }
            catch (Exception e)
            {
                problem = "checking the file before writing failed: " + e.Message;
                return false;
            }

            MeshWeld record = null;
            int[] written = (int[])splitToWelded.Clone();
            byte[] writtenBytes = null;
            string failure;
            try
            {
                record = Build(savedMeshAsset, triangles, written);
                writtenBytes = record.Packed;
                AssetDatabase.AddObjectToAsset(record, savedMeshAsset);
                AssetDatabase.SaveAssetIfDirty(savedMeshAsset);
                MeshWeld reloaded = ReloadFromDisk(record, savedMeshAsset);
                if (reloaded == null) failure = "the record was not found in the file after saving";
                else if (!SameBytes(reloaded.Packed, writtenBytes)) failure = "the record read back from disk differs from the one written";
                else if (!reloaded.TryRead(savedMeshAsset, out int[] readBack, out string why)) failure = "the record read back from disk fails its check: " + why;
                else if (!SameInts(readBack, written)) failure = "the welded ids read back from disk differ from the ones written";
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

        /// <summary>
        /// A new record of <paramref name="splitToWelded"/> for <paramref name="mesh"/>, not yet in
        /// any file (the tests check records in memory with it). Throws when the ids do not fit:
        /// a record is never made that would fail its own check.
        /// </summary>
        internal static MeshWeld Create(Mesh mesh, int[] splitToWelded)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            if (splitToWelded == null) throw new ArgumentNullException(nameof(splitToWelded));
            if (!Fits(mesh, splitToWelded, out int[] triangles, out _, out string problem)) throw new ArgumentException(problem, nameof(splitToWelded));
            return Build(mesh, triangles, (int[])splitToWelded.Clone());
        }

        static MeshWeld Build(Mesh mesh, int[] triangles, int[] splitToWelded)
        {
            WeldMap.TryCountWelded(splitToWelded, out int welded, out _);
            var record = CreateInstance<MeshWeld>();
            record.SchemaVersion = CurrentSchemaVersion;
            record.VertexCount = mesh.vertexCount;
            record.SubMeshCount = mesh.subMeshCount;
            record.WeldedCount = welded;
            record.TopologyHash = MeshTopologyHash.V1(mesh, triangles);
            record.Packed = WeldPacking.Pack(splitToWelded);
            record.Owner = mesh;
            record.name = mesh.name + " Weld";
            record.hideFlags = HideFlags.HideInHierarchy;
            return record;
        }

        /// <summary>
        /// Whether <paramref name="splitToWelded"/> may be stored for <paramref name="mesh"/>, with
        /// the mesh's triangles when it may: triangles only (as the Mesh Editor requires), one id
        /// per vertex, and the ids a weld.
        /// </summary>
        static bool Fits(Mesh mesh, int[] splitToWelded, out int[] triangles, out int weldedCount, out string problem)
        {
            triangles = null;
            weldedCount = 0;
            if (!AllTriangles(mesh, out problem)) return false;
            if (splitToWelded.Length != mesh.vertexCount)
            {
                problem = $"the weld covers {N(splitToWelded.Length)} split vertices, the mesh '{mesh.name}' has {N(mesh.vertexCount)}";
                return false;
            }
            if (!WeldMap.TryCountWelded(splitToWelded, out weldedCount, out problem)) return false;
            triangles = mesh.triangles;
            return true;
        }

        /// <summary>True when every submesh holds triangles; otherwise the first that does not, in plain words.</summary>
        static bool AllTriangles(Mesh mesh, out string problem)
        {
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                MeshTopology topology = mesh.GetTopology(s);
                if (topology != MeshTopology.Triangles)
                {
                    problem = $"submesh {s} holds {topology}, not triangles; a weld is kept for triangle meshes only";
                    return false;
                }
            }
            problem = null;
            return true;
        }

        /// <summary><see cref="RemoveJustWritten"/> for a failed <see cref="Attach"/>, as the end of its message; never throws.</summary>
        static string TakeBack(Mesh savedMeshAsset, MeshWeld record)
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
        /// mesh's weld record from the file and saves the file. Nothing else may call it, because a
        /// saved version's record is never deleted.
        /// </summary>
        internal static void RemoveJustWritten(Mesh savedMeshAsset)
        {
            string path = AssetDatabase.GetAssetPath(savedMeshAsset);
            if (!MeshPolygons.IsNativeAssetPath(path)) return;
            foreach (UnityEngine.Object o in AssetDatabase.LoadAllAssetsAtPath(path))
                if (o is MeshWeld record && record.Owner == savedMeshAsset)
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
        /// which makes Unity read it from the file. A reimport alone would not (measured for the
        /// polygon record: an in-memory edit survives <c>ImportAsset</c> with <c>ForceUpdate</c>).
        /// </summary>
        internal static MeshWeld ReloadFromDisk(MeshWeld record, Mesh owner)
        {
            if (record != null) Resources.UnloadAsset(record);
            return FindIn(owner);
        }

        static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static bool SameInts(int[] a, int[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static string N(int value) => value.ToString("N0", CultureInfo.InvariantCulture);
    }
}
