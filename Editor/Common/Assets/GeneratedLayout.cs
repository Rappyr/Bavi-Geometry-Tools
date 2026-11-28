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
    /// WHERE A GENERATED MESH GOES (2.0.92, Docs/36): one decision for the Mesh Editor, every transfer
    /// and the bakes, asked by the safe writer when a request names no folder, so the review's Files
    /// card, a transfer's preview and the write always agree.
    ///
    ///     Avatar/Bavi-Generated/Outfit_A/Shirt/                    a mesh of the model: its history
    ///     Avatar/Bavi-Generated/Outfit_A/Shirt separated 1/        what one operation made
    ///
    /// | # | The mesh written from | Folder |
    /// |---|---|---|
    /// | 1 | A recorded version | Its lineage's folder, old layouts included: a history never splits |
    /// | 1b | A mesh file that looks like a version but has no record | Its own folder: never taken for a model |
    /// | 2 | A model's mesh (an FBX, a mesh asset) | Its lineage anywhere in the project (by identity), continued; else <c>&lt;root&gt;/&lt;Model&gt;/&lt;Mesh&gt;/</c> |
    /// | 3 | A new mesh made by an operation | The operation's folder, chosen when the operation ran (<see cref="OperationFolder"/>) |
    /// | 4 | A mesh with no file | <c>&lt;root&gt;/Scene meshes/&lt;Mesh&gt;/</c> |
    ///
    /// <c>&lt;root&gt;</c> is <c>&lt;model folder&gt;/Bavi-Generated</c>, or the folder the user chose
    /// (<see cref="MeshOutputFolder"/>, a transfer window's Choose…). A model outside Assets uses
    /// <see cref="ProjectRoot"/>. A model folder belongs to the model its lineages record
    /// (<see cref="MeshLineage.ModelGuid"/>), never to a name: a second model with the same name gets
    /// "<c>Outfit (2)</c>"; a second mesh with one name, "<c>Body (2)</c>".
    /// </summary>
    public static class GeneratedLayout
    {
        /// <summary>The folder beside a model that holds what was made from it (the owner's name).</summary>
        public const string FolderName = "Bavi-Generated";

        /// <summary>The root for a model outside Assets (a package) and for meshes with no file.</summary>
        public const string ProjectRoot = "Assets/" + FolderName;

        /// <summary>The model folder for meshes that have no file of their own.</summary>
        public const string SceneMeshesFolder = "Scene meshes";

        /// <summary>The model a mesh came from: its file's path and GUID, and the folder name it gets.</summary>
        internal struct Model
        {
            public string Path;      // the model file ("Assets/…/Outfit_A.fbx"); null for a mesh with no file
            public string Guid;      // its GUID; "" for a mesh with no file
            public string Stem;      // the folder name asked for ("Outfit_A", "Scene meshes")
            public bool Known => !string.IsNullOrEmpty(Guid);
        }

        // ──────────────────────────────────────────────────
        // The writer's question: a request with no folder
        // ──────────────────────────────────────────────────

        /// <summary>
        /// Fill <see cref="MeshWriteRequest.Directory"/> for a request that names none, by the rules
        /// above; for a new lineage in the layout also its <see cref="MeshWriteRequest.BaseName"/> (the
        /// mesh's own name: the folder already says which model) and <see cref="MeshWriteRequest.ModelGuid"/>.
        /// </summary>
        internal static void Resolve(MeshWriteRequest request)
        {
            if (request == null || !string.IsNullOrEmpty(request.Directory)) return;
            Mesh from = request.From;
            string fromPath = from != null ? AssetDatabase.GetAssetPath(from) : null;

            // 1. A recorded version: its lineage's folder.
            MeshLineage own = from != null ? MeshLineage.FindRecordOf(from, out _) : null;
            if (own != null)
            {
                string folder = FolderOf(AssetDatabase.GetAssetPath(own));
                if (IsUnderAssets(folder))
                {
                    request.Directory = folder;
                    return;
                }
            }

            // 1b. A file that looks like a version but has no record: its own folder, as before 2.0.92.
            if (!string.IsNullOrEmpty(fromPath) && IsVersionLike(from, fromPath) && IsUnderAssets(FolderOf(fromPath)))
            {
                request.Directory = FolderOf(fromPath);
                return;
            }

            // 2. A model's mesh: its lineage wherever it is, else a new one in the layout.
            if (!request.IsNewMesh && !string.IsNullOrEmpty(fromPath))
            {
                MeshLineage existing = FindLineageOfSource(from);
                if (existing != null)
                {
                    request.Directory = FolderOf(AssetDatabase.GetAssetPath(existing));
                    request.BaseName = existing.BaseName;
                    return;
                }
            }

            Model model = ModelOf(from);
            string root = RootFor(model, request.Root);
            string modelFolder = ModelFolder(root, model);
            string meshName = SafeSegment(MeshNaming.CanonicalBaseName(from != null ? from.name
                : !string.IsNullOrEmpty(request.BaseName) ? request.BaseName : request.Mesh != null ? request.Mesh.name : "Mesh"));
            MeshIdentity.TryGet(from, out string sourceGuid, out long sourceLocal);
            request.Directory = MeshFolder(modelFolder, meshName, sourceGuid, sourceLocal);
            request.BaseName = meshName;
            request.ModelGuid = model.Guid ?? "";
        }

        /// <summary>
        /// The lineage that started from <paramref name="source"/> (a model's mesh), anywhere in the
        /// project, or null. Found by identity (its source GUID and local id); several: the one written
        /// to last. A schema 1 lineage names only the model file (local id 0): it is the mesh's only when
        /// it also carries the mesh's name, as <see cref="MeshLineage.Admits(Mesh, bool)"/> asks, so a
        /// sibling of the same FBX is never joined. One pass over the project's lineage files, as
        /// <see cref="MeshLineage.FindVersionMadeFrom"/>.
        /// </summary>
        public static MeshLineage FindLineageOfSource(Mesh source)
        {
            if (!MeshIdentity.TryGet(source, out string guid, out long localId)) return null;
            string flatName = MeshNaming.LineageBaseName(source), ownName = MeshNaming.CanonicalBaseName(source);
            MeshLineage best = null;
            string bestWritten = null;
            foreach (string found in AssetDatabase.FindAssets("t:" + nameof(MeshLineage)))
            {
                string path = AssetDatabase.GUIDToAssetPath(found);
                if (!IsUnderAssets(FolderOf(path))) continue;
                var lineage = AssetDatabase.LoadAssetAtPath<MeshLineage>(path);
                if (lineage == null || lineage.IsFromANewerVersion || lineage.Origin != MeshLineageOrigin.Source) continue;
                if (!string.Equals(lineage.SourceAssetGuid, guid, StringComparison.OrdinalIgnoreCase)) continue;
                if (lineage.SourceLocalId != localId)
                {
                    bool named = string.Equals(lineage.BaseName, flatName, StringComparison.OrdinalIgnoreCase)
                                 || string.Equals(lineage.BaseName, ownName, StringComparison.OrdinalIgnoreCase)
                                 || string.Equals(lineage.BaseName, SafeSegment(ownName), StringComparison.OrdinalIgnoreCase);
                    if (lineage.SourceLocalId != 0 || !named) continue;
                }
                string written = LastWritten(lineage);
                if (best == null || string.CompareOrdinal(written, bestWritten) > 0)
                {
                    best = lineage;
                    bestWritten = written;
                }
            }
            return best;
        }

        static string LastWritten(MeshLineage lineage)
        {
            string last = "";
            if (lineage.Versions != null)
                foreach (MeshVersionRecord r in lineage.Versions)
                    if (r != null && string.CompareOrdinal(r.WrittenUtc ?? "", last) > 0) last = r.WrittenUtc;
            return last;
        }

        // ──────────────────────────────────────────────────
        // Operation folders (rule 3)
        // ──────────────────────────────────────────────────

        /// <summary>
        /// The folder for what one operation made from <paramref name="source"/>:
        /// <c>&lt;model folder&gt;/&lt;source&gt; &lt;word&gt; &lt;n&gt;</c>, n one above the highest of that
        /// source and word on disk and in <paramref name="claimed"/> (the session's operations), so a
        /// number is never reused. Chosen when the operation runs and kept with the meshes it made.
        /// </summary>
        /// <param name="source">The source mesh's identity: a version, a model's mesh, or null for one with no file.</param>
        /// <param name="sourceName">The name the folder starts with: <see cref="DisplayName"/>, or a new mesh's own name.</param>
        /// <param name="besideFolder">A folder the source's own files are in or will be (a new mesh's operation folder): the new folder goes beside it, at the same depth.</param>
        /// <param name="word">"separated", "separated by material", "duplicated", "joined" …</param>
        /// <param name="root">The folder the user chose, or null for Bavi-Generated beside the model.</param>
        /// <param name="claimed">Folders this session already handed out; the new one is added.</param>
        /// <param name="modelGuid">The model the folder belongs to, for the lineages written there.</param>
        /// <param name="reuse">Folders handed out since the last save (2.0.93): a folder of the same source and word
        /// among them is returned again, so one save's Separates of a mesh share one folder. The new one is added.</param>
        public static string OperationFolder(Mesh source, string sourceName, string besideFolder, string word, string root,
            ISet<string> claimed, out string modelGuid, ISet<string> reuse = null)
        {
            string modelFolder;
            modelGuid = "";
            if (!string.IsNullOrEmpty(besideFolder) && IsUnderAssets(besideFolder))
            {
                modelFolder = FolderOf(besideFolder);
                modelGuid = ModelGuidOfFolder(modelFolder) ?? ModelOf(source).Guid ?? "";
            }
            else if (TryNewLayoutModelFolder(source, out string placed, out string placedGuid))
            {
                modelFolder = placed;
                modelGuid = placedGuid;
            }
            else
            {
                Model model = ModelOf(source);
                modelFolder = ModelFolder(RootFor(model, root), model);
                modelGuid = model.Guid ?? "";
            }

            string stem = SafeSegment(string.IsNullOrWhiteSpace(sourceName) ? "Mesh" : sourceName.Trim()) + " " + word;
            var pattern = new Regex("^" + Regex.Escape(stem) + " (\\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (reuse != null)
                foreach (string path in reuse)
                    if (string.Equals(FolderOf(path), modelFolder, StringComparison.OrdinalIgnoreCase) && pattern.IsMatch(Path.GetFileName(path)))
                        return path;
            int highest = 0;
            foreach (string name in ChildFolderNames(modelFolder))
            {
                Match m = pattern.Match(name);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int n)) highest = Math.Max(highest, n);
            }
            if (claimed != null)
                foreach (string path in claimed)
                {
                    if (!string.Equals(FolderOf(path), modelFolder, StringComparison.OrdinalIgnoreCase)) continue;
                    Match m = pattern.Match(Path.GetFileName(path));
                    if (m.Success && int.TryParse(m.Groups[1].Value, out int n)) highest = Math.Max(highest, n);
                }
            string folder = modelFolder + "/" + stem + " " + (highest + 1).ToString(CultureInfo.InvariantCulture);
            claimed?.Add(folder);
            reuse?.Add(folder);
            return folder;
        }

        /// <summary>A version already in the new layout (its lineage records its model): the model folder its lineage folder sits in.</summary>
        static bool TryNewLayoutModelFolder(Mesh source, out string modelFolder, out string modelGuid)
        {
            modelFolder = null;
            modelGuid = null;
            MeshLineage lineage = source != null ? MeshLineage.FindRecordOf(source, out _) : null;
            if (lineage == null || string.IsNullOrEmpty(lineage.ModelGuid)) return false;
            string lineageFolder = FolderOf(AssetDatabase.GetAssetPath(lineage));
            string parent = FolderOf(lineageFolder);
            if (!IsUnderAssets(parent)) return false;
            modelFolder = parent;
            modelGuid = lineage.ModelGuid;
            return true;
        }

        /// <summary>
        /// The name a mesh's folder and its operation folders start with: a model's mesh's own name;
        /// a version's lineage name without the "<c>&lt;FBX&gt;_</c>" prefix lineages before 2.0.92 carry.
        /// </summary>
        public static string DisplayName(Mesh mesh)
        {
            if (mesh == null) return "Mesh";
            MeshLineage lineage = MeshLineage.FindRecordOf(mesh, out _);
            if (lineage == null) return MeshNaming.CanonicalBaseName(mesh);
            string name = lineage.BaseName ?? MeshNaming.CanonicalBaseName(mesh);
            Model model = ModelOf(mesh);
            if (model.Known && !string.IsNullOrEmpty(model.Path))
            {
                string prefix = Path.GetFileNameWithoutExtension(model.Path) + "_";
                if (name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    name = name.Substring(prefix.Length);
            }
            return name;
        }

        // ──────────────────────────────────────────────────
        // The model a mesh came from
        // ──────────────────────────────────────────────────

        /// <summary>
        /// The model file <paramref name="mesh"/> came from: itself for a model's mesh; for a version, the
        /// model its lineage records, or the one its source and parent links lead to (separated and
        /// joined lineages start from their own first version). A mesh with no file: "Scene meshes".
        /// </summary>
        internal static Model ModelOf(Mesh mesh)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int depth = 0; depth < 32 && mesh != null; depth++)
            {
                if (!MeshIdentity.TryGet(mesh, out string guid, out long local)) break;
                if (!seen.Add(guid + ":" + local.ToString(CultureInfo.InvariantCulture))) break;
                string path = AssetDatabase.GetAssetPath(mesh);
                if (!MeshPolygons.IsNativeAssetPath(path)) return ModelAt(path);

                MeshLineage lineage = MeshLineage.FindRecordOf(mesh, out MeshVersionRecord record);
                if (lineage == null)
                    return IsVersionLike(mesh, path) ? Unknown(mesh) : ModelAt(path);
                if (!string.IsNullOrEmpty(lineage.ModelGuid))
                {
                    string modelPath = AssetDatabase.GUIDToAssetPath(lineage.ModelGuid);
                    if (!string.IsNullOrEmpty(modelPath)) return ModelAt(modelPath);
                }
                Mesh next = null;
                if ((lineage.Origin == MeshLineageOrigin.Source || lineage.Origin == MeshLineageOrigin.Branched) && !string.IsNullOrEmpty(lineage.SourceAssetGuid))
                    next = LoadMesh(lineage.SourceAssetGuid, lineage.SourceLocalId);
                if (next == null || next == mesh)
                {
                    MeshVersionRecord first = lineage.Versions != null && lineage.Versions.Count > 0 ? lineage.Versions[0] : record;
                    MeshVersionLink parent = first?.Parents != null && first.Parents.Count > 0 ? first.Parents[0] : null;
                    next = parent != null ? LoadMesh(parent.MeshGuid, parent.LocalId) : null;
                }
                if (next == null || next == mesh) return Unknown(mesh);
                mesh = next;
            }
            return new Model { Path = null, Guid = "", Stem = SceneMeshesFolder };
        }

        static Model ModelAt(string path) => new Model
        {
            Path = path,
            Guid = AssetDatabase.AssetPathToGUID(path) ?? "",
            Stem = SafeSegment(Path.GetFileNameWithoutExtension(path))
        };

        /// <summary>A version whose model cannot be found (a broken link): its own folder's name stands for it.</summary>
        static Model Unknown(Mesh mesh) => new Model { Path = null, Guid = "", Stem = SceneMeshesFolder };

        static Mesh LoadMesh(string guid, long localId) => MeshIdentity.Load(guid, localId);

        // ──────────────────────────────────────────────────
        // Roots and folders
        // ──────────────────────────────────────────────────

        /// <summary><paramref name="chosen"/> when given; otherwise the model's folder's Bavi-Generated, or <see cref="ProjectRoot"/>.</summary>
        internal static string RootFor(Model model, string chosen)
        {
            if (!string.IsNullOrEmpty(chosen) && MeshOutputFolder.TryNormalise(chosen, out string normalised, out _)) return normalised;
            string projectChosen = MeshOutputFolder.ForSaving;
            if (!string.IsNullOrEmpty(projectChosen)) return projectChosen;
            string folder = !string.IsNullOrEmpty(model.Path) ? FolderOf(model.Path) : null;
            return IsUnderAssets(folder) ? folder + "/" + FolderName : ProjectRoot;
        }

        /// <summary>
        /// The model's folder under <paramref name="root"/>: its name, or "<c>Name (2)</c>", … when a folder
        /// of that name belongs to another model (its lineages record another <see cref="MeshLineage.ModelGuid"/>).
        /// An existing folder keeps its own spelling.
        /// </summary>
        internal static string ModelFolder(string root, Model model)
        {
            string stem = string.IsNullOrEmpty(model.Stem) ? SceneMeshesFolder : model.Stem;
            for (int k = 1; k <= 1000; k++)
            {
                string name = k == 1 ? stem : stem + " (" + k.ToString(CultureInfo.InvariantCulture) + ")";
                string existing = ExistingChild(root, name);
                if (existing == null) return root + "/" + name;
                string path = root + "/" + existing;
                string owner = ModelGuidOfFolder(path);
                if (owner == null || !model.Known || string.Equals(owner, model.Guid, StringComparison.OrdinalIgnoreCase)) return path;
            }
            throw new InvalidOperationException($"no free folder name for '{stem}' in '{root}'");
        }

        /// <summary>
        /// The mesh's folder under its model's folder: its name, or "<c>Name (2)</c>", … when that folder
        /// holds the lineage of another source (another mesh of the same name, or the same name in another case).
        /// </summary>
        internal static string MeshFolder(string modelFolder, string meshName, string sourceGuid, long sourceLocal)
        {
            for (int k = 1; k <= 1000; k++)
            {
                string name = k == 1 ? meshName : meshName + " (" + k.ToString(CultureInfo.InvariantCulture) + ")";
                string existing = ExistingChild(modelFolder, name);
                if (existing == null) return modelFolder + "/" + name;
                string path = modelFolder + "/" + existing;
                if (FolderHoldsOnlySource(path, sourceGuid, sourceLocal)) return path;
            }
            throw new InvalidOperationException($"no free folder name for '{meshName}' in '{modelFolder}'");
        }

        /// <summary>True when no lineage in <paramref name="folder"/> started from another mesh than the source.</summary>
        static bool FolderHoldsOnlySource(string folder, string sourceGuid, long sourceLocal)
        {
            foreach (MeshLineage lineage in LineagesIn(folder, recursive: false))
            {
                bool same = !string.IsNullOrEmpty(sourceGuid)
                    && string.Equals(lineage.SourceAssetGuid, sourceGuid, StringComparison.OrdinalIgnoreCase)
                    && (lineage.SourceLocalId == sourceLocal || lineage.SourceLocalId == 0);
                if (!same) return false;
            }
            return true;
        }

        /// <summary>The model a folder belongs to, read from the lineages under it; null when none says.</summary>
        static string ModelGuidOfFolder(string folder)
        {
            foreach (MeshLineage lineage in LineagesIn(folder, recursive: true))
                if (!string.IsNullOrEmpty(lineage.ModelGuid)) return lineage.ModelGuid;
            return null;
        }

        static IEnumerable<MeshLineage> LineagesIn(string folder, bool recursive)
        {
            if (string.IsNullOrEmpty(folder) || !AssetDatabase.IsValidFolder(folder)) yield break;
            foreach (string found in AssetDatabase.FindAssets("t:" + nameof(MeshLineage), new[] { folder }))
            {
                string path = AssetDatabase.GUIDToAssetPath(found);
                if (!recursive && !string.Equals(FolderOf(path), folder, StringComparison.OrdinalIgnoreCase)) continue;
                var lineage = AssetDatabase.LoadAssetAtPath<MeshLineage>(path);
                if (lineage != null) yield return lineage;
            }
        }

        /// <summary>The name of <paramref name="parent"/>'s child folder called <paramref name="name"/> in any letter case, on disk or in Unity; null when there is none.</summary>
        static string ExistingChild(string parent, string name)
        {
            string full = FullPath(parent);
            if (!string.IsNullOrEmpty(full) && Directory.Exists(full))
                foreach (string dir in Directory.GetDirectories(full))
                {
                    string child = Path.GetFileName(dir);
                    if (string.Equals(child, name, StringComparison.OrdinalIgnoreCase)) return child;
                }
            return AssetDatabase.IsValidFolder(parent + "/" + name) ? name : null;
        }

        static IEnumerable<string> ChildFolderNames(string parent)
        {
            string full = FullPath(parent);
            if (string.IsNullOrEmpty(full) || !Directory.Exists(full)) yield break;
            foreach (string dir in Directory.GetDirectories(full)) yield return Path.GetFileName(dir);
        }

        // ──────────────────────────────────────────────────
        // Names and paths
        // ──────────────────────────────────────────────────

        static readonly HashSet<string> SpecialFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Resources", "Editor", "Plugins", "StreamingAssets", "Gizmos", "Editor Default Resources", "Standard Assets", "cvs"
        };

        static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        static readonly string[] BundleEndings = { ".bundle", ".framework", ".plugin", ".androidlib", ".xcframework", ".tmp" };

        /// <summary>
        /// A name as one folder of a path: cleaned like a file name, trailing dots and spaces cut, and
        /// changed when Unity or Windows would treat it specially: a name Unity ignores (a leading
        /// "<c>.</c>", a trailing "<c>~</c>", <c>cvs</c>, "<c>.tmp</c>"), a special folder (<c>Resources</c>,
        /// <c>Editor</c>, …), a Windows reserved name (<c>CON</c>, <c>NUL.001</c>, <c>CONIN$</c>), or a
        /// plugin-bundle ending ("<c>.bundle</c>"). Empty becomes "Mesh".
        /// </summary>
        public static string SafeSegment(string name)
        {
            string s = string.IsNullOrEmpty(name) ? "" : name;
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            s = s.Trim().TrimEnd('.', ' ');
            if (s.Length == 0) return "Mesh";
            if (s.StartsWith(".", StringComparison.Ordinal)) s = "_" + s;
            int dot = s.IndexOf('.');
            string device = dot >= 0 ? s.Substring(0, dot) : s;
            if (ReservedNames.Contains(device.TrimEnd(' '))) s = "_" + s;
            if (SpecialFolders.Contains(s) || s.EndsWith("~", StringComparison.Ordinal)) s += "_";
            foreach (string ending in BundleEndings)
                if (s.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) { s += "_"; break; }
            return s;
        }

        /// <summary>
        /// A mesh file with no lineage record that still looks like a version: a "<c>_vN</c>" name, a
        /// transfer's label, or a place in a Bavi-Generated tree or under <c>Assets/BaviGeometry</c>.
        /// Such a file is saved in its own folder (rule 1b), never taken for a model.
        /// </summary>
        public static bool IsVersionLike(Mesh mesh, string path)
        {
            if (string.IsNullOrEmpty(path) || !MeshPolygons.IsNativeAssetPath(path)) return false;
            if (MeshNaming.ParseVersion(Path.GetFileNameWithoutExtension(path)) >= 1) return true;
            if (LineageTransferOutput.IsTransferOutput(mesh)) return true;
            string p = path.Replace('\\', '/');
            if (p.IndexOf("/" + FolderName + "/", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return p.StartsWith("Assets/BaviGeometry/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The folder part of a project path, with forward slashes.</summary>
        public static string FolderOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string dir = Path.GetDirectoryName(path);
            return string.IsNullOrEmpty(dir) ? null : dir.Replace('\\', '/');
        }

        static bool IsUnderAssets(string folder) =>
            !string.IsNullOrEmpty(folder) && (folder == "Assets" || folder.StartsWith("Assets/", StringComparison.Ordinal));

        static string FullPath(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath)) return null;
            try { return Path.GetFullPath(projectPath); }
            catch (Exception) { return null; }
        }

        /// <summary>The longest path, with its ".meta", that Windows' default limit allows (MAX_PATH less the terminator).</summary>
        public const int LongestSafePath = 259;

        /// <summary>The full length of <paramref name="projectPath"/>'s ".meta" file, as Windows counts it.</summary>
        public static int FullLengthWithMeta(string projectPath)
        {
            string full = FullPath(projectPath);
            return full == null ? 0 : full.Length + ".meta".Length;
        }
    }
}
