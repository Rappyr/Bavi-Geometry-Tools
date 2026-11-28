using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE LINEAGE: the versions of one logical mesh (<c>Shoes_v1.mesh</c>, <c>Shoes_v2.mesh</c>, …),
    /// recorded in <c>{folder}/{baseName}.lineage.asset</c> next to them.
    ///
    /// Schema 2 (Docs/24) keeps one <see cref="MeshVersionRecord"/> per written version, so a
    /// lineage knows its versions by identity (file GUID), not by name:
    ///
    /// | Field | What |
    /// |---|---|
    /// | <see cref="LineageId"/> | A GUID made once; parent links point at it |
    /// | <see cref="BaseName"/> | The name every version's file starts with |
    /// | <see cref="SourceAssetGuid"/>, <see cref="SourceLocalId"/> | The mesh the lineage started from: an imported model's mesh (the FBX's GUID and the mesh inside it) or a mesh asset. A lineage started from a version of another lineage keeps that lineage's source, so the FBX is still found |
    /// | <see cref="Origin"/> | How it began (<see cref="MeshLineageOrigin"/>) |
    /// | <see cref="Versions"/> | One record per written version: mesh GUID, operation, split vertex count, topology hash, its group file, its parents |
    /// | <see cref="LatestVersion"/>, <see cref="LatestMeshGuid"/> | The last written version, kept for older readers |
    ///
    /// WHO BELONGS (<see cref="Admits"/>, rule 8): a save joins a lineage found by name only when
    /// the mesh it saves from is one of the lineage's recorded versions, its source, or a mesh one
    /// of its versions was made from (a version of another lineage saved into this folder). Any
    /// other mesh with the same name forks a lineage of its own (<see cref="SafeMeshWriter"/>):
    /// two meshes named "Body" no longer share versions and group files.
    ///
    /// SCHEMA 1 FILES are read as schema 2 in memory (<see cref="MigrateIfNeeded"/>): every
    /// <c>{BaseName}_vN</c> file in the folder, and the latest mesh, become records marked
    /// <see cref="MeshVersionRecord.Migrated"/> (counts and hash unknown), each using the lineage's
    /// shared schema 1 group file. Reading never writes: the file is saved as schema 2 the next time
    /// a version is added to it.
    /// </summary>
    public class MeshLineage : ScriptableObject
    {
        /// <summary>The schema this code writes. Schema 1: name and latest version only. Schema 2: version records (2.0.30).</summary>
        public const int CurrentSchemaVersion = 2;

        /// <summary>Format version of this asset. 0 = pre-versioning (legacy).</summary>
        public int SchemaVersion;

        // ── Identity ──────────────────────────────────────────────────────────────

        /// <summary>A GUID made once, when the lineage is created. Parent links name lineages by it.</summary>
        public string LineageId;

        /// <summary>Canonical base name, never containing a "_v{N}" suffix.</summary>
        public string BaseName;

        /// <summary>Highest version number written to this lineage.</summary>
        public int LatestVersion;

        /// <summary>
        /// AssetDatabase GUID of the file the lineage started from (an FBX, a Blend, or a mesh asset).
        /// Loops read polygons from it when it is an FBX (Docs/25); transfers find their original through it.
        /// </summary>
        public string SourceAssetGuid;

        /// <summary>AssetDatabase GUID of the most recently saved version.</summary>
        public string LatestMeshGuid;

        /// <summary>Schema 2: the mesh inside <see cref="SourceAssetGuid"/>'s file (an FBX holds several). 0 when unknown (schema 1).</summary>
        public long SourceLocalId;

        /// <summary>Schema 2: how the lineage began.</summary>
        public MeshLineageOrigin Origin;

        /// <summary>
        /// The model file (an FBX, a mesh asset) this lineage's meshes came from, by GUID; "" for lineages
        /// written before 2.0.92. Set for every lineage the writer makes in the generated layout (Docs/36):
        /// it says which model a <c>Bavi-Generated/&lt;Model&gt;/</c> folder belongs to, so two models with one
        /// name never share a folder, and it names the model of a separated or joined lineage, whose
        /// <see cref="SourceAssetGuid"/> is its own first version. An added field: older readers ignore it.
        /// </summary>
        public string ModelGuid = "";

        /// <summary>Schema 2: one record per written version, in the order written.</summary>
        public List<MeshVersionRecord> Versions = new List<MeshVersionRecord>();

        const string LineageExtension = ".lineage.asset";

        /// <summary>Build the expected lineage asset path for a (directory, baseName) pair.</summary>
        public static string BuildAssetPath(string directory, string baseName)
        {
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(baseName))
                return null;
            string fileName = MeshNaming.SanitiseFileName(baseName) + LineageExtension;
            return Path.Combine(directory, fileName).Replace('\\', '/');
        }

        /// <summary>
        /// The lineage file named after <paramref name="mesh"/> in the mesh's own folder, or null.
        /// Found by name: whether the mesh is one of its versions is <see cref="FindRecordOf"/>'s question.
        /// </summary>
        public static MeshLineage TryLoad(Mesh mesh)
        {
            if (mesh == null) return null;
            string meshPath = AssetDatabase.GetAssetPath(mesh);
            if (string.IsNullOrEmpty(meshPath)) return null;
            return TryLoad(Path.GetDirectoryName(meshPath), MeshNaming.LineageBaseName(mesh));
        }

        /// <summary>The lineage at <c>{directory}/{baseName}.lineage.asset</c>, or null.</summary>
        public static MeshLineage TryLoad(string directory, string baseName)
        {
            string lineagePath = BuildAssetPath(directory, baseName);
            if (string.IsNullOrEmpty(lineagePath)) return null;
            var lineage = AssetDatabase.LoadAssetAtPath<MeshLineage>(lineagePath);
            MigrateIfNeeded(lineage);
            return lineage;
        }

        /// <summary>
        /// The lineage that recorded <paramref name="mesh"/> as one of its versions, with that
        /// record; null when none did. Looks at the lineage named after the mesh first, then at
        /// every other lineage in the mesh's folder (a renamed file keeps its record).
        /// </summary>
        public static MeshLineage FindRecordOf(Mesh mesh, out MeshVersionRecord record)
        {
            record = null;
            if (!MeshIdentity.TryGet(mesh, out string guid, out _)) return null;
            string meshPath = AssetDatabase.GetAssetPath(mesh);
            // Versions are written as .mesh files (older transfers wrote .asset); an imported
            // model's mesh is never a version, so its folder is not searched.
            if (!MeshPolygons.IsNativeAssetPath(meshPath)) return null;
            string directory = Path.GetDirectoryName(meshPath)?.Replace('\\', '/');

            MeshLineage named = TryLoad(directory, MeshNaming.LineageBaseName(mesh));
            if (named != null && (record = named.FindRecord(guid)) != null) return named;

            if (string.IsNullOrEmpty(directory) || !AssetDatabase.IsValidFolder(directory)) return null;
            foreach (string found in AssetDatabase.FindAssets("t:" + nameof(MeshLineage), new[] { directory }))
            {
                string path = AssetDatabase.GUIDToAssetPath(found);
                if (!string.Equals(Path.GetDirectoryName(path)?.Replace('\\', '/'), directory, StringComparison.OrdinalIgnoreCase)) continue;
                var lineage = AssetDatabase.LoadAssetAtPath<MeshLineage>(path);
                if (lineage == null || lineage == named) continue;
                MigrateIfNeeded(lineage);
                if ((record = lineage.FindRecord(guid)) != null) return lineage;
            }
            return null;
        }

        /// <summary>
        /// A recorded version, in any lineage of the project, that was made from
        /// <paramref name="mesh"/> (one of its parent links names it); null when there is none.
        /// Searches every lineage file, so it is for rare questions (the transfer windows'
        /// cached-original guard), not for loops.
        /// </summary>
        public static MeshVersionRecord FindVersionMadeFrom(Mesh mesh, out MeshLineage lineage)
        {
            lineage = null;
            if (!MeshIdentity.TryGet(mesh, out string guid, out long localId)) return null;
            foreach (string found in AssetDatabase.FindAssets("t:" + nameof(MeshLineage)))
            {
                var candidate = AssetDatabase.LoadAssetAtPath<MeshLineage>(AssetDatabase.GUIDToAssetPath(found));
                if (candidate?.Versions == null) continue;
                foreach (MeshVersionRecord record in candidate.Versions)
                    if (record != null && record.HasParent(guid, localId))
                    {
                        lineage = candidate;
                        return record;
                    }
            }
            return null;
        }

        /// <summary>The record of the version whose file has <paramref name="meshGuid"/>, or null.</summary>
        public MeshVersionRecord FindRecord(string meshGuid)
        {
            if (string.IsNullOrEmpty(meshGuid) || Versions == null) return null;
            for (int i = Versions.Count - 1; i >= 0; i--)
                if (Versions[i] != null && string.Equals(Versions[i].MeshGuid, meshGuid, StringComparison.OrdinalIgnoreCase))
                    return Versions[i];
            return null;
        }

        /// <summary>Written by a newer Bavi-Geometry (a schema above <see cref="CurrentSchemaVersion"/>): read, never written.</summary>
        internal bool IsFromANewerVersion => SchemaVersion > CurrentSchemaVersion;

        /// <summary>The highest version number this lineage has written or recorded.</summary>
        public int HighestVersion
        {
            get
            {
                int highest = LatestVersion;
                if (Versions != null)
                    foreach (MeshVersionRecord r in Versions)
                        if (r != null && r.Version > highest) highest = r.Version;
                return highest;
            }
        }

        /// <summary>
        /// May a save from <paramref name="from"/> add a version to this lineage? (Rule 8; class
        /// summary, WHO BELONGS.) <paramref name="nameMatches"/>: the lineage was found under the
        /// mesh's own lineage name, which a schema 1 source (no local id) needs to tell the meshes
        /// of one FBX apart. A mesh that is not saved belongs to no lineage.
        /// </summary>
        public bool Admits(Mesh from, bool nameMatches)
        {
            if (!MeshIdentity.TryGet(from, out string guid, out long localId)) return false;
            return Admits(guid, localId, nameMatches);
        }

        internal bool Admits(string guid, long localId, bool nameMatches)
        {
            if (string.IsNullOrEmpty(guid)) return false;
            // A lineage written by a newer Bavi-Geometry admits nobody: adding a version would save it
            // back as this version's schema and drop what this version does not know (rule 7).
            if (IsFromANewerVersion) return false;
            if (FindRecord(guid) != null) return true;
            // A branch keeps its parent's source for the model's sake, but holds other faces than that
            // source: a save from the source never joins it (G-5).
            if (Origin != MeshLineageOrigin.Branched && string.Equals(SourceAssetGuid, guid, StringComparison.OrdinalIgnoreCase)
                && (SourceLocalId == localId || (SourceLocalId == 0 && nameMatches)))
                return true;
            if (Versions != null)
                foreach (MeshVersionRecord r in Versions)
                {
                    if (r?.Parents == null) continue;
                    foreach (MeshVersionLink link in r.Parents)
                        if (link != null && !string.Equals(link.LineageId, LineageId, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(link.MeshGuid, guid, StringComparison.OrdinalIgnoreCase)
                            && (link.LocalId == 0 || localId == 0 || link.LocalId == localId))
                            return true;
                }
            return false;
        }

        /// <summary>A new lineage, not yet in any file. The safe writer saves it with its first record.</summary>
        internal static MeshLineage CreateUnsaved(string baseName, MeshLineageOrigin origin, string sourceGuid, long sourceLocalId)
        {
            var lineage = CreateInstance<MeshLineage>();
            lineage.SchemaVersion = CurrentSchemaVersion;
            lineage.LineageId = Guid.NewGuid().ToString("N");
            lineage.BaseName = baseName;
            lineage.Origin = origin;
            lineage.SourceAssetGuid = sourceGuid ?? "";
            lineage.SourceLocalId = sourceLocalId;
            lineage.LatestVersion = 0;
            lineage.LatestMeshGuid = "";
            lineage.name = baseName + ".lineage";   // the file's name without ".asset", as Unity names a main asset
            return lineage;
        }

        /// <summary>Add the record of a version just written. The caller saves the file (the safe writer does).</summary>
        internal void Add(MeshVersionRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            Versions ??= new List<MeshVersionRecord>();
            Versions.Add(record);
            if (record.Version > LatestVersion) LatestVersion = record.Version;
            LatestMeshGuid = record.MeshGuid;
            SchemaVersion = CurrentSchemaVersion;
        }

        // ── Migration ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Read an older lineage as <see cref="CurrentSchemaVersion"/>, in memory only: the file is
        /// not marked changed, so reading never writes. The safe writer saves the migrated form when
        /// it adds a version. Each case falls through to the next.
        ///
        /// | From | To | What |
        /// |---|---|---|
        /// | 0 | 1 | The schema field was added; nothing else |
        /// | 1 | 2 | Records for every <c>{BaseName}_vN</c> file in the folder and for <see cref="LatestMeshGuid"/>, marked migrated, using the lineage's shared group file when there is one |
        /// </summary>
        static void MigrateIfNeeded(MeshLineage lineage)
        {
            if (lineage == null || lineage.SchemaVersion >= CurrentSchemaVersion) return;

            if (lineage.SchemaVersion < 1)
                lineage.SchemaVersion = 1;

            if (lineage.SchemaVersion < 2)
            {
                lineage.Versions ??= new List<MeshVersionRecord>();
                string lineagePath = AssetDatabase.GetAssetPath(lineage);
                string directory = Path.GetDirectoryName(lineagePath)?.Replace('\\', '/');
                string sharedGroups = "";
                if (!string.IsNullOrEmpty(directory) && !string.IsNullOrEmpty(lineage.BaseName))
                {
                    string legacyGroups = VertexGroupAsset.LegacyPath(directory, lineage.BaseName);
                    sharedGroups = AssetDatabase.AssetPathToGUID(legacyGroups, AssetPathToGUIDOptions.OnlyExistingAssets) ?? "";

                    string full = Path.GetFullPath(directory);
                    if (Directory.Exists(full))
                    {
                        var pattern = new Regex($"^{Regex.Escape(lineage.BaseName)}_v(\\d+)\\.(mesh|asset)$",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                        foreach (string file in Directory.GetFiles(full))
                        {
                            Match match = pattern.Match(Path.GetFileName(file));
                            if (!match.Success || !int.TryParse(match.Groups[1].Value, out int version)) continue;
                            string guid = AssetDatabase.AssetPathToGUID(directory + "/" + Path.GetFileName(file), AssetPathToGUIDOptions.OnlyExistingAssets);
                            if (string.IsNullOrEmpty(guid) || lineage.FindRecord(guid) != null) continue;
                            lineage.Versions.Add(Migrated(version, guid, sharedGroups));
                        }
                    }
                }
                if (!string.IsNullOrEmpty(lineage.LatestMeshGuid) && lineage.FindRecord(lineage.LatestMeshGuid) == null
                    && !string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(lineage.LatestMeshGuid)))
                    lineage.Versions.Add(Migrated(lineage.LatestVersion, lineage.LatestMeshGuid, sharedGroups));
                lineage.Versions.Sort((a, b) => a.Version.CompareTo(b.Version));
                lineage.SchemaVersion = 2;
            }
        }

        static MeshVersionRecord Migrated(int version, string meshGuid, string groupsGuid) => new MeshVersionRecord
        {
            Version = version,
            MeshGuid = meshGuid,
            Operation = MeshOperation.Unknown,
            GroupsGuid = groupsGuid ?? "",
            Migrated = true
        };
    }
}
