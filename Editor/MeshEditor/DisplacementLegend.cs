using System.Globalization;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.Rendering;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// THE SHAPE HEATMAP'S SETTINGS (Docs/32), out of the way: behind the ▾ on the Shape Heatmap
    /// button (<see cref="DisplacementSettingsPopup"/>), with the counts and the displacement under
    /// the mouse. Nothing else on screen: the tint itself shows where the shape moves (the owner,
    /// 2026-10-15: the strip with the ramp at the bottom, 2.0.63, was clutter of little value).
    /// </summary>
    internal static class DisplacementLegend
    {
        static readonly string[] ScaleNames = { "Log", "Linear" };

        /// <summary>Millimetres for the legend: enough digits for a micro displacement to read as one.</summary>
        internal static string Mm(float metres)
        {
            if (metres <= 0f) return "0 mm";
            float mm = metres * 1000f;
            if (mm < 1e-4f) return mm.ToString("0.##E+0", CultureInfo.InvariantCulture) + " mm";
            // Three significant digits: 18.7, 0.433, 0.0200.
            int decimals = Mathf.Clamp(2 - Mathf.FloorToInt(Mathf.Log10(mm)), 0, 6);
            return mm.ToString("F" + decimals, CultureInfo.InvariantCulture) + " mm";
        }

        /// <summary>Four significant digits, so the field shows 0.02, not 0.0199973.</summary>
        static float Significant(float value)
        {
            if (value <= 0f) return value;
            int decimals = Mathf.Clamp(3 - Mathf.FloorToInt(Mathf.Log10(value)), 0, 7);
            return (float)System.Math.Round(value, decimals);
        }

        /// <summary>What the mouse is over: the vertex's displacement, or why there is none.</summary>
        internal static string UnderMouse(ShapeDisplacement field)
        {
            int hover = MeshEditorSceneViewHandler.DisplacementHoverVertex;
            if (hover < 0 || hover >= field.Count) return "no vertex at the mouse";
            return field.Values[hover] > 0f ? Mm(field.Values[hover]) : "not displaced (exactly 0)";
        }

        /// <summary>The settings and the counts (the popup's body).</summary>
        internal static void DrawSettings(MeshEditorSession session)
        {
            ShapeDisplacement field = session.Displacement;
            float top = DisplacementRamp.Top(field);
            bool log = OverlaySettings.DisplacementLog;

            EditorGUILayout.LabelField(session.DisplacementSubject, EditorStyles.boldLabel);
            if (session.DrawsGroupWeights)
                EditorGUILayout.HelpBox("Hidden while group weights are shown: they take the faces.", MessageType.None);

            EditorGUIUtility.labelWidth = 70f;
            int scale = GUILayout.Toolbar(log ? 0 : 1, ScaleNames, EditorStyles.miniButton);
            if (scale != (log ? 0 : 1)) { OverlaySettings.DisplacementLog = scale == 0; SceneView.RepaintAll(); }

            using (new EditorGUILayout.HorizontalScope())
            {
                bool auto = EditorGUILayout.ToggleLeft(new GUIContent("Top: largest", "Sets the top of the scale to the shape's largest displacement; when off, uses the value you enter (millimeters)."),
                    OverlaySettings.DisplacementTopAuto, GUILayout.Width(110f));
                if (auto != OverlaySettings.DisplacementTopAuto)
                {
                    // Off: the typed top starts where the automatic one stood.
                    if (!auto) OverlaySettings.DisplacementTop = top;
                    OverlaySettings.DisplacementTopAuto = auto;
                    SceneView.RepaintAll();
                }
                using (new EditorGUI.DisabledScope(auto))
                {
                    float shown = Significant((auto ? top : OverlaySettings.DisplacementTop) * 1000f);
                    float mm = EditorGUILayout.FloatField(shown, GUILayout.Width(70f));
                    if (!auto && !Mathf.Approximately(mm, shown))
                    {
                        OverlaySettings.DisplacementTop = Mathf.Max(mm, 1e-4f) / 1000f;
                        SceneView.RepaintAll();
                    }
                    GUILayout.Label("mm", EditorStyles.miniLabel);
                }
            }

            float opacity = EditorGUILayout.Slider(new GUIContent("Opacity", "Below 1, the material and its shading show through so you can judge stretching."),
                OverlaySettings.DisplacementOpacity, 0.05f, 1f);
            if (!Mathf.Approximately(opacity, OverlaySettings.DisplacementOpacity)) { OverlaySettings.DisplacementOpacity = opacity; SceneView.RepaintAll(); }

            EditorGUILayout.Space(2f);
            EditorGUILayout.LabelField($"Displaced: {field.Displaced:N0} of {field.Count:N0} vertices", EditorStyles.miniLabel);
            EditorGUILayout.LabelField(field.Micro > 0 ? $"  {field.Micro:N0} of them by less than 0.01 mm" : "  none by less than 0.01 mm", EditorStyles.miniLabel);
            EditorGUILayout.LabelField($"Largest: {Mm(field.Largest)}", EditorStyles.miniLabel);
            EditorGUILayout.LabelField($"Under the mouse: {UnderMouse(field)}", EditorStyles.miniLabel);
        }
    }
}
