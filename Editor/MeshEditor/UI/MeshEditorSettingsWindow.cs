using BaviGeometry.Common;
using BaviGeometry.Shapes;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;
using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// Settings popup of the Mesh Editor window.
    /// </summary>
    public class MeshEditorSettingsWindow : EditorWindow
    {
        MeshEditorWindow _parent;
        Vector2 _scroll;
        const string LRFoldoutPrefKey = "BMeshEditor_LRDetectionFoldout";

        public static void Open(MeshEditorWindow parent)
        {
            var win = GetWindow<MeshEditorSettingsWindow>(true, "Mesh Editor Settings", true);
            win._parent = parent;
            win.minSize = new Vector2(340, 260);
            win.maxSize = new Vector2(560, 900);
            win.ShowUtility();
        }

        const string SaveFolderTip =
            "Where new meshes are saved. Default creates Bavi-Generated/<Model>/<Mesh> " +
            "beside the model; custom folders use the same layout. " +
            "Existing meshes keep their saved paths.\n\nMove Bavi-Generated " +
            "out before deleting the avatar folder. Stored per project.";

        void OnGUI()
        {
            if (_parent == null) { Close(); return; }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.LabelField("Settings", EditorStyles.boldLabel);
            EditorGUILayout.Space(4);

            // ─── Save Folder ───
            // One setting per project (Docs/36), shared with every transfer. It places new meshes only:
            // a mesh already saved keeps saving with its history.
            EditorGUILayout.LabelField(new GUIContent("Save Folder (this project)", SaveFolderTip), EditorStyles.miniLabel);
            string folder = MeshOutputFolder.Folder;
            string displayFolder = string.IsNullOrEmpty(folder) ? "Bavi-Generated beside the model" : folder;
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(displayFolder, EditorStyles.wordWrappedLabel);
            if (GUILayout.Button("Browse", GUILayout.Width(60)))
            {
                string chosen = EditorUtility.OpenFolderPanel("Choose Output Folder", string.IsNullOrEmpty(folder) ? "Assets" : folder, "");
                if (!string.IsNullOrEmpty(chosen))
                {
                    if (MeshOutputFolder.Set(chosen, out string problem))
                        _parent.SendEvent(EditorGUIUtility.CommandEvent("BMeshSettingsChanged"));
                    else
                        EditorUtility.DisplayDialog("Save Folder", "That folder cannot hold mesh versions: " + problem + ".", "OK");
                }
            }
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(folder)))
                if (GUILayout.Button(new GUIContent("Beside Model", "New meshes go to <model folder>/Bavi-Generated/<Model>/ (the default)."), GUILayout.Width(96)))
                {
                    MeshOutputFolder.Set("", out _);
                    _parent.SendEvent(EditorGUIUtility.CommandEvent("BMeshSettingsChanged"));
                }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(8);

            // ─── Slider Snapping ───
            EditorGUI.BeginChangeCheck();
            bool snapping = EditorGUILayout.Toggle("Slider snapping", EditorPrefs.GetBool("BMeshEditor_SliderSnapping", true));
            if (EditorGUI.EndChangeCheck())
            {
                EditorPrefs.SetBool("BMeshEditor_SliderSnapping", snapping);
                _parent.SendEvent(EditorGUIUtility.CommandEvent("BMeshSettingsChanged"));
            }

            if (snapping)
            {
                EditorGUI.indentLevel++;
                EditorGUI.BeginChangeCheck();
                float threshold = EditorGUILayout.Slider("Snap distance", EditorPrefs.GetFloat("BMeshEditor_SnapThreshold", 4f), 1f, 10f);
                if (EditorGUI.EndChangeCheck())
                {
                    EditorPrefs.SetFloat("BMeshEditor_SnapThreshold", threshold);
                    _parent.SendEvent(EditorGUIUtility.CommandEvent("BMeshSettingsChanged"));
                }
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space(4);

            // ─── Overwrite Check ───
            EditorGUI.BeginChangeCheck();
            bool overwrite = EditorGUILayout.Toggle("Warn on overwrite", EditorPrefs.GetBool("BMeshEditor_OverwriteCheck", true));
            if (EditorGUI.EndChangeCheck())
            {
                EditorPrefs.SetBool("BMeshEditor_OverwriteCheck", overwrite);
                _parent.SendEvent(EditorGUIUtility.CommandEvent("BMeshSettingsChanged"));
            }

            EditorGUILayout.Space(4);

            // ─── Default Mixer Weight ───
            EditorGUI.BeginChangeCheck();
            float defWeight = EditorPrefs.GetFloat("BMeshEditor_DefaultWeight", 100f);
            int defIdx = defWeight < 1f ? 0 : 1;
            defIdx = EditorGUILayout.Popup("Default weight", defIdx, new[] { "0", "100" });
            if (EditorGUI.EndChangeCheck())
            {
                EditorPrefs.SetFloat("BMeshEditor_DefaultWeight", defIdx == 0 ? 0f : 100f);
                _parent.SendEvent(EditorGUIUtility.CommandEvent("BMeshSettingsChanged"));
            }

            EditorGUILayout.Space(4);

            // ─── New shapes after exit ───
            EditorGUI.BeginChangeCheck();
            bool showNew = EditorGUILayout.Toggle(new GUIContent("Show new shapes on exit",
                "Sets shapes created this session to 100 on their renderer on exit so new " +
                "shapes appear right away. Existing shapes keep their previous values."),
                MeshEditorSession.NewShapesVisibleOnExit);
            if (EditorGUI.EndChangeCheck())
            {
                MeshEditorSession.NewShapesVisibleOnExit = showNew;
                _parent.SendEvent(EditorGUIUtility.CommandEvent("BMeshSettingsChanged"));
            }

            EditorGUILayout.Space(4);

            // ─── Undo memory (2.0.77) ───
            EditorGUI.BeginChangeCheck();
            int limit = EditorGUILayout.IntSlider(new GUIContent("Undo memory limit (GB)",
                "Maximum total memory for Mesh Editor undo steps. Once exceeded, the oldest " +
                "steps are dropped first. Each step stores only changed data (~2 MB per " +
                "outfit brush stroke), and history clears when changes are saved or discarded."),
                MeshEditorSession.UndoMemoryLimitGB, MeshEditorSession.MinUndoMemoryLimitGB, MeshEditorSession.MaxUndoMemoryLimitGB);
            if (EditorGUI.EndChangeCheck())
            {
                MeshEditorSession.UndoMemoryLimitGB = limit;
                _parent.SendEvent(EditorGUIUtility.CommandEvent("BMeshSettingsChanged"));
            }

            EditorGUILayout.Space(4);

            // ─── Add missing bone groups (2026-11-25, the owner's request; MissingBoneGroups) ───
            EditorGUI.BeginChangeCheck();
            bool addMissing = EditorGUILayout.Toggle(new GUIContent("Add missing bone groups",
                "Every weight tool adds the painted bone's group, and with Symmetry X its partner's, to a mesh that lacks it, if " +
                "the mesh's skin lists the bone. Other meshes follow only with groups synced by name. Groups left empty are taken back."),
                MissingBoneGroups.Enabled);
            if (EditorGUI.EndChangeCheck())
            {
                MissingBoneGroups.Choose(addMissing);
                _parent.SendEvent(EditorGUIUtility.CommandEvent("BMeshSettingsChanged"));
            }

            EditorGUILayout.Space(8);

            // ─── Bone L/R detection: one rule set for every mesh ───
            bool open = EditorPrefs.GetBool(LRFoldoutPrefKey, false);
            bool nowOpen = EditorGUILayout.Foldout(open, new GUIContent("Bone L/R Detection",
                "How left and right bone groups are paired for paint symmetry and mirrored copies."), true);
            if (nowOpen != open) EditorPrefs.SetBool(LRFoldoutPrefKey, nowOpen);
            if (nowOpen)
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                BoneSideDetectionGUI.Draw();
                EditorGUILayout.EndVertical();
            }
            EditorGUILayout.EndScrollView();
        }
    }
}
