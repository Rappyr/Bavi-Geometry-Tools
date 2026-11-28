using BaviGeometry.Common;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Centralised mesh-name canonicalisation. Every save path in the editor
    /// feeds names through <see cref="CanonicalBaseName"/> so that versioning
    /// and sidecar-keying stay consistent across code paths.
    /// </summary>
    public static class MeshNaming
    {
        // Iterative _v{N} stripping — handles accidental double-versioning like
        // "Shoes_v1_v1" or "Shoes_v2_v3" without a single pass leaving residue.
        static readonly Regex VersionSuffixRegex = new Regex(@"_v\d+$", RegexOptions.Compiled);
        // Unity's in-memory working copy tag.
        public const string EditingTag = " (Editing)";
        // Unity's auto-rename tag on duplicates, e.g. "Shoes (1)" or "Shoes (2)".
        static readonly Regex UnityDuplicateRegex = new Regex(@"\s*\(\d+\)$", RegexOptions.Compiled);
        const string CloneTag = " (Clone)";

        /// <summary>
        /// Returns the canonical, version-free base name for a mesh name string.
        /// Strips the in-memory editing tag, any number of trailing "_v\d+" tokens,
        /// Unity's "(Clone)" and "(N)" suffixes, and surrounding whitespace.
        /// </summary>
        public static string CanonicalBaseName(string rawName)
        {
            if (string.IsNullOrEmpty(rawName)) return "UntitledMesh";

            string name = rawName;

            // Strip editing tag first — it's an in-memory marker, never on disk.
            int editingIdx = name.IndexOf(EditingTag);
            if (editingIdx >= 0)
                name = name.Substring(0, editingIdx);

            name = name.Trim();

            // Strip "(Clone)" and "(N)" repeatedly — Unity can stack them.
            bool changed;
            do
            {
                changed = false;
                if (name.EndsWith(CloneTag))
                {
                    name = name.Substring(0, name.Length - CloneTag.Length).TrimEnd();
                    changed = true;
                }
                var dupMatch = UnityDuplicateRegex.Match(name);
                if (dupMatch.Success)
                {
                    name = name.Substring(0, dupMatch.Index).TrimEnd();
                    changed = true;
                }
            }
            while (changed);

            // Strip "_v{N}" iteratively to collapse stacked versions.
            while (VersionSuffixRegex.IsMatch(name))
                name = VersionSuffixRegex.Replace(name, "");

            name = name.Trim();
            if (string.IsNullOrEmpty(name)) return "UntitledMesh";
            return name;
        }

        /// <summary>
        /// Canonical base name convenience for a Mesh asset. Falls back to the
        /// source asset filename when <c>mesh.name</c> is blank.
        /// </summary>
        public static string CanonicalBaseName(Mesh mesh)
        {
            if (mesh == null) return "UntitledMesh";
            if (!string.IsNullOrEmpty(mesh.name))
                return CanonicalBaseName(mesh.name);

            string assetPath = AssetDatabase.GetAssetPath(mesh);
            if (!string.IsNullOrEmpty(assetPath))
                return CanonicalBaseName(Path.GetFileNameWithoutExtension(assetPath));

            return "UntitledMesh";
        }

        /// <summary>
        /// Prefix used to disambiguate mesh names that live inside different
        /// model files (FBX/blend/obj/dae). Returns "" for standalone .mesh assets.
        /// </summary>
        public static string SourceAssetPrefix(Mesh mesh)
        {
            if (mesh == null) return "";
            string assetPath = AssetDatabase.GetAssetPath(mesh);
            if (string.IsNullOrEmpty(assetPath)) return "";
            string ext = Path.GetExtension(assetPath).ToLowerInvariant();
            if (ext == ".fbx" || ext == ".blend" || ext == ".obj" || ext == ".dae")
            {
                string prefix = Path.GetFileNameWithoutExtension(assetPath);
                return prefix + "_";
            }
            return "";
        }

        /// <summary>
        /// Canonical base name with source-asset disambiguation prefix applied.
        /// This is the key used for lineage and vertex-group sidecar filenames.
        /// The prefix is skipped when the mesh name already equals the FBX
        /// filename (e.g. <c>Cloth_1.fbx</c> containing a mesh also called
        /// <c>Cloth_1</c>) to avoid redundant names like <c>Cloth_1_Cloth_1</c>.
        /// </summary>
        public static string LineageBaseName(Mesh mesh)
        {
            string canonical = CanonicalBaseName(mesh);
            string prefix = SourceAssetPrefix(mesh);
            if (string.IsNullOrEmpty(prefix)) return canonical;
            // Strip the trailing "_" from the prefix to compare against the mesh name.
            string prefixBase = prefix.Length > 0 ? prefix.Substring(0, prefix.Length - 1) : prefix;
            if (string.Equals(prefixBase, canonical, System.StringComparison.OrdinalIgnoreCase))
                return canonical;
            return prefix + canonical;
        }

        /// <summary>
        /// Sanitise a string for use as a filesystem filename.
        /// </summary>
        public static string SanitiseFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "UntitledMesh";
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        /// <summary>
        /// The next version number for "{baseName}_v{N}" in a directory: one more than any version
        /// already there, and a number whose file does not exist. Returns 1 when none exist. The
        /// safe writer (<see cref="SafeMeshWriter"/>) also counts the lineage's records and the
        /// other outputs of the same save; this is the disk's half, kept for previews and tests.
        ///
        /// | Counts | Why |
        /// |---|---|
        /// | Any letter case ("shoes_v3.mesh" for "Shoes") | Windows paths ignore case: "Shoes_v3.mesh" is that file, and writing it would overwrite it. Until 2.0.27 the scan matched case exactly. |
        /// | ".mesh" and ".asset" | Older transfer outputs were ".asset"; a version number is never used twice. |
        /// </summary>
        public static int FindNextVersion(string directory, string baseName)
        {
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(baseName))
                return 1;
            string fullDir = Path.GetFullPath(directory);
            if (!Directory.Exists(fullDir)) return 1;

            // Belt and braces: the number returned names no file, whatever the scan missed.
            int next = HighestVersionOnDisk(directory, baseName) + 1;
            while (File.Exists(Path.Combine(fullDir, $"{baseName}_v{next}.mesh")) || File.Exists(Path.Combine(fullDir, $"{baseName}_v{next}.asset")))
                next++;
            return next;
        }

        /// <summary>
        /// The highest N of a "{baseName}_v{N}.mesh" or ".asset" file in the directory, in any
        /// letter case; 0 when there is none.
        /// </summary>
        public static int HighestVersionOnDisk(string directory, string baseName)
        {
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(baseName)) return 0;
            string fullDir = Path.GetFullPath(directory);
            if (!Directory.Exists(fullDir)) return 0;

            int maxVersion = 0;
            var pattern = new Regex($"^{Regex.Escape(baseName)}_v(\\d+)\\.(mesh|asset)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            foreach (string filePath in Directory.GetFiles(fullDir))
            {
                var match = pattern.Match(Path.GetFileName(filePath));
                if (match.Success && int.TryParse(match.Groups[1].Value, out int ver) && ver > maxVersion)
                    maxVersion = ver;
            }
            return maxVersion;
        }

        /// <summary>
        /// Parses the <c>_v{N}</c> version number from a mesh name.
        /// Returns 0 when no version suffix is present.
        /// </summary>
        public static int ParseVersion(string meshName)
        {
            if (string.IsNullOrEmpty(meshName)) return 0;
            var match = Regex.Match(meshName, @"_v(\d+)$");
            if (match.Success && int.TryParse(match.Groups[1].Value, out int ver))
                return ver;
            return 0;
        }
    }
}
