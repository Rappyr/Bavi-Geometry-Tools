using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// A VERTEX-GROUP FILE: the custom and mask groups of a mesh, kept next to its versions. Bone
    /// groups are never stored: they come from the skin.
    ///
    /// | Schema | Keyed by | File | Written |
    /// |---|---|---|---|
    /// | 1 (before 2.0.30) | Welded vertex, in the weld of the session that saved it | <c>{base}_VGroups.asset</c>, one per lineage, rewritten by every save | Never again. Still read, with a count check |
    /// | 2 (Docs/24) | Split vertex, the file's own order | <c>{stem}_vN.groups.asset</c>, a new file only when the groups or the triangles changed | By <see cref="SafeMeshWriter"/> only, once; never rewritten, never deleted |
    ///
    /// Why split vertices: the weld is rebuilt at every entry from positions and the shortest edge,
    /// so a welded index means different vertices once the mesh changes (a Delete removes the
    /// shortest edge; a sculpt brings two vertices together). The split order is the file's own.
    ///
    /// WHICH FILE A MESH USES (<see cref="Read"/>, the one resolver for the Mesh Editor, the
    /// transfer masks, the mask catalog and the Blender export):
    ///
    /// | Order | Found through | Used when |
    /// |---|---|---|
    /// | 1 | The mesh's version record (<see cref="MeshVersionRecord.GroupsGuid"/>) | Always, when the mesh has a record: "" means the version has no groups. A record in a lineage of a newer schema is refused, with the reason (Docs/48) |
    /// | 2 | The lineage's shared schema 1 file, by name, next to the mesh | The mesh has no record (an imported model's mesh, a version saved before schema 2) |
    ///
    /// THE IDENTITY CHECK: schema 2 is used only when its split vertex count and
    /// <see cref="MeshTopologyHash.V1(Mesh)"/> are the mesh's and every group has that many
    /// weights; schema 1 only when every group has one weight per welded vertex of the mesh's
    /// weld, built by today's rule (0.1 × the shortest edge). Anything else is refused with the
    /// reason, never padded or cut to fit (it was until 2.0.30: groups landed on the wrong vertices).
    /// </summary>
    public class VertexGroupAsset : ScriptableObject
    {
        /// <summary>The schema this code writes (class summary).</summary>
        public const int CurrentSchemaVersion = 2;

        /// <summary>Format version of this asset. 0 = pre-versioning (legacy), read as 1.</summary>
        public int SchemaVersion;

        /// <summary>Schema 2: the split vertex count of the meshes these weights belong to.</summary>
        public int SplitVertexCount;

        /// <summary>Schema 2: <see cref="MeshTopologyHash.V1(Mesh)"/> of those meshes.</summary>
        public ulong TopologyHash;

        /// <summary>Schema 2: the GUID of the version the file was written with. Informational; the records say who uses it.</summary>
        public string WrittenWithMeshGuid = "";

        const string LegacySuffix = "_VGroups.asset";
        internal const string FileSuffix = ".groups.asset";

        [Serializable]
        public class SerializedGroup
        {
            public string Name;
            [HideInInspector]
            public float[] Weights;
            // Persisted group type. Legacy assets written before this field
            // existed default to Custom (enum value 0).
            public VertexGroupType Type = VertexGroupType.Custom;

            internal SerializedGroup Copy() => new SerializedGroup
            {
                Name = Name,
                Type = Type,
                Weights = Weights != null ? (float[])Weights.Clone() : new float[0]
            };
        }

        public List<SerializedGroup> Groups = new List<SerializedGroup>();

        // ──────────────────────────────────────────────────
        // Reading
        // ──────────────────────────────────────────────────

        /// <summary>
        /// The groups of <paramref name="mesh"/>, one weight per split vertex, from the file it
        /// uses (class summary, WHICH FILE), checked against the mesh. Never throws, never writes.
        /// </summary>
        public static VertexGroupLoad Read(Mesh mesh)
        {
            var load = new VertexGroupLoad();
            if (mesh == null) return load;

            MeshLineage lineage = MeshLineage.FindRecordOf(mesh, out MeshVersionRecord record);
            if (lineage != null && record != null)
            {
                load.FoundThrough = $"its version record (v{record.Version} of '{lineage.BaseName}')";
                // A lineage of a newer schema may keep its groups elsewhere or otherwise: what this version reads
                // from its record cannot be trusted, and "no groups" would run a transfer unmasked (Docs/48, rule 5).
                if (lineage.IsFromANewerVersion)
                {
                    load.Problem =$"the lineage '{AssetDatabase.GetAssetPath(lineage)}' was written by a newer Bavi-Geometry " +
                                   $"(schema {lineage.SchemaVersion}; this version reads up to {MeshLineage.CurrentSchemaVersion}), " +
                                   "so the vertex groups of its versions cannot be read here. Update Bavi-Geometry";
                    return load;
                }
                if (string.IsNullOrEmpty(record.GroupsGuid)) return load;
                string path = AssetDatabase.GUIDToAssetPath(record.GroupsGuid);
                var recorded = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<VertexGroupAsset>(path);
                if (recorded == null)
                {
                    load.Path = string.IsNullOrEmpty(path) ? "(missing)" : path;
                    load.Guid = record.GroupsGuid;
                    load.Problem = $"the group file its version record names ({record.GroupsGuid}) is not in the project";
                    return load;
                }
                return ReadFile(recorded, mesh, load);
            }

            string meshPath = AssetDatabase.GetAssetPath(mesh);
            if (string.IsNullOrEmpty(meshPath)) return load;
            string legacyPath = LegacyPath(Path.GetDirectoryName(meshPath), MeshNaming.LineageBaseName(mesh));
            var legacy = AssetDatabase.LoadAssetAtPath<VertexGroupAsset>(legacyPath);
            if (legacy == null) return load;
            load.FoundThrough = "the lineage's shared file, by name";
            return ReadFile(legacy, mesh, load);
        }

        /// <summary>
        /// The identity check of one file against <paramref name="mesh"/> (class summary), filling
        /// <paramref name="load"/>. Schema 1 weights are spread onto the split vertices through the
        /// mesh's weld by today's rule, the weld they were painted in.
        /// </summary>
        internal static VertexGroupLoad ReadFile(VertexGroupAsset asset, Mesh mesh, VertexGroupLoad load = null)
        {
            load ??= new VertexGroupLoad();
            load.Path = AssetDatabase.GetAssetPath(asset);
            load.Guid = AssetDatabase.AssetPathToGUID(load.Path);
            load.Groups.Clear();
            int schema = asset.SchemaVersion < 1 ? 1 : asset.SchemaVersion;
            load.Schema = schema;
            var groups = asset.Groups ?? new List<SerializedGroup>();

            if (schema > CurrentSchemaVersion)
            {
                load.Problem = $"'{load.Path}' has schema {schema}, written by a newer Bavi-Geometry; this version reads up to {CurrentSchemaVersion}";
                return load;
            }

            int n = mesh.vertexCount;
            if (schema >= 2)
            {
                if (asset.SplitVertexCount != n)
                {
                    load.Problem = $"'{load.Path}' has weights for {N(asset.SplitVertexCount)} vertices; the mesh '{mesh.name}' has {N(n)}";
                    return load;
                }
                if (asset.TopologyHash != MeshTopologyHash.V1(mesh))
                {
                    load.Problem = $"'{load.Path}' was written for other triangles than the mesh '{mesh.name}' has (topology hash differs)";
                    return load;
                }
                foreach (SerializedGroup g in groups)
                {
                    if (g == null) continue;
                    int length = g.Weights?.Length ?? 0;
                    if (length != n)
                    {
                        load.Problem = $"group '{g.Name}' in '{load.Path}' has {N(length)} weights, not one per vertex ({N(n)})";
                        load.Groups.Clear();
                        return load;
                    }
                    load.Groups.Add(g.Copy());
                }
                return load;
            }

            // Schema 1: one weight per welded vertex of the weld it was painted in.
            WeldMap weld = LegacyWeld(mesh);
            foreach (SerializedGroup g in groups)
            {
                if (g == null) continue;
                int length = g.Weights?.Length ?? 0;
                if (length != weld.WeldedCount)
                {
                    load.Problem = $"group '{g.Name}' in '{load.Path}' has {N(length)} weights; the mesh '{mesh.name}' welds into " +
                                   $"{N(weld.WeldedCount)} vertices (the groups were painted on another mesh or before the mesh changed)";
                    load.Groups.Clear();
                    return load;
                }
                var spread = new float[n];
                int[] toWelded = weld.OriginalToWelded;
                for (int s = 0; s < n; s++) spread[s] = g.Weights[toWelded[s]];
                load.Groups.Add(new SerializedGroup { Name = g.Name, Type = g.Type, Weights = spread });
            }
            return load;
        }

        /// <summary>
        /// Groups per split vertex as the session holds them, one weight per welded vertex of
        /// <paramref name="weld"/>: each welded vertex takes its first split copy's weight, the
        /// rule the shape document uses for positions.
        /// </summary>
        public static List<VertexGroup> ToWelded(IReadOnlyList<SerializedGroup> perSplit, WeldMap weld)
        {
            if (weld == null) throw new ArgumentNullException(nameof(weld));
            var result = new List<VertexGroup>();
            if (perSplit == null) return result;
            foreach (SerializedGroup g in perSplit)
            {
                if (g == null) continue;
                if ((g.Weights?.Length ?? 0) != weld.OriginalToWelded.Length)
                    throw new ArgumentException($"Group '{g.Name}' has {g.Weights?.Length ?? 0} weights; the weld has {weld.OriginalToWelded.Length} split vertices.");
                var group = new VertexGroup(g.Name, g.Type, weld.WeldedCount);
                for (int w = 0; w < weld.WeldedCount; w++) group.Weights[w] = g.Weights[weld.WeldedToOriginal[w][0]];
                result.Add(group);
            }
            return result;
        }

        /// <summary>
        /// The custom and mask groups of <paramref name="welded"/> spread onto the split vertices:
        /// each split vertex takes its welded vertex's weight. Throws when a group's length is not
        /// the weld's welded count: a remap mistake must stop a save, not lose data.
        /// </summary>
        public static List<SerializedGroup> ToSplit(IEnumerable<VertexGroup> welded, int[] splitToWelded)
        {
            if (splitToWelded == null) throw new ArgumentNullException(nameof(splitToWelded));
            int weldedCount = 0;
            foreach (int w in splitToWelded) if (w + 1 > weldedCount) weldedCount = w + 1;
            var result = new List<SerializedGroup>();
            if (welded == null) return result;
            foreach (VertexGroup g in welded)
            {
                if (g == null || (g.Type != VertexGroupType.Custom && g.Type != VertexGroupType.Mask)) continue;
                int length = g.Weights?.Length ?? 0;
                if (length != weldedCount)
                    throw new InvalidOperationException($"Vertex group '{g.Name}' has {N(length)} weights; the mesh welds into {N(weldedCount)} vertices. " +
                                                        "Nothing was written.");
                var spread = new float[splitToWelded.Length];
                for (int s = 0; s < spread.Length; s++) spread[s] = g.Weights[splitToWelded[s]];
                result.Add(new SerializedGroup { Name = g.Name, Type = g.Type, Weights = spread });
            }
            return result;
        }

        /// <summary>True when two group lists hold the same groups in the same order, bit for bit.</summary>
        public static bool SameGroups(IReadOnlyList<SerializedGroup> a, IReadOnlyList<SerializedGroup> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i].Name, b[i].Name, StringComparison.Ordinal) || a[i].Type != b[i].Type) return false;
                float[] x = a[i].Weights, y = b[i].Weights;
                if (x == null || y == null || x.Length != y.Length) return false;
                for (int k = 0; k < x.Length; k++)
                    if (!SameValue(x[k], y[k])) return false;
            }
            return true;
        }

        // Equal values, and the same sign of zero: what a bit comparison would say for weights.
        static bool SameValue(float a, float b) => a.Equals(b) && (a != 0f || 1f / a == 1f / b);

        /// <summary>
        /// The groups of an orphaned file, offered to a session's mesh by the relink tool: the same
        /// identity check as <see cref="Read"/> against <paramref name="targetMesh"/>, then folded
        /// into <paramref name="weldedCount"/> welded vertices. Writes nothing: the session's next
        /// save keeps them in a group file of its own. (It used to copy the file over the target's
        /// file, which could overwrite a newer one.)
        /// </summary>
        public static bool Relink(VertexGroupAsset source, Mesh targetMesh, int weldedCount, out List<VertexGroup> groups)
        {
            groups = null;
            if (source == null || targetMesh == null) return false;
            VertexGroupLoad load = ReadFile(source, targetMesh);
            if (load.Refused)
            {
                Debug.LogWarning($"[Bavi-Geometry] Relink refused: {load.Problem}.");
                return false;
            }
            WeldMap weld = LegacyWeld(targetMesh);
            if (weldedCount > 0 && weld.WeldedCount != weldedCount)
            {
                Debug.LogWarning($"[Bavi-Geometry] Relink refused: the mesh welds into {N(weld.WeldedCount)} vertices here " +
                                 $"and {N(weldedCount)} in the session.");
                return false;
            }
            groups = ToWelded(load.Groups, weld);
            Debug.Log($"[Bavi-Geometry] Read {groups.Count} vertex group(s) from '{load.Path}' for relinking; the next save keeps them.");
            return true;
        }

        // ──────────────────────────────────────────────────
        // Writing (the safe writer only)
        // ──────────────────────────────────────────────────

        /// <summary>A schema 2 file for <paramref name="mesh"/>, not yet saved. Only <see cref="SafeMeshWriter"/> saves one, once.</summary>
        internal static VertexGroupAsset CreateUnsaved(Mesh mesh, IReadOnlyList<SerializedGroup> perSplit)
        {
            var asset = CreateInstance<VertexGroupAsset>();
            asset.SchemaVersion = CurrentSchemaVersion;
            asset.SplitVertexCount = mesh.vertexCount;
            asset.TopologyHash = MeshTopologyHash.V1(mesh);
            foreach (SerializedGroup g in perSplit)
            {
                if (g.Weights == null || g.Weights.Length != mesh.vertexCount)
                    throw new InvalidOperationException($"Vertex group '{g.Name}' has {g.Weights?.Length ?? 0} weights; the mesh has {mesh.vertexCount} vertices.");
                asset.Groups.Add(g.Copy());
            }
            return asset;
        }

        // ──────────────────────────────────────────────────
        // Internals
        // ──────────────────────────────────────────────────

        /// <summary>The schema 1 file a lineage shared: <c>{directory}/{baseName}_VGroups.asset</c>.</summary>
        internal static string LegacyPath(string directory, string baseName)
        {
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(baseName)) return null;
            return Path.Combine(directory, MeshNaming.SanitiseFileName(baseName) + LegacySuffix).Replace('\\', '/');
        }

        /// <summary>
        /// The weld schema 1 weights were painted in: the Mesh Editor's entry rule (0.1 × the
        /// shortest triangle edge, 1e-6 when every edge is zero, never below 1e-7), from the
        /// mesh's own positions. The transfer mask resolver used the same rule.
        /// </summary>
        internal static WeldMap LegacyWeld(Mesh mesh)
        {
            Vector3[] vertices = mesh.vertices;
            float minEdge = WeldMap.ComputeMinEdgeLength(vertices, mesh.triangles);
            float epsilon = minEdge > 0f ? minEdge * 0.1f : 1e-6f;
            return WeldMap.Build(vertices, Mathf.Max(epsilon, 1e-7f));
        }

        static string N(int value) => value.ToString("N0", CultureInfo.InvariantCulture);
    }
}
