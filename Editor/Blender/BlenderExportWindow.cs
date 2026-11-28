using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using BaviGeometry.Common;

namespace BaviGeometry.Blender
{
    /// <summary>
    /// Exports the skinned meshes under a root GameObject (e.g. a whole outfit)
    /// into a JSON manifest + sibling .bin for the companion Blender addon. One-way
    /// only — data authored in Unity (shapes / weights) is reconstructed and
    /// transferred onto a chosen mesh inside Blender; nothing is read back.
    /// </summary>
    public class BlenderExportWindow : EditorWindow
    {
        const string LastDirKey = "BMeshEditor_BlenderExportDir";

        GameObject _root;
        List<TargetInfo> _targets = new List<TargetInfo>();
        Vector2 _scroll;
        // When on, only standalone mesh assets (.mesh/.asset) are listed; meshes
        // that live inside an imported model file (FBX/blend/obj/dae) are skipped —
        // we want the isolated meshes we generated/edited, not the originals.
        bool _onlyStandalone = true;
        int _hiddenCount;

        bool _includeBlendShapes = true;
        bool _includeWeights = true;
        bool _includeNormals = true;
        bool _includeExtraUVs = true;
        bool _includeColors = true;
        bool _includeMaterials = true;
        bool _includeVertexGroups = true;
        bool _weld = true;
        float _weldEpsilon = 0.000001f;

        // ── Shape Values section ──
        SkinnedMeshRenderer _valuesSMR;
        bool _includeZeroValues;
        string _presetName = "";
        bool _valuesExpanded = true;

        [MenuItem(BaviMenu.ExportToBlender, priority = BaviMenu.ExportToBlenderPriority)]
        public static void ShowWindow()
        {
            var window = GetWindow<BlenderExportWindow>("Export to Blender");
            window.minSize = new Vector2(380, 420);
        }

        /// <summary>The "?" in the title bar (2.0.103): the export's guide (<see cref="ToolGuides"/>).</summary>
        void ShowButton(Rect r) => HelpCard.TitleBarButton(r, ToolGuides.ExportToBlender);

        void OnGUI()
        {
            EditorGUILayout.Space(4);
            string next = _root == null
                ? "Pick Root (avatar or outfit), tick meshes to export, and click Export JSON…."
                : "Tick meshes and channels to include, click Export JSON…, then import in Blender (4.2+).";
            HelpCard.FirstOpen(ToolGuides.ExportToBlender, next);
            EditorGUILayout.Space(4);

            // ── Root ──
            EditorGUI.BeginChangeCheck();
            _root = (GameObject)EditorGUILayout.ObjectField("Root", _root, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
                Rediscover();

            EditorGUI.BeginChangeCheck();
            _onlyStandalone = EditorGUILayout.ToggleLeft(
                "Only standalone mesh assets (skip meshes inside FBX files)", _onlyStandalone);
            if (EditorGUI.EndChangeCheck())
                Rediscover();

            using (new EditorGUI.DisabledScope(_root == null))
            {
                if (GUILayout.Button("Refresh Mesh List"))
                    Rediscover();
            }

            // ── Discovered meshes ──
            EditorGUILayout.Space(6);
            EditorGUILayout.BeginHorizontal();
            string hidden = _hiddenCount > 0 ? $"  ({_hiddenCount} FBX hidden)" : "";
            EditorGUILayout.LabelField($"Meshes ({SelectedCount()}/{_targets.Count}){hidden}", EditorStyles.boldLabel);
            if (_targets.Count > 0)
            {
                if (GUILayout.Button("All", EditorStyles.miniButtonLeft, GUILayout.Width(40)))
                    SetAll(true);
                if (GUILayout.Button("None", EditorStyles.miniButtonRight, GUILayout.Width(44)))
                    SetAll(false);
            }
            EditorGUILayout.EndHorizontal();

            if (_root == null)
            {
                EditorGUILayout.HelpBox("Assign a root GameObject (e.g. an avatar/outfit root).", MessageType.Info);
            }
            else if (_targets.Count == 0)
            {
                string msg = _onlyStandalone && _hiddenCount > 0
                    ? $"All {_hiddenCount} mesh(es) under the root are inside model files (FBX and others) and were filtered out. Turn off the filter to include them."
                    : "No SkinnedMeshRenderers with a valid mesh found under the root.";
                EditorGUILayout.HelpBox(msg, MessageType.Warning);
            }
            else
            {
                _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.MaxHeight(180));
                foreach (var t in _targets)
                {
                    EditorGUILayout.BeginHorizontal();
                    t.IsEnabled = EditorGUILayout.ToggleLeft(t.Name, t.IsEnabled);
                    GUILayout.FlexibleSpace();
                    EditorGUILayout.LabelField($"{t.VertexCount:N0} verts  {t.BlendShapeCount} shapes", EditorStyles.miniLabel, GUILayout.Width(90));
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.EndScrollView();
            }

            // ── Channels ──
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Channels", EditorStyles.boldLabel);
            _includeBlendShapes = EditorGUILayout.ToggleLeft("Blendshapes (→ shape keys)", _includeBlendShapes);
            _includeWeights = EditorGUILayout.ToggleLeft("Bone weights (→ vertex groups)", _includeWeights);
            _includeNormals = EditorGUILayout.ToggleLeft("Normals (smooth shading)", _includeNormals);
            _includeExtraUVs = EditorGUILayout.ToggleLeft(new GUIContent("Extra UV channels (UV1–UV7)",
                "Include any populated UV channels beyond UV0 on the reconstructed Blender mesh."), _includeExtraUVs);
            _includeColors = EditorGUILayout.ToggleLeft(new GUIContent("Vertex colors (→ Color attribute)",
                "Include per-vertex colors on the reconstructed Blender mesh (import only — not transferred)."), _includeColors);
            _includeMaterials = EditorGUILayout.ToggleLeft(new GUIContent("Materials (submesh → material slots)",
                "Include submesh boundaries as per-face material indices + slot names so multi-material meshes reconstruct correctly."), _includeMaterials);
            _includeVertexGroups = EditorGUILayout.ToggleLeft(new GUIContent("Vertex groups (mask/custom → groups)",
                "Import painted mask and custom vertex groups from the mesh's sidecar as Blender vertex groups (import only)."), _includeVertexGroups);

            // ── Weld ──
            EditorGUILayout.Space(4);
            _weld = EditorGUILayout.ToggleLeft(new GUIContent("Weld vertices (match Blender count)",
                "Merge coincident vertices so the count matches a native Blender mesh. UVs and normals are preserved (stored per face-corner)."), _weld);
            if (_weld)
            {
                EditorGUI.indentLevel++;
                _weldEpsilon = EditorGUILayout.FloatField(new GUIContent("Weld distance",
                    "Max distance to merge vertices. Keep very low so only coincident (split-seam) vertices merge; raising it risks merging distinct vertices."), _weldEpsilon);
                if (_weldEpsilon < 0f) _weldEpsilon = 0f;
                EditorGUI.indentLevel--;
            }

            // ── Export ──
            EditorGUILayout.Space(8);
            using (new EditorGUI.DisabledScope(SelectedCount() == 0))
            {
                if (GUILayout.Button("Export JSON…", GUILayout.Height(28)))
                    Export();
            }

            // ── Shape Values ──
            EditorGUILayout.Space(10);
            _valuesExpanded = EditorGUILayout.BeginFoldoutHeaderGroup(_valuesExpanded, "Shape Values (presets)");
            if (_valuesExpanded)
            {
                EditorGUILayout.HelpBox(
                    "Export / import blendshape slider values (0–100) as a lightweight JSON preset file. Use " +
                    "the same file in the companion Blender add-on to apply or cycle through saved poses.",
                    MessageType.None);

                _valuesSMR = (SkinnedMeshRenderer)EditorGUILayout.ObjectField(
                    "Skinned mesh", _valuesSMR, typeof(SkinnedMeshRenderer), true);

                _presetName = EditorGUILayout.TextField("Preset name", _presetName);
                _includeZeroValues = EditorGUILayout.ToggleLeft("Include zero values", _includeZeroValues);

                bool hasSMR = _valuesSMR != null && _valuesSMR.sharedMesh != null
                              && _valuesSMR.sharedMesh.blendShapeCount > 0;
                EditorGUILayout.BeginHorizontal();
                using (new EditorGUI.DisabledScope(!hasSMR))
                {
                    if (GUILayout.Button("Export Values…"))
                        ExportValues();
                    if (GUILayout.Button("Import Values…"))
                        ImportValues();
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        void Rediscover()
        {
            _hiddenCount = 0;
            var all = _root != null
                ? TargetDiscovery.DiscoverTargets(_root)
                : new List<TargetInfo>();

            if (_onlyStandalone)
            {
                int before = all.Count;
                all.RemoveAll(t => t.Mesh == null || IsModelContained(t.Mesh));
                _hiddenCount = before - all.Count;
            }
            _targets = all;
        }

        /// <summary>True when the mesh is a sub-asset of an imported model file
        /// (FBX/blend/obj/dae) rather than a standalone .mesh/.asset we authored.</summary>
        static bool IsModelContained(Mesh mesh)
        {
            string path = AssetDatabase.GetAssetPath(mesh);
            if (string.IsNullOrEmpty(path)) return false; // in-scene / generated → keep
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            return ext == ".fbx" || ext == ".blend" || ext == ".obj" || ext == ".dae";
        }

        int SelectedCount()
        {
            int n = 0;
            foreach (var t in _targets) if (t.IsEnabled) n++;
            return n;
        }

        void SetAll(bool value)
        {
            foreach (var t in _targets) t.IsEnabled = value;
        }

        void Export()
        {
            var renderers = new List<SkinnedMeshRenderer>();
            foreach (var t in _targets)
                if (t.IsEnabled && t.Renderer != null) renderers.Add(t.Renderer);
            if (renderers.Count == 0) return;

            string defaultName = (_root != null ? _root.name : "export") + ".bavimesh.json";
            string dir = EditorPrefs.GetString(LastDirKey, Application.dataPath);
            string path = EditorUtility.SaveFilePanel("Export to Blender (JSON)", dir, defaultName, "json");
            if (string.IsNullOrEmpty(path)) return;

            EditorPrefs.SetString(LastDirKey, System.IO.Path.GetDirectoryName(path));

            var opt = new BlenderMeshExporter.ExportOptions
            {
                IncludeBlendShapes = _includeBlendShapes,
                IncludeWeights = _includeWeights,
                IncludeNormals = _includeNormals,
                IncludeExtraUVs = _includeExtraUVs,
                IncludeColors = _includeColors,
                IncludeMaterials = _includeMaterials,
                IncludeVertexGroups = _includeVertexGroups,
                Weld = _weld,
                WeldEpsilon = _weldEpsilon,
            };

            int count = BlenderMeshExporter.Write(renderers, opt, path, _root);
            if (count > 0)
                EditorUtility.DisplayDialog("Export to Blender",
                    $"Exported {count} mesh(es) to:\n{path}\n(+ sibling .bin — keep both files together)", "OK");
        }

        void ExportValues()
        {
            string defaultName = (_valuesSMR.sharedMesh != null ? _valuesSMR.sharedMesh.name : "values") + ".bsvalues.json";
            string dir = BlendShapeValuesIO.GetLastDirectory();
            string path = EditorUtility.SaveFilePanel("Export Blendshape Values", dir, defaultName, "json");
            if (string.IsNullOrEmpty(path)) return;

            var r = BlendShapeValuesIO.Export(_valuesSMR, path, _presetName, _includeZeroValues);
            EditorUtility.DisplayDialog("Export Shape Values",
                r.Problem ?? $"Saved preset '{r.PresetName}' with {r.Count} shape(s).\n{r.FilePath}", "OK");
        }

        void ImportValues()
        {
            string dir = BlendShapeValuesIO.GetLastDirectory();
            string path = EditorUtility.OpenFilePanel("Import Blendshape Values", dir, "json");
            if (string.IsNullOrEmpty(path)) return;

            var r = BlendShapeValuesIO.Import(_valuesSMR, path);
            EditorUtility.DisplayDialog("Import Shape Values",
                r.Problem ?? $"Preset '{r.PresetName}': applied {r.Applied}, skipped {r.Skipped}" +
                $" (mesh has {r.Total} shapes total).", "OK");
        }
    }
}
