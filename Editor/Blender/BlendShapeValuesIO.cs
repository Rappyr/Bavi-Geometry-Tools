using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Blender
{
    /// <summary>
    /// Exports / imports blendshape slider values (weights) to/from a simple JSON
    /// preset file.  Designed for fast round-tripping between Unity and Blender
    /// when working with hundreds of blendshapes.
    ///
    /// The file stores values in Unity's 0–100 scale.  The companion Blender addon
    /// converts to/from 0.0–1.0 on its side.  Multiple named presets can live in
    /// one file so you can accumulate snapshots and cycle through them in Blender.
    ///
    /// A FILE THAT IS ALREADY THERE (Docs/48, rules 4 and 5) is added to only when this version can read it
    /// (<see cref="TryRead"/>). It is left byte for byte, and the export or import says why, when it is:
    ///
    /// | The file | Until 2.1.0 |
    /// |---|---|
    /// | Not a shape values file, or damaged | An export replaced it with a file holding only the new preset |
    /// | Written by a newer Bavi-Geometry (<c>version</c> above <see cref="CurrentVersion"/>) | An export rewrote it without what this version does not know; an import read it as this version's |
    /// </summary>
    public static class BlendShapeValuesIO
    {
        internal const string LastDirKey = "Bavi_BlendShapeValuesDir";
        const string FileFilter = "bsvalues";

        /// <summary>The <c>format</c> every shape values file names; the Blender add-on checks it too.</summary>
        internal const string Format = "bavi_blendshape_values";

        /// <summary>The <c>version</c> this code writes and the highest it reads. Raise it with any change to the file (Docs/48).</summary>
        internal const int CurrentVersion = 1;

        // ── Serializable data model (JsonUtility-friendly) ──────────────

        [Serializable]
        class ValuesFile
        {
            public string format = Format;
            public int version = CurrentVersion;
            public string meshName = "";
            public List<Preset> presets = new List<Preset>();
        }

        /// <summary>The two fields that say what a file is, read without <see cref="ValuesFile"/>'s defaults filling them in.</summary>
        [Serializable]
        class Header
        {
            public string format = "";
            public int version;
        }

        [Serializable]
        class Preset
        {
            public string name = "";
            public string source = "";
            public List<ShapeEntry> shapes = new List<ShapeEntry>();
        }

        [Serializable]
        class ShapeEntry
        {
            public string name = "";
            public float value;
        }

        // ── Public result structs ───────────────────────────────────────

        public struct ExportResult
        {
            public int Count;
            public string PresetName;
            public string FilePath;
            /// <summary>Why nothing was written, in words for the user; null when the preset was saved.</summary>
            public string Problem;
        }

        public struct ImportResult
        {
            public int Applied;
            public int Skipped;
            public int Total;
            public string PresetName;
            /// <summary>Why nothing was applied, in words for the user; null when the preset was read.</summary>
            public string Problem;
        }

        // ── Core API ────────────────────────────────────────────────────

        /// <summary>
        /// Export current blendshape weights as a new preset.  If the file
        /// already exists, the preset is appended; otherwise a new file is created.
        /// </summary>
        public static ExportResult Export(SkinnedMeshRenderer smr, string path,
            string presetName = null, bool includeZeros = false)
        {
            var mesh = smr != null ? smr.sharedMesh : null;
            if (mesh == null || mesh.blendShapeCount == 0)
                return new ExportResult { FilePath = path, Problem = "The mesh has no blendshapes, so no preset was saved." };

            // A file already there is added to only when this version can read it; otherwise it is left as it is.
            if (!TryRead(path, out ValuesFile file, out string problem))
            {
                Debug.LogWarning($"[Blender] No preset was saved: {problem}");
                return new ExportResult { FilePath = path, Problem = problem };
            }
            file ??= new ValuesFile();
            file.meshName = mesh.name;

            var preset = new Preset
            {
                name = string.IsNullOrEmpty(presetName)
                    ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                    : presetName,
                source = "Unity",
                shapes = new List<ShapeEntry>()
            };

            int count = 0;
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                float w = smr.GetBlendShapeWeight(i);
                if (!includeZeros && Mathf.Approximately(w, 0f)) continue;
                preset.shapes.Add(new ShapeEntry
                {
                    name = mesh.GetBlendShapeName(i),
                    value = w
                });
                count++;
            }

            file.presets.Add(preset);
            WriteFile(path, file);

            return new ExportResult { Count = count, PresetName = preset.name, FilePath = path };
        }

        /// <summary>
        /// Import a preset's values onto the renderer.
        /// <paramref name="presetIndex"/> -1 means the last (most recent) preset.
        /// </summary>
        public static ImportResult Import(SkinnedMeshRenderer smr, string path, int presetIndex = -1)
        {
            var mesh = smr != null ? smr.sharedMesh : null;
            if (mesh == null) return default;

            if (!TryRead(path, out ValuesFile file, out string problem))
            {
                Debug.LogWarning($"[Blender] No preset was applied: {problem}");
                return new ImportResult { Problem = problem };
            }

            if (file?.presets == null || file.presets.Count == 0)
            {
                Debug.LogWarning("[Blender] Values file contains no presets.");
                return new ImportResult { Problem = $"'{Path.GetFileName(path)}' contains no presets." };
            }

            if (presetIndex < 0 || presetIndex >= file.presets.Count)
                presetIndex = file.presets.Count - 1;

            var preset = file.presets[presetIndex];

            // Build name → blendshape-index map
            var nameToIdx = new Dictionary<string, int>(mesh.blendShapeCount);
            for (int i = 0; i < mesh.blendShapeCount; i++)
                nameToIdx[mesh.GetBlendShapeName(i)] = i;

            Undo.RecordObject(smr, "Import Blendshape Values");

            int applied = 0, skipped = 0;
            foreach (var entry in preset.shapes)
            {
                if (nameToIdx.TryGetValue(entry.name, out int idx))
                {
                    smr.SetBlendShapeWeight(idx, entry.value);
                    applied++;
                }
                else
                {
                    skipped++;
                }
            }

            if (skipped > 0)
                Debug.Log($"[Blender] {skipped} shape(s) in preset '{preset.name}' not found on mesh — skipped.");

            return new ImportResult
            {
                Applied = applied,
                Skipped = skipped,
                Total = mesh.blendShapeCount,
                PresetName = preset.name ?? ""
            };
        }

        /// <summary>List the preset names inside a file (for UI display).</summary>
        public static string[] ListPresets(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return Array.Empty<string>();
            if (!TryRead(path, out ValuesFile file, out _) || file?.presets == null) return Array.Empty<string>();
            var names = new string[file.presets.Count];
            for (int i = 0; i < file.presets.Count; i++)
                names[i] = file.presets[i].name ?? $"Preset {i}";
            return names;
        }

        public static string GetLastDirectory()
            => EditorPrefs.GetString(LastDirKey, Application.dataPath);

        // ── Helpers ─────────────────────────────────────────────────────

        /// <summary>
        /// Read the shape values file at <paramref name="path"/>. True with <paramref name="file"/> null when no file is
        /// there; true with the file when this version can read it; false with <paramref name="problem"/>, in words for the
        /// user, when a file is there that this version must not read or add to (class summary). Never writes.
        /// </summary>
        static bool TryRead(string path, out ValuesFile file, out string problem)
        {
            file = null;
            problem = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return true;
            string name = Path.GetFileName(path);
            string text;
            try { text = File.ReadAllText(path); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                problem = $"'{name}' could not be read ({e.Message}). It was left as it is.";
                return false;
            }
            Header header;
            try { header = JsonUtility.FromJson<Header>(text); }
            catch (ArgumentException) { header = null; }
            if (header == null || header.format != Format)
            {
                problem = $"'{name}' is not a shape values file, or it is damaged. It was left as it is; choose another file name.";
                return false;
            }
            if (header.version > CurrentVersion)
            {
                problem = $"'{name}' was written by a newer Bavi-Geometry (version {header.version}; this version reads up to " +
                          $"{CurrentVersion}). It was left as it is. Update Bavi-Geometry.";
                return false;
            }
            try { file = JsonUtility.FromJson<ValuesFile>(text); }
            catch (ArgumentException) { file = null; }
            if (file == null)
            {
                problem = $"'{name}' is not a shape values file, or it is damaged. It was left as it is; choose another file name.";
                return false;
            }
            file.presets ??= new List<Preset>();
            return true;
        }

        static void WriteFile(string path, ValuesFile file)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonUtility.ToJson(file, true));
            EditorPrefs.SetString(LastDirKey, dir);
        }

        // ── Context-menu on SkinnedMeshRenderer ─────────────────────────

        [MenuItem(BaviMenu.ShapeValuesRoot + "Export Shape Values…")]
        static void ExportCtx(MenuCommand cmd)
        {
            var smr = cmd.context as SkinnedMeshRenderer;
            if (smr == null || smr.sharedMesh == null) return;

            string defaultName = smr.sharedMesh.name + ".bsvalues.json";
            string dir = GetLastDirectory();
            string path = EditorUtility.SaveFilePanel("Export Blendshape Values", dir, defaultName, "json");
            if (string.IsNullOrEmpty(path)) return;

            var r = Export(smr, path);
            EditorUtility.DisplayDialog("Export Shape Values",
                r.Problem ?? $"Saved preset '{r.PresetName}' with {r.Count} shape(s).\n{r.FilePath}", "OK");
        }

        [MenuItem(BaviMenu.ShapeValuesRoot + "Import Shape Values (Last Preset)…")]
        static void ImportCtx(MenuCommand cmd)
        {
            var smr = cmd.context as SkinnedMeshRenderer;
            if (smr == null || smr.sharedMesh == null) return;

            string dir = GetLastDirectory();
            string path = EditorUtility.OpenFilePanel("Import Blendshape Values", dir, "json");
            if (string.IsNullOrEmpty(path)) return;

            var r = Import(smr, path);
            EditorUtility.DisplayDialog("Import Shape Values",
                r.Problem ?? $"Preset '{r.PresetName}': applied {r.Applied}, skipped {r.Skipped}" +
                $" (mesh has {r.Total} shapes total).", "OK");
        }

        [MenuItem(BaviMenu.ShapeValuesRoot + "Reset All Shape Weights")]
        static void ResetCtx(MenuCommand cmd)
        {
            var smr = cmd.context as SkinnedMeshRenderer;
            if (smr == null || smr.sharedMesh == null) return;
            var mesh = smr.sharedMesh;

            Undo.RecordObject(smr, "Reset All Shape Weights");
            for (int i = 0; i < mesh.blendShapeCount; i++)
                smr.SetBlendShapeWeight(i, 0f);

            Debug.Log($"[Blender] Reset {mesh.blendShapeCount} blendshape weight(s) to 0.");
        }
    }
}
