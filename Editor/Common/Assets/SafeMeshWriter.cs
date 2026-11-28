using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE SAFE WRITER (Docs/24, rule 7): the one place a mesh version is written, for the Mesh
    /// Editor, the transfers and the bakes. Files are never overwritten and never deleted.
    ///
    /// | Rule | How |
    /// |---|---|
    /// | The next version is one above every version on disk and in the lineage's records | <c>{base}_vN</c> and <c>{stem}_vN</c> files of any letter case, <c>.mesh</c> or <c>.asset</c>, and the records (<see cref="MeshLineage.HighestVersion"/>); a number whose file was deleted is never used again |
    /// | Every planned path is checked before anything is written | The disk (Windows answers in any letter case), the AssetDatabase, and the other outputs of the same save, case-insensitively. A taken path moves to the next number; nothing is replaced |
    /// | No <c>DeleteAsset</c>, no <c>CopySerialized</c> over a version, no <c>GenerateUniqueAssetPath</c> for a versioned name | None of them is called anywhere in the writers (a source scan test pins it). <c>GenerateUniqueAssetPath</c> makes names like <c>X_v2 1.mesh</c> that no version scan reads |
    /// | Lineages join by identity (rule 8) | <see cref="MeshLineage.Admits"/>; a mesh another lineage does not admit forks <c>{base}_2</c>, <c>{base}_3</c>, … |
    /// | Every written file is checked after | Its path, its file on disk, the asset at the path; a group file is read back from disk |
    /// | The records travel | The polygon record (<see cref="MeshPolygons"/>) and the weld record (<see cref="MeshWeld"/>) when the request has them, or a transfer's source has them |
    /// | The order | New meshes first, then versions of existing meshes. A failure leaves new files at worst, never a changed one |
    /// | A failure | Stops at once; <see cref="MeshWriteResult.WrittenPaths"/> says what reached the disk. Only an output whose mesh, group file and lineage record were all written is <see cref="MeshWriteOutput.Complete"/>: a mesh whose record failed is an orphan file, not a saved version. The writer never touches the scene: callers repoint renderers only after a full success |
    /// | A lineage file edited by hand | A newer schema is never joined or rewritten (the save forks, with a warning); a base name a file cannot carry is not used for file names (<see cref="SafeBaseName"/>) |
    ///
    /// WHAT ONE OUTPUT WRITES, in this order: the mesh file <c>{stem}_vN.mesh</c> (its records
    /// added inside it), a group file <c>{stem}_vN.groups.asset</c> when the groups or the triangles
    /// changed, then the lineage file (created, or its new record saved).
    /// </summary>
    public static class SafeMeshWriter
    {
        /// <summary>
        /// Called just before each output is written, after the whole save was planned. Tests use
        /// it to put a file on a planned path, which the writer must notice and refuse.
        /// </summary>
        internal static Action<MeshWriteOutput> BeforeEachWrite;

        /// <summary>
        /// Called right after an output's mesh file is written and checked, before its records,
        /// group file and lineage record. Tests throw from it to stop a save half way through one
        /// output, which must then not count as saved (<see cref="MeshWriteOutput.Complete"/>).
        /// </summary>
        internal static Action<MeshWriteOutput> AfterEachMesh;

        /// <summary>Write one output. See <see cref="Write(IReadOnlyList{MeshWriteRequest})"/>.</summary>
        public static MeshWriteResult Write(MeshWriteRequest request) => Write(new[] { request });

        /// <summary>
        /// Plan every output, check every path, then write them all (class summary). Nothing is
        /// written when any output is refused at planning. Never throws for a refusal or a failed
        /// write: the result says what happened.
        /// </summary>
        public static MeshWriteResult Write(IReadOnlyList<MeshWriteRequest> requests) => Run(requests, write: true);

        /// <summary>What <see cref="Write(IReadOnlyList{MeshWriteRequest})"/> would write, with nothing written and no folder made.</summary>
        public static MeshWriteResult Plan(IReadOnlyList<MeshWriteRequest> requests) => Run(requests, write: false);

        /// <summary>
        /// The mesh path one request would get, when only the name is wanted (a transfer's preview,
        /// before its mesh is built): the lineage and version are chosen as a write would choose
        /// them, with no mesh, no group or record planning, nothing written and no folder made.
        /// Null with <paramref name="problem"/> when the request would be refused.
        /// </summary>
        public static string PreviewPath(MeshWriteRequest request, out string problem)
        {
            try
            {
                Planned planned = PlanOne(request, new Batch(), new MeshWriteResult(), namesOnly: true);
                problem = null;
                return planned.Output.AssetPath;
            }
            catch (Exception e)
            {
                problem = e.Message;
                return null;
            }
        }

        // ──────────────────────────────────────────────────
        // The run
        // ──────────────────────────────────────────────────

        sealed class Refusal : Exception
        {
            public Refusal(string message) : base(message) { }
        }

        sealed class BatchLineage
        {
            public MeshLineage Lineage;
            public string Path;
            public bool IsNew;
            public int Reserved;
            /// <summary>The meshes this save's outputs into the lineage are made from: a lineage made by this save admits them before its file exists.</summary>
            public readonly HashSet<string> Froms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public bool Admits(string guid, long localId, bool nameMatches) =>
                Lineage.Admits(guid, localId, nameMatches) || Froms.Contains(guid + ":" + localId.ToString(CultureInfo.InvariantCulture));
        }

        sealed class Batch
        {
            public readonly HashSet<string> Paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, BatchLineage> Lineages = new Dictionary<string, BatchLineage>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The links to a Join's inputs that are saved meshes, each once; null when there are none.</summary>
        static List<MeshVersionLink> JoinedParentsOf(MeshWriteRequest request)
        {
            if (request.JoinedInputs == null || request.JoinedInputs.Count == 0) return null;
            var links = new List<MeshVersionLink>();
            foreach (Mesh input in request.JoinedInputs)
            {
                MeshVersionLink link = MeshIdentity.LinkTo(input);
                if (link == null) continue;
                bool known = false;
                foreach (MeshVersionLink l in links)
                    if (string.Equals(l.MeshGuid, link.MeshGuid, StringComparison.OrdinalIgnoreCase) && l.LocalId == link.LocalId) known = true;
                if (!known) links.Add(link);
            }
            return links.Count > 0 ? links : null;
        }

        sealed class Planned
        {
            public MeshWriteRequest Request;
            public MeshWriteOutput Output;
            public BatchLineage Lineage;
            public MeshVersionLink Parent;
            /// <summary>A Join's other inputs (<see cref="MeshWriteRequest.JoinedInputs"/>), recorded after <see cref="Parent"/>.</summary>
            public List<MeshVersionLink> JoinedParents;
            public List<VertexGroupAsset.SerializedGroup> NewGroups;
            public string ReusedGroupsGuid = "";
            public PolygonData Polygons;
            public PolygonSourceInfo PolygonSource;
            public int[] Weld;
            /// <summary>The lineage's name as the files carry it (<see cref="SafeBaseName"/>).</summary>
            public string SafeBaseName;
        }

        static MeshWriteResult Run(IReadOnlyList<MeshWriteRequest> requests, bool write)
        {
            var result = new MeshWriteResult();
            if (requests == null || requests.Count == 0)
            {
                result.Failure = "there is nothing to write";
                return result;
            }

            var batch = new Batch();
            var plans = new List<Planned>();
            for (int i = 0; i < requests.Count; i++)
            {
                try
                {
                    Planned planned = PlanOne(requests[i], batch, result, namesOnly: false);
                    plans.Add(planned);
                    result.Outputs.Add(planned.Output);
                }
                catch (Exception e)
                {
                    // The name the user knows (the lineage asked for), not the clone's "(Clone)" name.
                    string name = !string.IsNullOrEmpty(requests[i]?.BaseName) ? requests[i].BaseName
                        : requests[i]?.Mesh != null ? requests[i].Mesh.name : $"output {i + 1}";
                    result.Failure = $"'{name}' was refused, so nothing was written: {e.Message}";
                    return result;
                }
            }

            // New meshes first, then versions of existing ones (Docs/24, Files: the order).
            var order = new List<Planned>();
            foreach (Planned p in plans) if (p.Request.IsNewMesh) order.Add(p);
            foreach (Planned p in plans) if (!p.Request.IsNewMesh) order.Add(p);
            var listedLineages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Planned p in order)
            {
                result.PlannedPaths.Add(p.Output.AssetPath);
                if (p.Output.NewGroupsFile) result.PlannedPaths.Add(p.Output.GroupsPath);
                if (p.Output.NewLineage && listedLineages.Add(p.Output.LineagePath)) result.PlannedPaths.Add(p.Output.LineagePath);
            }
            WarnLongPaths(result);

            if (!write)
            {
                result.Success = true;
                return result;
            }

            foreach (Planned p in order)
            {
                try
                {
                    WriteOne(p, result);
                }
                catch (Exception e)
                {
                    // A mesh file already on disk whose records failed is said as such: the caller
                    // must not take it for a saved version (MeshWriteOutput.Complete).
                    string what = p.Output.Written
                        ? $"'{p.Output.AssetPath}' was written, but not its group file or lineage record ({e.Message}), so it is not a saved version"
                        : $"writing '{p.Output.AssetPath}' failed: {e.Message}";
                    result.Failure = $"{what}. Already written: {result.WrittenList}. Nothing was overwritten or deleted.";
                    return result;
                }
            }
            result.Success = true;
            return result;
        }

        // ──────────────────────────────────────────────────
        // Planning
        // ──────────────────────────────────────────────────

        static Planned PlanOne(MeshWriteRequest request, Batch batch, MeshWriteResult result, bool namesOnly)
        {
            if (request == null) throw new Refusal("the request is empty");
            if (!namesOnly)
            {
                if (request.Mesh == null) throw new Refusal("there is no mesh to write");
                if (EditorUtility.IsPersistent(request.Mesh))
                    throw new Refusal($"the mesh '{request.Mesh.name}' is already an asset ({AssetDatabase.GetAssetPath(request.Mesh)}); a version is a new object");
            }

            // No folder named: the generated layout decides (Docs/36), here, so the plan, a preview and
            // the write all ask the same question.
            if (string.IsNullOrWhiteSpace(request.Directory)) GeneratedLayout.Resolve(request);
            string directory = NormaliseDirectory(request.Directory);
            string asked = !string.IsNullOrEmpty(request.BaseName) ? request.BaseName : request.Mesh != null ? request.Mesh.name : null;
            string baseName = MeshNaming.SanitiseFileName(MeshNaming.CanonicalBaseName(asked));
            string tag = string.IsNullOrEmpty(request.FileTag) ? "" : MeshNaming.SanitiseFileName(request.FileTag);
            bool fromKnown = MeshIdentity.TryGet(request.From, out string fromGuid, out long fromLocal);

            var planned = new Planned { Request = request, Parent = MeshIdentity.LinkTo(request.From), JoinedParents = JoinedParentsOf(request) };
            var output = planned.Output = new MeshWriteOutput { Request = request };

            // 1. The lineage: joined by identity, or a name of its own.
            BatchLineage lineage = ChooseLineage(request, directory, baseName, fromKnown, fromGuid, fromLocal, batch, result);
            planned.Lineage = lineage;
            output.Lineage = lineage.Lineage;
            output.LineagePath = lineage.Path;
            output.NewLineage = lineage.IsNew;
            output.LineageBaseName = lineage.Lineage.BaseName;

            // 2. The version: one above every version known, on a path nothing holds. The name comes
            // from the lineage file, which a user can edit by hand: a name a file cannot carry
            // ("Sub/Cap", "..\Cap") must never steer the write into another folder.
            string chosenBase = planned.SafeBaseName = SafeBaseName(lineage);
            string stem = chosenBase + tag;
            int highest = Math.Max(Math.Max(lineage.IsNew ? 0 : lineage.Lineage.HighestVersion, lineage.Reserved),
                                   Math.Max(MeshNaming.HighestVersionOnDisk(directory, chosenBase), MeshNaming.HighestVersionOnDisk(directory, stem)));
            if (highest > int.MaxValue - 20000)
                throw new Refusal($"the lineage '{lineage.Path}' records version {highest}; no higher version number can be written");
            int version = 1 + highest;
            string meshPath = null, twinPath = null, groupsPath = null;
            for (int guard = 0; ; guard++, version++)
            {
                if (guard > 10000) throw new Refusal($"no free version number was found for '{stem}' in '{directory}'");
                meshPath = $"{directory}/{stem}_v{version}.mesh";
                twinPath = $"{directory}/{stem}_v{version}.asset";
                groupsPath = $"{directory}/{stem}_v{version}{VertexGroupAsset.FileSuffix}";
                if (Taken(meshPath, batch) == null && Taken(twinPath, batch) == null && Taken(groupsPath, batch) == null) break;
            }
            output.AssetPath = meshPath;
            output.Version = version;
            if (namesOnly) return planned;

            // 3. The groups: a new file only when they or the triangles changed.
            PlanGroups(planned, groupsPath, fromKnown, result);

            // 4. The records the version keeps inside its file.
            PlanRecords(planned, result);

            // 5. Reserve every path, so no later output of this save can take it.
            batch.Paths.Add(meshPath);
            batch.Paths.Add(twinPath);
            if (output.NewGroupsFile) batch.Paths.Add(groupsPath);
            if (lineage.IsNew) batch.Paths.Add(lineage.Path);
            lineage.Reserved = Math.Max(lineage.Reserved, version);
            if (fromKnown) lineage.Froms.Add(fromGuid + ":" + fromLocal.ToString(CultureInfo.InvariantCulture));
            return planned;
        }

        static BatchLineage ChooseLineage(MeshWriteRequest request, string directory, string baseName,
            bool fromKnown, string fromGuid, long fromLocal, Batch batch, MeshWriteResult result)
        {
            // A version made from a recorded version continues that version's lineage when it is
            // written into the lineage's folder, whatever the mesh object is called: Unity names a
            // reimported asset after its file, so a transfer output "Body" becomes
            // "Body_Shirt_v1", and its lineage is found by identity, not by that name.
            if (!request.IsNewMesh && !request.StartsLineage && fromKnown)
            {
                MeshLineage own = MeshLineage.FindRecordOf(request.From, out _);
                string ownPath = own != null ? AssetDatabase.GetAssetPath(own) : null;
                if (own != null && own.IsFromANewerVersion)
                {
                    // Saving it here would rewrite it as this version's schema and drop what this
                    // version does not know (rule 7). It is left as it is; the save forks below.
                    WarnNewer(result, ownPath, own.SchemaVersion);
                }
                else if (!string.IsNullOrEmpty(ownPath)
                    && string.Equals(Path.GetDirectoryName(ownPath)?.Replace('\\', '/'), directory, StringComparison.OrdinalIgnoreCase))
                {
                    if (batch.Lineages.TryGetValue(ownPath, out BatchLineage planned)) return planned;
                    return batch.Lineages[ownPath] = new BatchLineage { Lineage = own, Path = ownPath };
                }
            }

            for (int k = 1; k <= 1000; k++)
            {
                string candidate = k == 1 ? baseName : baseName + "_" + k.ToString(CultureInfo.InvariantCulture);
                string lineagePath = MeshLineage.BuildAssetPath(directory, candidate);
                bool ownName = k == 1;

                if (batch.Lineages.TryGetValue(lineagePath, out BatchLineage planned))
                {
                    if (!request.IsNewMesh && !request.StartsLineage && fromKnown && planned.Admits(fromGuid, fromLocal, ownName)) return planned;
                    continue;
                }

                MeshLineage existing = MeshLineage.TryLoad(directory, candidate);
                if (existing != null)
                {
                    // A lineage of a newer schema admits nobody (MeshLineage.Admits): it is never rewritten.
                    if (existing.IsFromANewerVersion && ownName) WarnNewer(result, lineagePath, existing.SchemaVersion);
                    if (!request.IsNewMesh && !request.StartsLineage && fromKnown && existing.Admits(fromGuid, fromLocal, ownName))
                        return batch.Lineages[lineagePath] = new BatchLineage { Lineage = existing, Path = lineagePath };
                    continue;
                }

                // Something that is not a readable lineage holds the name, or another output of this save does.
                if (Taken(lineagePath, batch) != null) continue;
                // A fork, or a new mesh, takes only a name nothing uses; the mesh's own name may
                // adopt versions on disk that have no lineage file (they were found by name before).
                if ((k > 1 || request.IsNewMesh || request.StartsLineage) && !NameIsFree(directory, candidate, batch)) continue;

                string sourceGuid = "";
                long sourceLocal = 0;
                if (!request.IsNewMesh && fromKnown)
                {
                    MeshLineage fromLineage = MeshLineage.FindRecordOf(request.From, out _);
                    if (fromLineage != null) { sourceGuid = fromLineage.SourceAssetGuid; sourceLocal = fromLineage.SourceLocalId; }
                    else { sourceGuid = fromGuid; sourceLocal = fromLocal; }
                }
                // Joined also when an operation came after the Join (a Delete): the save names the last one (2.1.0, Docs/46).
                bool joined = request.Operation == MeshOperation.Join || (request.IsNewMesh && request.JoinedInputs != null && request.JoinedInputs.Count > 0);
                MeshLineageOrigin origin = joined ? MeshLineageOrigin.Joined
                    : request.IsNewMesh ? MeshLineageOrigin.Separated
                    : request.StartsLineage ? MeshLineageOrigin.Branched : MeshLineageOrigin.Source;
                var created = new BatchLineage
                {
                    Lineage = MeshLineage.CreateUnsaved(candidate, origin, sourceGuid, sourceLocal),
                    Path = lineagePath,
                    IsNew = true
                };
                created.Lineage.ModelGuid = request.ModelGuid ?? "";
                return batch.Lineages[lineagePath] = created;
            }
            throw new Refusal($"no free lineage name was found for '{baseName}' in '{directory}'");
        }

        /// <summary>
        /// Say when a planned path, with its ".meta", is longer than Windows' default limit (2.0.92): VCC
        /// backups and some tools fail on such paths, and Unity's long-path support is incomplete. The
        /// save still goes ahead (Windows with long paths on writes it); the review shows the warning.
        /// </summary>
        static void WarnLongPaths(MeshWriteResult result)
        {
            string longest = null;
            int length = 0, count = 0;
            foreach (string path in result.PlannedPaths)
            {
                int n = GeneratedLayout.FullLengthWithMeta(path);
                if (n <= GeneratedLayout.LongestSafePath) continue;
                count++;
                if (n > length) { length = n; longest = path; }
            }
            if (count == 0) return;
            result.Warnings.Add($"{count} {(count == 1 ? "path is" : "paths are")} longer than {GeneratedLayout.LongestSafePath} characters with " +
                                $"{(count == 1 ? "its" : "their")} .meta (the longest, {length}: '{longest}'). Some Windows tools and VCC backups cannot open them; " +
                                "a shorter project folder, or a folder chosen in the settings, avoids it.");
        }

        /// <summary>Say once per save that a lineage of a newer schema was left alone, and why.</summary>
        static void WarnNewer(MeshWriteResult result, string lineagePath, int schema)
        {
            if (result == null) return;
            string warning = $"The lineage '{lineagePath}' was written by a newer Bavi-Geometry (schema {schema}); " +
                             "it was left as it is, and this save starts a lineage of its own.";
            if (!result.Warnings.Contains(warning)) result.Warnings.Add(warning);
        }

        /// <summary>
        /// The lineage's name as its version files carry it. The writer makes only safe names, but
        /// a lineage file can be edited by hand: a base name with a path separator or another
        /// character a file name cannot hold ("Sub/Cap", "..\Cap"), or none at all, would put the
        /// version in another folder or nowhere. Such a lineage's files take the lineage file's own
        /// name instead, which is a file name by construction.
        /// </summary>
        static string SafeBaseName(BatchLineage lineage)
        {
            string name = lineage.Lineage.BaseName?.Trim();
            if (!string.IsNullOrEmpty(name) && name != "." && name != ".." && MeshNaming.SanitiseFileName(name) == name)
                return name;
            string file = Path.GetFileName(lineage.Path ?? "");
            const string extension = ".lineage.asset";
            if (file.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && file.Length > extension.Length)
                return file.Substring(0, file.Length - extension.Length);
            return MeshNaming.SanitiseFileName(string.IsNullOrEmpty(name) ? "UntitledMesh" : name).Replace("..", "_");
        }

        static void PlanGroups(Planned planned, string groupsPath, bool fromKnown, MeshWriteResult result)
        {
            MeshWriteRequest request = planned.Request;
            MeshWriteOutput output = planned.Output;
            Mesh mesh = request.Mesh;

            if (request.Groups != null)
            {
                int[] map = request.GroupsSplitToWelded ?? VertexGroupAsset.LegacyWeld(mesh).OriginalToWelded;
                if (map.Length != mesh.vertexCount)
                    throw new Refusal($"the weld for the vertex groups covers {map.Length} vertices; the mesh has {mesh.vertexCount}");
                List<VertexGroupAsset.SerializedGroup> perSplit;
                try { perSplit = VertexGroupAsset.ToSplit(request.Groups, map); }
                catch (InvalidOperationException e) { throw new Refusal(e.Message); }
                if (perSplit.Count == 0) return;

                VertexGroupLoad previous = fromKnown ? VertexGroupAsset.Read(request.From) : null;
                if (previous != null && previous.Loaded && previous.Schema >= 2 && SameTriangles(mesh, request.From)
                    && VertexGroupAsset.SameGroups(perSplit, previous.Groups))
                {
                    planned.ReusedGroupsGuid = previous.Guid;
                    output.GroupsPath = previous.Path;
                    return;
                }
                planned.NewGroups = perSplit;
                output.GroupsPath = groupsPath;
                output.NewGroupsFile = true;
                return;
            }

            // Carry the source's groups: a transfer or a bake keeps the triangles.
            if (!fromKnown) return;
            VertexGroupLoad load = VertexGroupAsset.Read(request.From);
            if (load.Refused)
            {
                result.Warnings.Add($"The vertex groups of '{request.From.name}' were not carried to '{output.AssetPath}': {load.Problem}.");
                return;
            }
            if (!load.Loaded || load.Groups.Count == 0) return;
            if (!SameTriangles(mesh, request.From))
            {
                result.Warnings.Add($"The vertex groups of '{request.From.name}' were not carried to '{output.AssetPath}': " +
                                    "the new mesh has other triangles.");
                return;
            }
            if (load.Schema >= 2)
            {
                planned.ReusedGroupsGuid = load.Guid;
                output.GroupsPath = load.Path;
                return;
            }
            planned.NewGroups = load.Groups;   // a schema 1 file, spread onto the split vertices once, kept as schema 2
            output.GroupsPath = groupsPath;
            output.NewGroupsFile = true;
        }

        static void PlanRecords(Planned planned, MeshWriteResult result)
        {
            MeshWriteRequest request = planned.Request;
            Mesh mesh = request.Mesh;

            planned.Polygons = request.Polygons;
            planned.PolygonSource = request.PolygonSource;
            if (request.Weld != null)
            {
                if (request.Weld.Length != mesh.vertexCount)
                    throw new Refusal($"the weld record covers {request.Weld.Length} vertices; the mesh has {mesh.vertexCount}");
                planned.Weld = request.Weld;
            }
            if (!request.CarryRecordsFromFrom || request.From == null) return;
            string fromPath = AssetDatabase.GetAssetPath(request.From);
            if (!MeshPolygons.IsNativeAssetPath(fromPath)) return;

            if (planned.Polygons == null)
            {
                MeshPolygons record = MeshPolygons.FindIn(request.From);
                if (record != null)
                {
                    if (record.TryRead(mesh, out PolygonData data, out string problem))
                    {
                        planned.Polygons = data;
                        planned.PolygonSource = record.Source;
                    }
                    else result.Warnings.Add($"The polygons of '{request.From.name}' were not carried to '{planned.Output.AssetPath}': {problem}");
                }
            }
            if (planned.Weld == null)
            {
                // The source mesh's own weld record (FindIn picks the record whose Owner it is; an
                // .asset can hold several meshes). The output has the source's triangles, so the
                // record fits it exactly when it fit the source.
                MeshWeld weldRecord = MeshWeld.FindIn(request.From);
                if (weldRecord != null)
                {
                    if (weldRecord.TryRead(mesh, out int[] splitToWelded, out string problem)) planned.Weld = splitToWelded;
                    else result.Warnings.Add($"The weld record of '{request.From.name}' was not carried to '{planned.Output.AssetPath}': {problem}");
                }
            }
        }

        // ──────────────────────────────────────────────────
        // Writing
        // ──────────────────────────────────────────────────

        static void WriteOne(Planned planned, MeshWriteResult result)
        {
            MeshWriteRequest request = planned.Request;
            MeshWriteOutput output = planned.Output;
            BeforeEachWrite?.Invoke(output);

            string directory = Path.GetDirectoryName(output.AssetPath).Replace('\\', '/');
            EnsureFolder(directory);

            // The plan checked every path; check again now, in case something appeared since.
            RequireFree(output.AssetPath);
            RequireFree(Path.ChangeExtension(output.AssetPath, ".asset").Replace('\\', '/'));
            if (output.NewGroupsFile) RequireFree(output.GroupsPath);
            MeshLineage lineage = planned.Lineage.Lineage;
            if (lineage.IsFromANewerVersion)
                throw new InvalidOperationException($"the lineage '{planned.Lineage.Path}' was written by a newer Bavi-Geometry; it is never rewritten");
            bool lineageOnDisk = AssetDatabase.Contains(lineage);
            if (!lineageOnDisk) RequireFree(planned.Lineage.Path);

            // 1. The mesh.
            Mesh mesh = request.Mesh;
            mesh.name = request.ObjectNamedAfterLineage ? planned.SafeBaseName : Path.GetFileNameWithoutExtension(output.AssetPath);
            AssetDatabase.CreateAsset(mesh, output.AssetPath);
            AssetDatabase.SaveAssetIfDirty(mesh);
            VerifyAsset(mesh, output.AssetPath);
            output.Written = true;
            output.Mesh = mesh;
            result.WrittenPaths.Add(output.AssetPath);
            AfterEachMesh?.Invoke(output);
            MeshIdentity.TryGet(mesh, out string meshGuid, out long meshLocal);

            if (request.Labels != null && request.Labels.Length > 0)
            {
                var labels = new List<string>(AssetDatabase.GetLabels(mesh));
                foreach (string label in request.Labels) if (!labels.Contains(label)) labels.Add(label);
                AssetDatabase.SetLabels(mesh, labels.ToArray());
            }

            // 2. The records inside its file. A record that cannot be kept is a warning: the
            // version is good without it (the polygons come from the FBX again; no weld record
            // means today's weld by distance).
            if (planned.Polygons != null && !MeshPolygons.Attach(mesh, planned.Polygons, planned.PolygonSource, out string polygonProblem))
                result.Warnings.Add($"The polygons of '{output.AssetPath}' were not kept with it: {polygonProblem}.");
            if (planned.Weld != null && !MeshWeld.Attach(mesh, planned.Weld, out string weldProblem))
                result.Warnings.Add($"The weld of '{output.AssetPath}' was not kept with it: {weldProblem}.");

            // 3. The group file.
            string groupsGuid = planned.ReusedGroupsGuid ?? "";
            if (planned.NewGroups != null)
            {
                VertexGroupAsset groups = VertexGroupAsset.CreateUnsaved(mesh, planned.NewGroups);
                groups.WrittenWithMeshGuid = meshGuid ?? "";
                groups.name = Path.GetFileNameWithoutExtension(output.GroupsPath);
                AssetDatabase.CreateAsset(groups, output.GroupsPath);
                AssetDatabase.SaveAssetIfDirty(groups);
                VerifyGroups(groups, output.GroupsPath, planned.NewGroups, mesh.vertexCount);
                result.WrittenPaths.Add(output.GroupsPath);
                groupsGuid = AssetDatabase.AssetPathToGUID(output.GroupsPath);
            }

            // 4. The lineage's record of it.
            var record = new MeshVersionRecord
            {
                Version = output.Version,
                MeshGuid = meshGuid ?? "",
                Operation = request.Operation,
                SplitVertexCount = mesh.vertexCount,
                TopologyHash = MeshTopologyHash.V1(mesh),
                GroupsGuid = groupsGuid,
                WrittenUtc = PolygonSourceInfo.FormatUtc(DateTime.UtcNow),
                PackageVersion = BaviGeometryVersion.Package
            };
            if (planned.Parent != null) record.Parents.Add(planned.Parent.Copy());
            // A Join's other inputs, on its new lineage's first version only (2.1.0, Docs/46): the focused input stays first,
            // which is the one the model is found through (GeneratedLayout.ModelOf).
            if (planned.Lineage.IsNew && planned.JoinedParents != null)
                foreach (MeshVersionLink link in planned.JoinedParents)
                    if (!record.HasParent(link.MeshGuid, link.LocalId)) record.Parents.Add(link.Copy());
            if (planned.Lineage.IsNew && request.IsNewMesh && string.IsNullOrEmpty(lineage.SourceAssetGuid))
            {
                // A new mesh's lineage starts from its own first version, not from the mesh it was
                // cut from: a transfer must never take the uncut mesh for its original (C1 1.5).
                lineage.SourceAssetGuid = meshGuid ?? "";
                lineage.SourceLocalId = meshLocal;
            }
            lineage.Add(record);
            if (!lineageOnDisk)
            {
                AssetDatabase.CreateAsset(lineage, planned.Lineage.Path);
                result.WrittenPaths.Add(planned.Lineage.Path);
            }
            else EditorUtility.SetDirty(lineage);
            AssetDatabase.SaveAssetIfDirty(lineage);
            string lineagePath = AssetDatabase.GetAssetPath(lineage);
            if (!string.Equals(lineagePath, planned.Lineage.Path, StringComparison.OrdinalIgnoreCase) || !File.Exists(FullPath(lineagePath)))
                throw new InvalidOperationException($"the lineage file '{planned.Lineage.Path}' could not be saved");
            output.Complete = true;

            BaviLog.Detail($"[Bavi-Geometry] Wrote '{output.AssetPath}' (lineage '{lineage.BaseName}' v{output.Version}, " +
                      $"{request.Operation.ToString().ToLowerInvariant()}, groups: " +
                      $"{(planned.NewGroups != null ? "new file" : string.IsNullOrEmpty(groupsGuid) ? "none" : "unchanged, shared")}).");
        }

        static void VerifyAsset(Mesh mesh, string path)
        {
            string actual = AssetDatabase.GetAssetPath(mesh);
            if (!string.Equals(actual, path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"the mesh was not saved at '{path}' (it is at '{actual}')");
            string full = FullPath(path);
            if (!File.Exists(full) || new FileInfo(full).Length == 0)
                throw new InvalidOperationException($"'{path}' is not on the disk after saving");
            if (AssetDatabase.LoadMainAssetAtPath(path) != mesh)
                throw new InvalidOperationException($"another asset answers at '{path}'");
        }

        static void VerifyGroups(VertexGroupAsset written, string path, List<VertexGroupAsset.SerializedGroup> expected, int vertexCount)
        {
            if (!File.Exists(FullPath(path))) throw new InvalidOperationException($"'{path}' is not on the disk after saving");
            // Read back from the file, not from memory: unload, then load again.
            Resources.UnloadAsset(written);
            var reloaded = AssetDatabase.LoadAssetAtPath<VertexGroupAsset>(path);
            if (reloaded == null) throw new InvalidOperationException($"'{path}' could not be read back");
            if (reloaded.SchemaVersion != VertexGroupAsset.CurrentSchemaVersion || reloaded.SplitVertexCount != vertexCount
                || !VertexGroupAsset.SameGroups(reloaded.Groups, expected))
                throw new InvalidOperationException($"'{path}' read back from the disk differs from what was written");
        }

        // ──────────────────────────────────────────────────
        // Paths
        // ──────────────────────────────────────────────────

        static string NormaliseDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) throw new Refusal("no folder was given");
            string path = directory.Trim().Replace('\\', '/').TrimEnd('/');
            if (!MeshOutputFolder.TryNormalise(path, out string normalised, out string problem)) throw new Refusal(problem);
            if (File.Exists(FullPath(normalised))) throw new Refusal($"'{normalised}' is a file, not a folder");
            return normalised;
        }

        /// <summary>Why <paramref name="path"/> cannot be written, or null when it is free.</summary>
        static string Taken(string path, Batch batch)
        {
            if (batch != null && batch.Paths.Contains(path)) return "another output of this save uses it";
            return TakenOnDisk(path);
        }

        static string TakenOnDisk(string path)
        {
            string full = FullPath(path);
            if (File.Exists(full) || Directory.Exists(full)) return "a file is there (in some letter case)";
            if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)))
                return "the project has an asset there";
            return null;
        }

        static void RequireFree(string path)
        {
            string why = TakenOnDisk(path);
            if (why != null) throw new InvalidOperationException($"'{path}' became taken after the save was planned ({why}); nothing there was replaced");
        }

        /// <summary>No lineage, version, or group file of <paramref name="name"/> in the folder or in this save.</summary>
        static bool NameIsFree(string directory, string name, Batch batch)
        {
            string prefix = (directory + "/" + name).ToLowerInvariant();
            foreach (string planned in batch.Paths)
                if (planned.ToLowerInvariant().StartsWith(prefix + "_v") || planned.ToLowerInvariant().StartsWith(prefix + ".")) return false;
            string full = FullPath(directory);
            if (!Directory.Exists(full)) return true;
            var pattern = new Regex($"^{Regex.Escape(name)}(_v\\d+\\..+|\\.lineage\\.asset|_VGroups\\.asset)(\\.meta)?$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            foreach (string file in Directory.GetFiles(full))
                if (pattern.IsMatch(Path.GetFileName(file))) return false;
            return true;
        }

        static void EnsureFolder(string directory)
        {
            if (AssetDatabase.IsValidFolder(directory)) return;
            string[] parts = directory.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    string full = FullPath(next);
                    if (File.Exists(full)) throw new InvalidOperationException($"'{next}' is a file, not a folder");
                    if (Directory.Exists(full)) AssetDatabase.ImportAsset(next);
                    if (!AssetDatabase.IsValidFolder(next))
                    {
                        AssetDatabase.CreateFolder(current, parts[i]);
                        if (!AssetDatabase.IsValidFolder(next)) throw new InvalidOperationException($"the folder '{next}' could not be made");
                    }
                }
                current = next;
            }
        }

        static bool SameTriangles(Mesh a, Mesh b)
        {
            if (a == null || b == null || a.vertexCount != b.vertexCount || a.subMeshCount != b.subMeshCount) return false;
            for (int s = 0; s < a.subMeshCount; s++)
                if (a.GetTopology(s) != MeshTopology.Triangles || b.GetTopology(s) != MeshTopology.Triangles) return false;
            return MeshTopologyHash.V1(a) == MeshTopologyHash.V1(b);
        }

        static string FullPath(string assetPath) => Path.GetFullPath(assetPath);
    }
}
