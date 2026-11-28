using System;
using System.Globalization;
using UnityEditor;
using BaviGeometry.MeshEditor.SculptTools;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The weight brushes' two rates. Since 2.0.36 the Scene toolbar shows the active brush's rate
    /// while that brush is chosen ("Paint Speed: Normal ▾"; the owner uses them often), and the
    /// Shift+right-click menu has both under Weight Paint. Before, they sat in a "Settings" dropdown,
    /// and before that in a slider in the Scene view's status lane.
    ///
    /// | Item | Brushes that read it | Session field |
    /// |---|---|---|
    /// | Paint Speed | Draw, Restore, Average (how fast a weight approaches its target) | <see cref="MeshEditorSession.WeightPaintBrushSpeed"/> |
    /// | Smooth Rate | Paint Smooth (how fast the weights converge) | <see cref="MeshEditorSession.WeightPaintSmoothSpeed"/> |
    ///
    /// The Shift+right-click menu's Weight Paint also has the paint mode (Replace, Add, Subtract), the
    /// toolbar's Paint ▾ for Draw and the fills (2.0.69: it was the one brush setting with no menu entry).
    ///
    /// A value set some other way (a script) shows as its own checked, disabled "Current" item.
    /// </summary>
    internal static class PaintRateMenu
    {
        static readonly (string Label, float Value)[] PaintSpeeds = { ("Slow", 10f), ("Normal", 20f), ("Fast", 40f), ("Very fast", 60f) };
        static readonly (string Label, float Value)[] SmoothRates = { ("Gentle", 0.03f), ("Normal", 0.06f), ("Strong", 0.12f) };

        /// <summary>Add the paint mode and both rates under <paramref name="prefix"/> (empty, or a submenu path ending in "/").</summary>
        internal static void AddItems(GenericMenu menu, string prefix, MeshEditorSession session)
        {
            WeightBlendMode current = WeightBlendModeElement.NormalizeSupportedMode(session.SculptBrush.PaintBlendMode);
            foreach (WeightBlendMode mode in WeightBlendModeElement.SupportedModes)
            {
                WeightBlendMode captured = mode;
                menu.AddItem(new GUIContent(prefix + "Paint Mode (Draw, Fills)/" + WeightBlendModeElement.GetLabel(mode)), current == mode, () =>
                {
                    session.SculptBrush.PaintBlendMode = captured;
                    SceneView.RepaintAll();
                });
            }
            Add(menu, prefix + "Paint Speed (Draw, Restore, Average)/", PaintSpeeds, session.WeightPaintBrushSpeed, "F0",
                v => session.WeightPaintBrushSpeed = v);
            Add(menu, prefix + "Smooth Rate (Paint Smooth)/", SmoothRates, session.WeightPaintSmoothSpeed, "F2",
                v => session.WeightPaintSmoothSpeed = v);
        }

        /// <summary>
        /// The rate the active brush reads, for the Scene toolbar (2.0.36): its name, its step's name
        /// ("Paint Speed", "Normal"), and the menu of its steps. Null when the tool reads neither.
        /// </summary>
        internal static (string Name, string Step, string Tooltip)? ForTool(MeshEditorSession session, EditorTool tool)
        {
            if (MeshEditorSceneViewHandler.UsesBrushRate(tool))
                return ("Paint Speed", StepName(PaintSpeeds, session.WeightPaintBrushSpeed, "F0"),
                    "How fast Draw, Restore and Average move a weight toward its target.");
            if (MeshEditorSceneViewHandler.UsesSmoothRate(tool))
                return ("Smooth Rate", StepName(SmoothRates, session.WeightPaintSmoothSpeed, "F2"),
                    "How fast Smooth and Smooth All make the weights converge.");
            return null;
        }

        /// <summary>The menu of the active brush's rate (the toolbar's dropdown); nothing for a tool that reads neither.</summary>
        internal static void AddForTool(GenericMenu menu, MeshEditorSession session, EditorTool tool)
        {
            if (MeshEditorSceneViewHandler.UsesBrushRate(tool))
                Add(menu, "", PaintSpeeds, session.WeightPaintBrushSpeed, "F0", v => session.WeightPaintBrushSpeed = v);
            else if (MeshEditorSceneViewHandler.UsesSmoothRate(tool))
                Add(menu, "", SmoothRates, session.WeightPaintSmoothSpeed, "F2", v => session.WeightPaintSmoothSpeed = v);
        }

        /// <summary>
        /// The active brush's rate one step on, wrapping round (the bindable key "Cycle Paint Speed or Smooth
        /// Rate", 2.0.90; the same steps as the menu). Returns the line for the status bar, or null when the
        /// tool reads neither rate. A value set some other way goes to the first step.
        /// </summary>
        internal static string CycleForTool(MeshEditorSession session, EditorTool tool)
        {
            if (MeshEditorSceneViewHandler.UsesBrushRate(tool))
            {
                session.WeightPaintBrushSpeed = Next(PaintSpeeds, session.WeightPaintBrushSpeed, out string label);
                return "Paint Speed: " + label;
            }
            if (MeshEditorSceneViewHandler.UsesSmoothRate(tool))
            {
                session.WeightPaintSmoothSpeed = Next(SmoothRates, session.WeightPaintSmoothSpeed, out string label);
                return "Smooth Rate: " + label;
            }
            return null;
        }

        static float Next((string Label, float Value)[] steps, float current, out string label)
        {
            int at = -1;
            for (int i = 0; i < steps.Length; i++) if (Mathf.Approximately(current, steps[i].Value)) at = i;
            var next = steps[(at + 1) % steps.Length];
            label = next.Label;
            return next.Value;
        }

        static string StepName((string Label, float Value)[] steps, float current, string format)
        {
            foreach (var (label, value) in steps) if (Mathf.Approximately(current, value)) return label;
            return current.ToString(format, CultureInfo.InvariantCulture);
        }

        static void Add(GenericMenu menu, string path, (string Label, float Value)[] steps, float current, string format, Action<float> set)
        {
            bool matched = false;
            foreach (var (label, value) in steps)
            {
                bool on = Mathf.Approximately(current, value);
                matched |= on;
                float captured = value;
                menu.AddItem(new GUIContent($"{path}{label} ({value.ToString(format, CultureInfo.InvariantCulture)})"), on, () =>
                {
                    set(captured);
                    SceneView.RepaintAll();
                });
            }
            if (!matched)
                menu.AddDisabledItem(new GUIContent($"{path}Current ({current.ToString(format, CultureInfo.InvariantCulture)})"), true);
        }
    }
}
