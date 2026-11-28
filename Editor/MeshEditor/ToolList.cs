using BaviGeometry.MeshEditor.UI.Shortcuts;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// THE TOOLS, one list for the Scene toolbar's Tool ▾ and the Shift+right-click menu's Tool
    /// submenu (2.0.69, Docs/33: the two were hand-kept copies). Each item's key is read from the
    /// binding in force, so a rebind shows in both; a greyed item says why.
    ///
    /// | Group | Tools |
    /// |---|---|
    /// | Select and transform | Box Select, Circle Select, Move, Rotate, Scale |
    /// | Sculpt (the edited shape) | Grab, Elastic Grab, Undo Brush, Shape Smooth, Shape Erase (a blendshape only) |
    /// | Weight (the painted group) | Paint Draw, Paint Average, Paint Restore, Paint Smooth, Flood Fill, Gradient Fill, Line Fill |
    /// </summary>
    internal static class ToolList
    {
        internal static readonly (string Name, string ShortcutId, EditorTool Tool)[] All =
        {
            ("Box Select", "selection.boxSelect", EditorTool.BoxSelect),
            ("Circle Select", "selection.circleSelect", EditorTool.CircleSelect),
            ("Move", "transform.move", EditorTool.Move),
            ("Rotate", "transform.rotate", EditorTool.Rotate),
            ("Scale", "transform.scale", EditorTool.Scale),
            ("Grab", "sculpt.grab", EditorTool.SculptGrab),
            ("Elastic Grab", "sculpt.elasticGrab", EditorTool.SculptElasticGrab),
            ("Undo Brush", "sculpt.undoBrush", EditorTool.SculptErase),
            ("Shape Smooth", "sculpt.shapeSmooth", EditorTool.SculptSmooth),   // sculpt.blendSmooth until 2.0.90 (ShortcutRegistry.RenamedIds)
            ("Shape Erase", "sculpt.shapeErase", EditorTool.SculptBlendshapeErase),     // sculpt.blendErase until 2.0.90
            ("Paint Draw", "paint.draw", EditorTool.WeightPaintDraw),
            ("Paint Average", "paint.average", EditorTool.WeightPaintAverage),
            ("Paint Restore", "paint.restore", EditorTool.WeightPaintRestore),
            ("Paint Smooth", "paint.smooth", EditorTool.WeightPaintSmooth),
            ("Flood Fill", "paint.flood", EditorTool.WeightFloodFill),
            ("Gradient Fill", "paint.gradient", EditorTool.WeightGradientFill),
            ("Line Fill", "paint.line", EditorTool.WeightLineFill),
        };

        /// <summary>Why <paramref name="tool"/> cannot be chosen now, in the vocabulary's words, or null.</summary>
        internal static string Unavailable(MeshEditorSession session, EditorTool tool)
        {
            if (tool == EditorTool.SculptBlendshapeErase && session.Mode != EditingMode.ModifyBlendShape) return "edit a blendshape first";
            if (MeshEditorSceneViewHandler.IsWeightPaintTool(tool) && session.VertexGroups?.ActiveGroup == null) return "no painted group";
            return null;
        }

        /// <summary>The tool's name as the menus show it ("Paint Average"); its enum name for a tool not listed.</summary>
        internal static string NameOf(EditorTool tool)
        {
            foreach (var entry in All) if (entry.Tool == tool) return entry.Name;
            return tool.ToString();
        }

        /// <summary>The tool's name and its key, "Box Select  (B)".</summary>
        internal static string Label(int index) => All[index].Name + ShortcutRegistry.Hint(All[index].ShortcutId);

        /// <summary>Add every tool under <paramref name="prefix"/> ("" or "Tool/"), a separator before each group.</summary>
        internal static void AddTo(GenericMenu menu, MeshEditorSession session, string prefix)
        {
            for (int i = 0; i < All.Length; i++)
            {
                EditorTool tool = All[i].Tool;
                if (tool == EditorTool.SculptGrab || tool == EditorTool.WeightPaintDraw) menu.AddSeparator(prefix);
                string why = Unavailable(session, tool);
                if (why != null)
                {
                    menu.AddDisabledItem(new GUIContent(prefix + Label(i) + ": " + why));
                    continue;
                }
                menu.AddItem(new GUIContent(prefix + Label(i)), session.ActiveTool == tool, () =>
                {
                    if (!MeshEditorSession.IsActive) return;
                    MeshEditorSession.Instance.SetActiveTool(tool);
                    SceneView.RepaintAll();
                });
            }
        }
    }
}
