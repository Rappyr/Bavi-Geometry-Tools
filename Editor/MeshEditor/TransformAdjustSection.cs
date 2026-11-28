using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.TransformTools;
using BaviGeometry.MeshEditor.UI;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// THE LAST TRANSFORM'S VALUES in the Adjust Last Operation panel (<see cref="AdjustLastOverlay"/>;
    /// Docs/31, T3): Move X/Y/Z, Rotate's angle and axis, Scale X/Y/Z, a slide's factor, Even and
    /// Flipped (Docs/32), the orientation, the pivot and proportional editing, after a typed, modal
    /// (G/R/S) or gizmo transform. Changing one runs the transform again in place of its own step
    /// (<see cref="MeshEditorSession.RerunLastTransform"/>).
    ///
    /// Compact since 2.0.66 (the owner: the panel "is big, it looks aesthetically off"), 230 px wide
    /// as the Position panel, and folding to its first line:
    ///
    /// | Line | Move, Scale | Rotate | Edge or Vertex Slide |
    /// |---|---|---|---|
    /// | 1 | X Y Z | Angle, Axis | Factor |
    /// | 2 (unfolded) | Orientation, Pivot, Proportional, ⋯ | the same | Even, Flipped, Proportional, ⋯ |
    /// | 3 (Proportional on) | Falloff, Radius, Connected Only | the same | the same |
    ///
    /// The ⋯ holds "Keep adjusting with the gizmo", which changes what the next drag does, not this
    /// transform.
    /// </summary>
    internal static class TransformAdjustSection
    {
        internal const float Width = 230f;
        const string FoldPref = "BMeshEditor_AdjustPanelFolded";
        const float Gap = 3f, FoldWidth = 16f;
        static readonly string[] AxisNames = { "View", "X", "Y", "Z" };
        static readonly string[] AxisNamesFree = { "View", "X", "Y", "Z", "Gizmo" };
        static readonly string[] XYZ = { "X", "Y", "Z" };

        /// <summary>Only the values' line is shown (the fold at its right end).</summary>
        internal static bool Folded
        {
            get => EditorPrefs.GetBool(FoldPref, false);
            set => EditorPrefs.SetBool(FoldPref, value);
        }

        /// <summary>
        /// The fields show <paramref name="value"/> to five decimals (0.01 mm; a gizmo's 0.002 m read
        /// 0.0019999 and did not fit); only an axis the user changed takes its typed value, so the
        /// rounding never changes the transform.
        /// </summary>
        static Vector3 Shown(Vector3 value, System.Func<Vector3, Vector3> field)
        {
            var shown = new Vector3((float)System.Math.Round(value.x, 5), (float)System.Math.Round(value.y, 5), (float)System.Math.Round(value.z, 5));
            Vector3 typed = field(shown);
            for (int i = 0; i < 3; i++) if (typed[i] != shown[i]) value[i] = typed[i];
            return value;
        }

        static void UseProportionalOf(MeshEditorSession session, TransformCommand c)
        {
            session.Proportional.Enabled = c.Proportional;
            session.Proportional.Radius = c.Radius;
            session.SetFalloff(c.Falloff);
            session.SetConnectedOnly(c.ConnectedOnly);
        }

        /// <summary>X, Y and Z in one line, each letter draggable.</summary>
        static Vector3 Axes(Rect line, Vector3 value, float step, float snap, string tip)
        {
            float each = line.width / 3f;
            for (int i = 0; i < 3; i++)
            {
                float x = line.x + each * i;
                value[i] = DragNumberField.Draw(new Rect(x, line.y, 11f, line.height), new Rect(x + 11f, line.y, each - 11f - Gap, line.height),
                    new GUIContent(XYZ[i], tip), value[i], step, snap);
            }
            return value;
        }

        internal static void Draw(MeshEditorSession session, TransformCommand c)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(Width)))
            {
                bool folded = Folded;
                EditorGUI.BeginChangeCheck();

                // Line 1: the values, the fold at the right end.
                Rect line = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
                Rect values = new Rect(line.x, line.y, line.width - FoldWidth - Gap, line.height);
                switch (c.Op)
                {
                    case TransformCommand.Operation.Slide:
                        bool edge = c.SlideKind == SlideSetup.SlideKind.Edge;
                        float factor = DragNumberField.Draw(new Rect(values.x, values.y, 42f, values.height), new Rect(values.x + 42f, values.y, 70f, values.height),
                            new GUIContent("Factor", edge
                                ? "Blender's Edge Slide factor: 1 slides toward side A and −1 toward side B. Drag the label (0.005 per pixel; Shift for finer control, Ctrl for 0.1 steps)."
                                : "Blender's Vertex Slide factor: 0 at the start and 1 at the end of each vertex's edge. Drag the label (0.005 per pixel; Shift for finer control, Ctrl for 0.1 steps)."),
                            (float)System.Math.Round(c.Value.x, 5), DragNumberField.FactorStep, DragNumberField.FactorSnap);
                        if (factor != (float)System.Math.Round(c.Value.x, 5)) c.Value = new Vector3(factor, 0f, 0f);
                        break;
                    case TransformCommand.Operation.Move:
                        string moveTip = c.MeshSpace
                            ? "Offset in meters along the mesh's local X, Y, and Z axes (Position panel's Local). Drag a letter (0.5 mm per pixel; Shift for finer control, Ctrl for 1 mm steps)."
                            : "Offset in meters along the current orientation's X, Y, and Z axes. Drag a letter (0.5 mm per pixel; Shift for finer control, Ctrl for 1 mm steps).";
                        c.Value = Shown(c.Value, shown => Axes(values, shown, DragNumberField.DistanceStep, DragNumberField.DistanceSnap, moveTip));
                        break;
                    case TransformCommand.Operation.Rotate:
                        float angle = DragNumberField.Draw(new Rect(values.x, values.y, 40f, values.height), new Rect(values.x + 40f, values.y, 70f, values.height),
                            new GUIContent("Angle", "Rotation in degrees; positive values rotate clockwise looking along the axis (Unity convention). Drag the label (0.5° per pixel; Shift for finer control, Ctrl for 5° steps)."),
                            (float)System.Math.Round(c.Value.x, 4), DragNumberField.AngleStep, DragNumberField.AngleSnap);
                        if (angle != (float)System.Math.Round(c.Value.x, 4)) c.Value = new Vector3(angle, 0f, 0f);
                        bool free = c.RotateAxis == TransformCommand.Axis.Free;
                        Rect axisRect = new Rect(values.x + 40f + 70f + Gap * 2f, values.y, values.xMax - (values.x + 40f + 70f + Gap * 2f), values.height);
                        int axis = EditorGUI.Popup(axisRect, (int)c.RotateAxis, free ? AxisNamesFree : AxisNames, EditorStyles.miniPullDown);
                        c.RotateAxis = (TransformCommand.Axis)axis;
                        break;
                    default:
                        c.Value = Shown(c.Value, shown => Axes(values, shown, DragNumberField.FactorStep, DragNumberField.FactorSnap,
                            "Factors along the orientation's X, Y and Z. Drag a letter: 0.005 a pixel, Shift finer, Ctrl in tenths."));
                        break;
                }

                if (!folded)
                {
                    // Line 2: the transform's frame, or the slide's switches; proportional; the ⋯.
                    Rect row = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
                    float x = row.x;
                    if (c.Op == TransformCommand.Operation.Slide)
                    {
                        c.Even = GUI.Toggle(new Rect(x, row.y, 48f, row.height), c.Even,
                            new GUIContent("Even", "Every vertex slides the same distance, so the loop keeps the shape of the edge it starts from."), EditorStyles.miniButton);
                        x += 48f + Gap;
                        if (c.Even)
                        {
                            c.Flipped = GUI.Toggle(new Rect(x, row.y, 56f, row.height), c.Flipped,
                                new GUIContent("Flipped", "When Even is enabled, the loop matches the shape of the edge it slides toward instead."), EditorStyles.miniButton);
                            x += 56f + Gap;
                        }
                    }
                    else if (!c.MeshSpace)
                    {
                        c.Orientation = (TransformOrientation)EditorGUI.EnumPopup(new Rect(x, row.y, 70f, row.height),
                            new GUIContent("", "Orientation: the coordinate axes used for the transform values."), c.Orientation, EditorStyles.miniPullDown);
                        x += 70f + Gap;
                        c.Pivot = (PivotMode)EditorGUI.EnumPopup(new Rect(x, row.y, 70f, row.height),
                            new GUIContent("", "Pivot: the center point for Rotate and Scale."), c.Pivot, EditorStyles.miniPullDown);
                        x += 70f + Gap;
                    }
                    EditorGUI.BeginChangeCheck();
                    c.Proportional = GUI.Toggle(new Rect(x, row.y, 26f, row.height), c.Proportional,
                        new GUIContent(ToolbarIconTexture.Get(ToolbarIconTexture.Kind.Proportional),
                            "Proportional Editing: also moves nearby vertices around the selection, fading with the falloff curve."), EditorStyles.miniButton);

                    // Line 3: proportional's settings, while it is on.
                    if (c.Proportional)
                    {
                        Rect more = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
                        c.Falloff = (FalloffType)EditorGUI.EnumPopup(new Rect(more.x, more.y, 84f, more.height),
                            new GUIContent("", "Falloff: how the effect fades toward the outer radius."), c.Falloff, EditorStyles.miniPullDown);
                        float rx = more.x + 84f + Gap;
                        c.Radius = Mathf.Max(0.0001f, DragNumberField.Draw(new Rect(rx, more.y, 14f, more.height), new Rect(rx + 14f, more.y, 80f, more.height),
                            new GUIContent("R", "Radius in meters. Drag the letter (1 mm per pixel; Shift for finer control, Ctrl for 1 cm steps)."),
                            (float)System.Math.Round(c.Radius, 5), DragNumberField.DistanceStep * 2f, 0.01f));
                        c.ConnectedOnly = GUI.Toggle(new Rect(more.xMax - 26f, more.y, 26f, more.height), c.ConnectedOnly,
                            new GUIContent(ToolbarIconTexture.Get(ToolbarIconTexture.Kind.Connected),
                                "Connected Only: affects only vertices connected to the selection."), EditorStyles.miniButton);
                    }
                    // The proportional settings are the session's as well (the toolbar, the ring, the next
                    // drag), as Blender stores them back; the orientation and pivot stay the transform's own.
                    if (EditorGUI.EndChangeCheck()) UseProportionalOf(session, c);

                    // The ⋯: what the next gizmo drag does (a slide has no gizmo). A button, so no change is seen.
                    if (c.Op != TransformCommand.Operation.Slide && GUI.Button(new Rect(row.xMax - 22f, row.y, 22f, row.height),
                            new GUIContent("⋯", "More: Keep adjusting with the gizmo."), EditorStyles.miniButton))
                    {
                        var menu = new GenericMenu();
                        string title = c.Title.ToLowerInvariant();
                        menu.AddItem(new GUIContent("Keep adjusting with the gizmo"), MeshEditorSession.GizmoContinuesLastTransform,
                            () => MeshEditorSession.GizmoContinuesLastTransform = !MeshEditorSession.GizmoContinuesLastTransform);
                        menu.AddDisabledItem(new GUIContent($"On: dragging the gizmo again changes this {title} (one undo step)"));
                        menu.ShowAsContext();
                    }
                }

                if (EditorGUI.EndChangeCheck())
                {
                    string status = session.RerunLastTransform();
                    if (!string.IsNullOrEmpty(status)) session.ReportSelectStatus(status + ".");
                }

                // The fold, last so its click is not a change of the transform.
                if (GUI.Button(new Rect(line.xMax - FoldWidth, line.y, FoldWidth, line.height),
                        new GUIContent(folded ? "▾" : "▴", folded ? "Show additional controls: orientation, pivot, and proportional editing." : "Collapse to show only the transform values."), EditorStyles.miniLabel))
                    Folded = !folded;
            }
        }
    }
}
