using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHERE NEW MESHES GO: one setting per project, shared by the Mesh Editor, the transfers and the
    /// bakes (2.0.92, Docs/36).
    ///
    /// | Value | Meaning |
    /// |---|---|
    /// | "" (the default) | <c>Bavi-Generated</c> beside each model: <c>&lt;model folder&gt;/Bavi-Generated/&lt;Model&gt;/…</c> (<see cref="GeneratedLayout"/>) |
    /// | A folder under Assets | The same structure inside that folder: <c>&lt;chosen&gt;/&lt;Model&gt;/…</c> |
    ///
    /// Either way a mesh that has a lineage keeps saving in its lineage's folder: the setting places new
    /// meshes only, so a mesh's history never splits.
    ///
    /// | History | |
    /// |---|---|
    /// | Until 2.0.30 | The machine-wide preference <c>BMeshEditor_OutputFolder</c>; read once (<see cref="Migrate"/>) |
    /// | 2.0.30 to 2.0.91 | Default <c>Assets/BaviGeometry/Meshes</c>; "" meant "next to the mesh being saved" |
    /// | 2.0.92 | Both become the new default (<see cref="MigrateLayout"/>, once per project); any other folder stays the chosen one |
    /// </summary>
    public static class MeshOutputFolder
    {
        /// <summary>The project folder new versions went to by default from 2.0.30 to 2.0.91.</summary>
        internal const string LegacyDefaultFolder = "Assets/BaviGeometry/Meshes";

        /// <summary>The machine-wide preference this setting replaced in 2.0.30.</summary>
        internal const string LegacyPreferenceKey = "BMeshEditor_OutputFolder";

        /// <summary>The layout the stored value is in (<see cref="BaviGeometryProjectSettings.LayoutVersion"/>).</summary>
        internal const int CurrentLayoutVersion = 1;

        /// <summary>The folder the user chose for new meshes, or "" for Bavi-Generated beside each model.</summary>
        public static string Folder
        {
            get
            {
                var settings = BaviGeometryProjectSettings.instance;
                bool changed = false;
                if (!settings.OutputFolderMigrated)
                {
                    bool hasLegacy = EditorPrefs.HasKey(LegacyPreferenceKey);
                    string legacy = hasLegacy ? EditorPrefs.GetString(LegacyPreferenceKey, "") : null;
                    settings.MeshOutputFolder = Migrate(hasLegacy, legacy, out string note);
                    settings.OutputFolderMigrated = true;
                    changed = true;
                    if (note != null) Debug.Log("[Bavi-Geometry] " + note);
                }
                if (settings.LayoutVersion < CurrentLayoutVersion)
                {
                    settings.MeshOutputFolder = MigrateLayout(settings.MeshOutputFolder, out string note);
                    settings.LayoutVersion = CurrentLayoutVersion;
                    changed = true;
                    if (note != null) Debug.Log("[Bavi-Geometry] " + note);
                }
                if (changed) settings.SaveNow();
                return settings.MeshOutputFolder;
            }
        }

        /// <summary>The chosen folder, or null for Bavi-Generated beside each model.</summary>
        public static string ForSaving
        {
            get
            {
                string folder = Folder;
                return string.IsNullOrEmpty(folder) ? null : folder;
            }
        }

        /// <summary>True when new meshes go to Bavi-Generated beside their model (the default).</summary>
        public static bool IsBesideTheModel => string.IsNullOrEmpty(Folder);

        /// <summary>
        /// Set the project's choice: a folder under Assets (an absolute path inside this project's Assets
        /// folder is turned into one), or "" for Bavi-Generated beside each model. False, with the reason,
        /// for a folder outside Assets: nothing can be written there as an asset.
        /// </summary>
        public static bool Set(string folder, out string problem)
        {
            string normalised = "";
            if (!string.IsNullOrEmpty(folder) && !TryNormalise(folder, out normalised, out problem)) return false;
            problem = null;
            var settings = BaviGeometryProjectSettings.instance;
            settings.MeshOutputFolder = normalised;
            settings.OutputFolderMigrated = true;
            settings.LayoutVersion = CurrentLayoutVersion;
            settings.SaveNow();
            return true;
        }

        /// <summary>
        /// A folder as the project names it ("Assets/…", forward slashes, no trailing slash), from a
        /// project path or an absolute path inside this project's Assets folder. False for anything
        /// outside Assets, or a path that climbs out with "..".
        /// </summary>
        public static bool TryNormalise(string folder, out string projectRelative, out string problem)
        {
            projectRelative = null;
            if (string.IsNullOrWhiteSpace(folder))
            {
                problem = "no folder given";
                return false;
            }
            string path = folder.Trim().Replace('\\', '/').TrimEnd('/');
            string projectRoot = Path.GetFullPath(".").Replace('\\', '/').TrimEnd('/');
            if (Path.IsPathRooted(path))
            {
                if (!path.StartsWith(projectRoot + "/", StringComparison.OrdinalIgnoreCase))
                {
                    problem = $"'{folder}' is outside this project; choose a folder inside its Assets folder";
                    return false;
                }
                path = path.Substring(projectRoot.Length + 1);
            }
            foreach (string part in path.Split('/'))
                if (part == ".." || part == ".")
                {
                    problem = $"'{folder}' uses '{part}'; name the folder directly";
                    return false;
                }
            if (!string.Equals(path, "Assets", StringComparison.Ordinal) && !path.StartsWith("Assets/", StringComparison.Ordinal))
            {
                problem = $"'{folder}' is not inside the Assets folder; only folders there can hold mesh assets";
                return false;
            }
            foreach (char c in Path.GetInvalidPathChars())
                if (path.IndexOf(c) >= 0)
                {
                    problem = $"'{folder}' contains a character not allowed in file paths";
                    return false;
                }
            projectRelative = path;
            problem = null;
            return true;
        }

        /// <summary>
        /// The project's value from the machine-wide preference read once (2.0.30): a folder inside the
        /// project keeps that folder; "" keeps "" (now Bavi-Generated beside the model); a preference never
        /// set, or set outside this project, gives "". <paramref name="note"/> says what was taken, or null.
        /// </summary>
        internal static string Migrate(bool hasLegacy, string legacyValue, out string note)
        {
            note = null;
            if (!hasLegacy || string.IsNullOrEmpty(legacyValue)) return "";
            if (TryNormalise(legacyValue, out string folder, out string problem))
            {
                note = $"This project's mesh output folder is '{folder}', taken once from the old machine-wide preference.";
                return folder;
            }
            note = $"The old machine-wide output folder was not used for this project ({problem}); new meshes go to Bavi-Generated beside their model.";
            return "";
        }

        /// <summary>
        /// The 2.0.92 layout, once per project: "next to the mesh being saved" ("") and the old default
        /// <see cref="LegacyDefaultFolder"/> both become "" (Bavi-Generated beside each model); any other
        /// folder stays the chosen one. <paramref name="note"/> says what changed, or null.
        /// </summary>
        internal static string MigrateLayout(string value, out string note)
        {
            note = null;
            if (string.IsNullOrEmpty(value)) return "";
            if (string.Equals(value.Replace('\\', '/').TrimEnd('/'), LegacyDefaultFolder, StringComparison.OrdinalIgnoreCase))
            {
                note = $"New meshes now go to Bavi-Generated beside their model (2.0.92); those already saved in '{LegacyDefaultFolder}' keep saving there.";
                return "";
            }
            return value;
        }
    }
}
