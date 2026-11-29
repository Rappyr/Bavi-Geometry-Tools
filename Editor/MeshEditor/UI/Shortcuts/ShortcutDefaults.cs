using BaviGeometry.Common;
using System;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.Rendering;

namespace BaviGeometry.MeshEditor.UI.Shortcuts
{
    /// <summary>
    /// Factory seed for the <see cref="ShortcutRegistry"/>: every Mesh Editor shortcut, the commands a key
    /// runs and (2.0.90) the fixed controls, which are only listed. Adding a command is one <c>Add(...)</c>;
    /// the rebind window, the menus' hints and the help panel take it from here.
    ///
    /// Display names are the menu's labels. A command with no default key is still listed and can be bound
    /// (2.0.90: everything added since 2.0.49 had no key at all). Only Vertex Slide got a default: Blender's
    /// Shift+V. No default uses Alt: on Windows Alt and a letter open Unity's main menu (2.0.49).
    ///
    /// Each handler takes (session, sceneView, evt); the registry has already used the event. A command
    /// that cannot run now says why (<c>unavailable</c>), in the words its greyed menu item uses.
    /// </summary>
    internal static class ShortcutDefaults
    {
        // The reasons, shared with the menu's greyed items.
        internal const string NotInFaceMode = "vertex or edge select mode";
        internal const string NotInEdgeMode = "vertex or face select mode";
        internal const string VertexModeOnly = "vertex select mode";
        internal const string NothingSelected = "nothing is selected";
        internal const string NoAxisOn = "switch an axis on";

        static string EdgesOnly(MeshEditorSession s) => s.SelectMode == ElementMode.Face ? NotInFaceMode : null;
        static string Selected(MeshEditorSession s) => s.Selection.HasSelection ? null : NothingSelected;
        static string AnyAxis(MeshEditorSession s) => s.SymmetryXEnabled || s.SymmetryYEnabled || s.SymmetryZEnabled ? null : NoAxisOn;
        static string Tool(MeshEditorSession s, EditorTool tool) => ToolList.Unavailable(s, tool);

        static string NeedsStrength(MeshEditorSession s)
            => MeshEditorSceneViewHandler.SupportsBrushStrengthAdjust(s.ActiveTool) ? null : "pick a brush first";

        static string NeedsRadius(MeshEditorSession s)
            => MeshEditorSceneViewHandler.SupportsBrushRadiusAdjust(s.ActiveTool) ? null
             : MeshEditorSceneViewHandler.IsSculptTool(s.ActiveTool) ? "this tool has no brush radius" : "pick a brush first";

        public static void Register()
        {
            // ── Selection ────────────────────────────────────────────────
            Add("selection.boxSelect",   "Box Select",      ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.B),
                (s, sv, e) => s.SetActiveTool(EditorTool.BoxSelect),
                desc: "Switch to the Box Select tool.");

            Add("selection.circleSelect", "Circle Select",  ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.C),
                (s, sv, e) => s.SetActiveTool(EditorTool.CircleSelect),
                desc: "Switch to the Circle Select tool.");

            Add("selection.toggleAll",   "Select All or None", ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.A),
                (s, sv, e) =>
                {
                    if (s.Selection.HasSelection) s.Selection.ClearSelection();
                    else s.Selection.SelectAll();
                    s.Proportional.MarkDirty();
                },
                desc: "Select everything, or nothing when something is selected.");

            Add("selection.selectAll",   "Select All",      ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.A, EventModifiers.Control),
                (s, sv, e) => { s.Selection.SelectAll(); s.Proportional.MarkDirty(); },
                desc: "Select everything; never deselects.");

            Add("selection.deselectAll", "Deselect All",    ShortcutCategory.Selection,
                KeyCombo.None,
                (s, sv, e) => { s.Selection.ClearSelection(); s.Proportional.MarkDirty(); },
                desc: "Clear the selection. No default key: Blender's Alt+A opens Unity's menu.");

            Add("selection.invert",      "Invert Selection", ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.I, EventModifiers.Control),
                (s, sv, e) => s.InvertSelectionInMode(),
                desc: "Invert the selection: vertices, edges or faces, by the select mode.");

            Add("selection.grow",        "Select More",     ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.KeypadPlus, EventModifiers.Control),
                (s, sv, e) => { s.Selection.GrowSelection(); s.Proportional.MarkDirty(); },
                desc: "Add the ring of vertices around the selection.");

            Add("selection.shrink",      "Select Less",     ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.KeypadMinus, EventModifiers.Control),
                (s, sv, e) => { s.Selection.ShrinkSelection(); s.Proportional.MarkDirty(); },
                desc: "Drop the outer ring of the selection.");

            // The select mode (Docs/23): what a click, a box and a circle select. 1, 2 and 3 alone
            // are sculpt tools here, so the modes take Shift.
            Add("selection.modeVertex",  "Select Mode: Vertex", ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.Alpha1, EventModifiers.Shift),
                (s, sv, e) => s.SelectMode = ElementMode.Vertex,
                desc: "Select vertices.");
            Add("selection.modeEdge",    "Select Mode: Edge", ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.Alpha2, EventModifiers.Shift),
                (s, sv, e) => s.SelectMode = ElementMode.Edge,
                desc: "Select edges. Double-click an open edge to select its whole rim.");
            Add("selection.modeFace",    "Select Mode: Face", ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.Alpha3, EventModifiers.Shift),
                (s, sv, e) => s.SelectMode = ElementMode.Face,
                desc: "Select faces: polygons where a mesh's polygons are known, otherwise triangles.");

            Add("selection.selectLinked", "Select Linked",  ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.L, EventModifiers.Control),
                (s, sv, e) => s.RunSelectCommand(SelectCommands.SelectLinked),
                desc: "Select everything joined to the selection (Blender's Ctrl+L). Its Delimit is in the Adjust Last Selection panel.");
            Add("selection.pickLinked",  "Pick Linked",     ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.L),
                (s, sv, e) =>
                {
                    if (sv == null || sv.camera == null) return;
                    int picked = MeshRaycast.PickVertex(e.mousePosition, s.EditData, sv.camera,
                        xRay: s.XRayMode, useDisplay: s.UseDisplayPositions);
                    if (picked < 0) { s.ReportSelectStatus("Pick Linked: nothing under the cursor."); return; }
                    SelectCommands.PickLinked.Vertex = picked;
                    SelectCommands.PickLinked.Triangle = MeshEditorSceneViewHandler.PickTriangle(s, e.mousePosition);
                    s.RunSelectCommand(SelectCommands.PickLinked);
                },
                desc: "Select what is joined to the element under the cursor. Its Delimit (Seam, Sharp, Material) is in the Adjust Last Selection panel.");
            Add("selection.shortestPath", "Shortest Path",  ShortcutCategory.Selection,
                KeyCombo.None,
                (s, sv, e) => s.RunSelectCommand(SelectCommands.ShortestPath),
                desc: "The path between exactly two selected elements (Select Linked ▸ Shortest Path). Ctrl+click draws a path to the clicked element.");
            Add("selection.linkedFlatFaces", "Linked Flat Faces", ShortcutCategory.Selection,
                KeyCombo.None,
                (s, sv, e) => s.RunSelectCommand(SelectCommands.LinkedFlatFaces),
                desc: "Grow across edges flatter than the Sharpness (Select Linked ▸ Linked Flat Faces).");
            Add("selection.mirror",      "Select Mirror",   ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.M, EventModifiers.Control | EventModifiers.Shift),
                (s, sv, e) => s.RunSelectCommand(SelectCommands.SelectMirror),
                desc: "Mirror the selection across an axis (Blender's Shift+Ctrl+M); the axis and Extend are in the Adjust Last Selection panel.");
            Add("selection.sharpEdges",  "Select Sharp Edges", ShortcutCategory.Selection,
                KeyCombo.None,
                (s, sv, e) => s.RunSelectCommand(SelectCommands.SelectSharpEdges),
                unavailable: EdgesOnly,
                desc: "Edges whose faces meet at more than the angle (Select Options).");
            Add("selection.seams",       "Select Seams (UV Borders)", ShortcutCategory.Selection,
                KeyCombo.None,
                (s, sv, e) => s.RunSelectCommand(SelectCommands.SelectSeams),
                unavailable: EdgesOnly,
                desc: "Every edge on a UV0 island border (Select Options).");
            Add("selection.hardEdges",   "Select Hard Edges (Split Normals)", ShortcutCategory.Selection,
                KeyCombo.None,
                (s, sv, e) => s.RunSelectCommand(SelectCommands.SelectHardEdges),
                unavailable: EdgesOnly,
                desc: "Every edge where the normals are split (Select Options).");
            Add("selection.nonManifold", "Non Manifold",    ShortcutCategory.Selection,
                KeyCombo.None,
                (s, sv, e) => s.RunSelectCommand(SelectCommands.SelectNonManifold),
                unavailable: EdgesOnly,
                desc: "Borders, fins, flipped edges and unused vertices (Select All by Trait). Blender's key uses Alt, which opens Unity's menu.");
            Add("selection.looseGeometry", "Loose Geometry", ShortcutCategory.Selection,
                KeyCombo.None,
                (s, sv, e) => s.RunSelectCommand(SelectCommands.LooseGeometry),
                unavailable: s => s.SelectMode == ElementMode.Edge ? NotInEdgeMode : null,
                desc: "Vertices no face uses, or faces that share no side (Select All by Trait).");
            Add("selection.interiorFaces", "Interior Faces", ShortcutCategory.Selection,
                KeyCombo.None,
                (s, sv, e) => s.RunSelectCommand(SelectCommands.InteriorFaces),
                desc: "Faces whose every side has a third face (Select All by Trait).");
            Add("selection.facesBySides", "Faces by Sides", ShortcutCategory.Selection,
                KeyCombo.None,
                (s, sv, e) => s.RunSelectCommand(SelectCommands.FacesBySides),
                desc: "Faces by their number of sides (Select All by Trait).");
            Add("selection.ungroupedVertices", "Ungrouped Vertices", ShortcutCategory.Selection,
                KeyCombo.None,
                (s, sv, e) => s.RunSelectCommand(SelectCommands.UngroupedVertices),
                unavailable: s => s.SelectMode != ElementMode.Vertex ? VertexModeOnly : null,
                desc: "Vertices with no weight in any group (Select All by Trait).");

            // Hide and Reveal (Blender's edit-mode keys; Docs/30). Reveal is Ctrl+H: Alt+H opens Unity's Help.
            Add("display.hide",          "Hide Selected",   ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.H),
                (s, sv, e) => s.ReportSelectStatus(s.HideSelected() + "."),
                desc: "Hide the selected vertices, edges or faces (by the select mode). Reveal Hidden shows them again.");
            Add("display.hideUnselected", "Hide Unselected — Isolate", ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.H, EventModifiers.Shift),
                (s, sv, e) => s.ReportSelectStatus(s.HideUnselected() + "."),
                desc: "Hide everything but the selection, and the scene's other objects, to inspect it alone. Reveal Hidden shows them again.");
            Add("display.reveal",        "Reveal Hidden",   ShortcutCategory.Selection,
                KeyCombo.Of(KeyCode.H, EventModifiers.Control),
                (s, sv, e) => s.ReportSelectStatus(s.Reveal() + "."),
                desc: "Show everything hidden again, selected.");

            // ── Transform ────────────────────────────────────────────────
            // G, R and S pressed twice start the modal transform (typed values, the axis keys). Ctrl+S is
            // Unity's save: it is another combo, so S never takes it.
            Add("transform.move",   "Move",   ShortcutCategory.Transform,
                KeyCombo.Of(KeyCode.G),
                (s, sv, e) =>
                {
                    s.SetActiveTool(EditorTool.Move);
                    MeshEditorSceneViewHandler.TryBeginModalOnDoubleTap(s, sv, KeyCode.G, e.mousePosition);
                },
                desc: "The Move tool. Twice quickly: move with the mouse or by a typed value; G once more slides.");
            Add("transform.rotate", "Rotate", ShortcutCategory.Transform,
                KeyCombo.Of(KeyCode.R),
                (s, sv, e) =>
                {
                    s.SetActiveTool(EditorTool.Rotate);
                    MeshEditorSceneViewHandler.TryBeginModalOnDoubleTap(s, sv, KeyCode.R, e.mousePosition);
                },
                desc: "The Rotate tool. Twice quickly: rotate with the mouse or by a typed angle.");
            Add("transform.scale",  "Scale",  ShortcutCategory.Transform,
                KeyCombo.Of(KeyCode.S),
                (s, sv, e) =>
                {
                    s.SetActiveTool(EditorTool.Scale);
                    MeshEditorSceneViewHandler.TryBeginModalOnDoubleTap(s, sv, KeyCode.S, e.mousePosition);
                },
                desc: "The Scale tool. Twice quickly: scale with the mouse or by a typed factor.");

            // Slide (Docs/32): G during a move, or these. Vertex Slide takes Blender's Shift+V (Docs/33).
            Add("transform.edgeSlide", "Edge Slide", ShortcutCategory.Transform,
                KeyCombo.None,
                (s, sv, e) => MeshEditorSceneViewHandler.RequestSlide(e.mousePosition, vertexOnly: false),
                unavailable: Selected,
                desc: "Slide the selected edges along their faces (Vertex Slide where edges cannot slide). Also G during a move.");
            Add("transform.vertexSlide", "Vertex Slide", ShortcutCategory.Transform,
                KeyCombo.Of(KeyCode.V, EventModifiers.Shift),
                (s, sv, e) => MeshEditorSceneViewHandler.RequestSlide(e.mousePosition, vertexOnly: true),
                unavailable: Selected,
                desc: "Slide each selected vertex along one of its edges (Blender's Shift+V).");

            foreach (PivotMode pivot in new[] { PivotMode.Median, PivotMode.Active })
            {
                PivotMode p = pivot;
                Add(p == PivotMode.Median ? "transform.pivotMedian" : "transform.pivotActive",
                    "Pivot: " + PivotSelectorElement.Label(p), ShortcutCategory.Transform,
                    KeyCombo.None,
                    (s, sv, e) => { s.Pivot = p; SceneView.RepaintAll(); },
                    desc: "What Rotate and Scale turn about.");
            }
            foreach (TransformOrientation orientation in new[] { TransformOrientation.Global, TransformOrientation.Local, TransformOrientation.Normal })
            {
                TransformOrientation o = orientation;
                Add("transform.orientation" + o, "Orientation: " + o, ShortcutCategory.Transform,
                    KeyCombo.None,
                    (s, sv, e) => { s.Orientation = o; SceneView.RepaintAll(); },
                    desc: "The axes of the gizmo and of typed values.");
            }

            Add("transform.proportional.toggle", "Proportional Editing", ShortcutCategory.Transform,
                KeyCombo.Of(KeyCode.O),
                (s, sv, e) => s.Proportional.Enabled = !s.Proportional.Enabled,
                desc: "A move, rotate or scale also moves the vertices around the selection, fading by the falloff.");
            Add("transform.proportional.connected", "Connected Only", ShortcutCategory.Transform,
                KeyCombo.Of(KeyCode.O, EventModifiers.Control),
                (s, sv, e) => s.SetConnectedOnly(!s.Proportional.ConnectedOnly),
                desc: "Brushes and proportional editing reach only the pieces they start on. Blender's Alt+O opens Unity's menu.");
            Add("transform.proportional.cycleFalloff", "Cycle Falloff", ShortcutCategory.Transform,
                KeyCombo.Of(KeyCode.O, EventModifiers.Shift),
                (s, sv, e) => s.CycleFalloff(),
                desc: "The next falloff curve, for every brush and proportional editing.");
            Add("transform.softEnds", "Soft Ends", ShortcutCategory.Transform,
                KeyCombo.None,
                (s, sv, e) => s.SetSoftEnds(!s.Proportional.SoftEnds),
                desc: "The tools that move vertices weigh by curves that start and end flat; weight painting keeps the exact curves.");

            // ── Sculpt ───────────────────────────────────────────────────
            Add("sculpt.grab",         "Grab",          ShortcutCategory.Sculpt,
                KeyCombo.Of(KeyCode.Alpha1),
                (s, sv, e) => s.SetActiveTool(EditorTool.SculptGrab));
            Add("sculpt.elasticGrab",  "Elastic Grab",  ShortcutCategory.Sculpt,
                KeyCombo.Of(KeyCode.Alpha2),
                (s, sv, e) => s.SetActiveTool(EditorTool.SculptElasticGrab));
            Add("sculpt.undoBrush",    "Undo Brush",    ShortcutCategory.Sculpt,
                KeyCombo.Of(KeyCode.Alpha3),
                (s, sv, e) => s.SetActiveTool(EditorTool.SculptErase));
            Add("sculpt.shapeSmooth",  "Shape Smooth",  ShortcutCategory.Sculpt,   // sculpt.blendSmooth until 2.0.90 (RenamedIds)
                KeyCombo.Of(KeyCode.Alpha4),
                (s, sv, e) => s.SetActiveTool(EditorTool.SculptSmooth));
            Add("sculpt.shapeErase",   "Shape Erase",   ShortcutCategory.Sculpt,   // sculpt.blendErase until 2.0.90 (RenamedIds)
                KeyCombo.Of(KeyCode.Alpha5),
                (s, sv, e) => s.SetActiveTool(EditorTool.SculptBlendshapeErase),
                unavailable: s => Tool(s, EditorTool.SculptBlendshapeErase),
                desc: "Only while a blendshape is edited.");

            // ── Brush ────────────────────────────────────────────────────
            // [ and ] step the strength by 0.05; Shift+[ and Shift+] the radius by 5 %, beside the
            // hold-to-drag F and Shift+F. For the sculpt brushes and the weight tools.
            Add("brush.strDecrease", "Brush Strength −", ShortcutCategory.Brush,
                KeyCombo.Of(KeyCode.LeftBracket),
                (s, sv, e) => { var b = s.SculptBrush; b.Strength = Mathf.Clamp01(b.Strength - 0.05f); },
                unavailable: NeedsStrength);
            Add("brush.strIncrease", "Brush Strength +", ShortcutCategory.Brush,
                KeyCombo.Of(KeyCode.RightBracket),
                (s, sv, e) => { var b = s.SculptBrush; b.Strength = Mathf.Clamp01(b.Strength + 0.05f); },
                unavailable: NeedsStrength);
            Add("brush.radiusDecrease", "Brush Radius −", ShortcutCategory.Brush,
                KeyCombo.Of(KeyCode.LeftBracket, EventModifiers.Shift),
                (s, sv, e) => { var b = s.SculptBrush; b.Radius = Mathf.Max(0.001f, b.Radius * 0.95f); },
                unavailable: NeedsRadius);
            Add("brush.radiusIncrease", "Brush Radius +", ShortcutCategory.Brush,
                KeyCombo.Of(KeyCode.RightBracket, EventModifiers.Shift),
                (s, sv, e) => { var b = s.SculptBrush; b.Radius = b.Radius * 1.05f; },
                unavailable: NeedsRadius);

            // ── Paint ────────────────────────────────────────────────────
            // The weight tools need a painted group (ToolList.Unavailable, as the menu greys them).
            foreach (var (id, tool, key) in new[]
            {
                ("paint.draw", EditorTool.WeightPaintDraw, KeyCode.Alpha1),
                ("paint.average", EditorTool.WeightPaintAverage, KeyCode.Alpha2),
                ("paint.restore", EditorTool.WeightPaintRestore, KeyCode.Alpha3),
                ("paint.smooth", EditorTool.WeightPaintSmooth, KeyCode.Alpha4),
                ("paint.flood", EditorTool.WeightFloodFill, KeyCode.Alpha5),
                ("paint.gradient", EditorTool.WeightGradientFill, KeyCode.Alpha6),
                ("paint.line", EditorTool.WeightLineFill, KeyCode.Alpha7),
            })
            {
                EditorTool t = tool;
                Add(id, ToolList.NameOf(t), ShortcutCategory.Paint,
                    KeyCombo.Of(key, EventModifiers.Control),
                    (s, sv, e) => s.SetActiveTool(t),
                    unavailable: s => Tool(s, t));
            }

            Add("paint.sampleWeight", "Sample Weight Under Cursor", ShortcutCategory.Paint,
                KeyCombo.Of(KeyCode.I),
                (s, sv, e) => MeshEditorSceneViewHandler.SampleWeightUnderCursor(s, sv, e),
                unavailable: s => !MeshEditorSceneViewHandler.IsWeightPaintTool(s.ActiveTool) ? "pick a weight tool first"
                                : s.VertexGroups?.ActiveGroup == null ? "no painted group" : null,
                desc: "Eyedropper: read the weight under the cursor into Target.");
            // D, beside F (the brush size): free in the Mesh Editor and in Unity's Scene view (2026-11-25).
            Add("paint.pickGroup", "Pick Group Under Cursor", ShortcutCategory.Paint,
                KeyCombo.Of(KeyCode.D),
                (s, sv, e) => MeshEditorSceneViewHandler.PickGroupUnderCursor(s, sv, e),
                unavailable: s => s.ToolDragActive ? "finish the stroke first" : null,
                desc: "Paint the strongest bone at the cursor; press again on the same spot for the next one.");
            // Shift+D, the owner's key (2026-11-26). Blender's Duplicate key; here Duplicate is in the Separate or Duplicate panel.
            Add("display.showMeshInList", "Show Mesh in List", ShortcutCategory.Display,
                KeyCombo.Of(KeyCode.D, EventModifiers.Shift),
                (s, sv, e) => MeshEditorSceneViewHandler.ShowMeshInList(s, sv, e),
                unavailable: s => s.ToolDragActive ? "finish the stroke first" : null,
                desc: "Open the list of the mesh under the cursor in the Geometry Editor window and scroll to it.");
            Add("paint.resetTargetWeight", "Reset Target Weight", ShortcutCategory.Paint,
                KeyCombo.Of(KeyCode.I, EventModifiers.Shift),
                (s, sv, e) => MeshEditorSceneViewHandler.ResetTargetWeight(s, sv, e),
                unavailable: s => !MeshEditorSceneViewHandler.SupportsBrushTargetAdjust(s.ActiveTool) ? "pick Paint Draw or a fill first"
                                : s.VertexGroups?.ActiveGroup == null ? "no painted group" : null,
                desc: "Reset Target back to 1.0 after sampling or fine adjustment.");
            Add("paint.autoNormalize", "Auto-Normalize", ShortcutCategory.Paint,
                KeyCombo.Of(KeyCode.N, EventModifiers.Control),
                (s, sv, e) => { s.AutoNormalize = !s.AutoNormalize; s.ReportSelectStatus("Auto-Normalize " + (s.AutoNormalize ? "on." : "off.")); },
                desc: "Auto-normalize bone weights after each paint stroke.");
            Add("paint.modeCycle", "Cycle Paint Mode", ShortcutCategory.Paint,
                KeyCombo.None,
                (s, sv, e) => { s.ReportSelectStatus(WeightBlendModeElement.CycleMode(s) + "."); SceneView.RepaintAll(); },
                unavailable: s => WeightBlendModeElement.IsDirectWeightBlendTool(s.ActiveTool) ? null : "pick Paint Draw or a fill first",
                desc: "Replace, Add, Subtract: how Paint Draw and the fills write the weight.");
            Add("paint.rateCycle", "Cycle Paint Speed or Smooth Rate", ShortcutCategory.Paint,
                KeyCombo.None,
                (s, sv, e) => { s.ReportSelectStatus(PaintRateMenu.CycleForTool(s, s.ActiveTool) + "."); SceneView.RepaintAll(); },
                unavailable: s => PaintRateMenu.ForTool(s, s.ActiveTool) != null ? null : "pick Paint Draw, Average, Restore or Smooth first",
                desc: "The active weight brush's rate, one step on: Paint Speed (Draw, Restore, Average) or Smooth Rate (Smooth).");

            // ── Display ──────────────────────────────────────────────────
            Add("display.xray",         "X-Ray",              ShortcutCategory.Display,
                KeyCombo.Of(KeyCode.X),
                (s, sv, e) => s.XRayMode = !s.XRayMode,
                desc: "See and select through the mesh.");
            // Shift+Z since 2.0.48 (Blender 4.3's wireframe toggle): H is Blender's Hide.
            Add("display.wireframe",    "Wireframe",          ShortcutCategory.Display,
                KeyCombo.Of(KeyCode.Z, EventModifiers.Shift),
                (s, sv, e) => s.ShowWireframe = !s.ShowWireframe,
                desc: "The mesh's edges.");
            Add("display.showAllVerts", "All Vertices",       ShortcutCategory.Display,
                KeyCombo.Of(KeyCode.V),
                (s, sv, e) => s.ShowAllVertices = !s.ShowAllVertices,
                desc: "A dot on every vertex, not only the selected ones.");
            Add("display.groupWeights", "Group Weights",      ShortcutCategory.Display,
                KeyCombo.None,
                (s, sv, e) => s.CycleGroupWeightsView(),
                desc: "The painted group's weights on the mesh: shaded faces and dots, then dots only, then off.");
            Add("display.positionInfo", "Position Info",      ShortcutCategory.Display,
                KeyCombo.None,
                (s, sv, e) => { OverlaySettings.ShowPositionInfo = !OverlaySettings.ShowPositionInfo; SceneView.RepaintAll(); },
                desc: "The Position panel while something is selected.");
            // "Weight Info" until 2026-11-25: renamed beside Group Weights (the owner: two "weights" read alike). The id stays.
            Add("display.weightInfo",   "Vertex Weights",     ShortcutCategory.Display,
                KeyCombo.Of(KeyCode.W),
                (s, sv, e) => s.ShowWeightInfo = !s.ShowWeightInfo,
                desc: "With one vertex selected, its bone weights in a panel.");
            Add("display.shapeHeatmap", "Shape Heatmap",      ShortcutCategory.Display,
                KeyCombo.None,
                (s, sv, e) => { OverlaySettings.ShowDisplacement = !OverlaySettings.ShowDisplacement; SceneView.RepaintAll(); },
                desc: "How far the edited shape moves each vertex, as a tint; exactly 0 is black.");
            Add("display.keysPressed",  "Keys Pressed",       ShortcutCategory.Display,
                KeyCombo.None,
                (s, sv, e) => { OverlaySettings.ShowKeysPressed = !OverlaySettings.ShowKeysPressed; SceneView.RepaintAll(); },
                desc: "Each key and click the Mesh Editor acts on, and what it did, shown for a moment above the status bar (for tutorials, and to see what a click did).");
            // Skinned Display has no key and no entry since 2.0.30 (the owner's answer, Docs/24 D6 and C8):
            // it is on by default and stays in View of the Shift+right-click menu. P is Separate.

            // ── Mesh (topology edits, Docs/24) ───────────────────────────
            // Shift+X opens the Delete menu at the cursor (the owner's choice; X stays X-Ray).
            // Y splits the selected faces off (Blender's Y). During G, R or S the modal reads Y
            // first, as the axis. P opens the Separate menu (Blender's P). Ctrl+J joins every mesh
            // whose Edits box is on into a new mesh, after a question naming them.
            Add(DeleteMenu.ShortcutId, "Delete", ShortcutCategory.Mesh,
                KeyCombo.Of(KeyCode.X, EventModifiers.Shift),
                (s, sv, e) => DeleteMenu.Show(s),
                desc: "Open the Delete menu: Vertices, Edges or Faces, the select mode's item first. " +
                      "Each removes faces, then the vertices only they used. The Delete key opens it too (fixed).");
            Add(SplitFacesCommand.ShortcutId, "Split Faces", ShortcutCategory.Mesh,
                KeyCombo.Of(KeyCode.Y),
                (s, sv, e) => SplitFacesCommand.Run(s),
                desc: "Split the selected faces off the rest of their mesh: the vertices on the rim are copied, so the faces move alone. " +
                      "Whole faces only; the faces stay selected.");
            Add(SeparateMenu.ShortcutId, "Separate or Duplicate", ShortcutCategory.Mesh,
                KeyCombo.Of(KeyCode.P),
                (s, sv, e) => SeparateMenu.Show(s, e.mousePosition),
                desc: "Open the Separate or Duplicate panel at the cursor: Separate Selection, Separate by Material, Separate by Loose Parts, " +
                      "Duplicate Selection, Duplicate by Material, each with what it would make. Each new mesh gets an object next to its mesh at once; " +
                      "the exit review writes it.");
            Add(JoinCommand.ShortcutId, "Join Meshes", ShortcutCategory.Mesh,
                KeyCombo.Of(KeyCode.J, EventModifiers.Control),
                (s, sv, e) => JoinCommand.Run(s),
                desc: "Join every mesh whose Edits box is on into a new mesh, after a question naming them. " +
                      "The joined meshes' objects stay: hidden while editing, switched off when the new mesh is saved.");

            // ── Symmetry ─────────────────────────────────────────────────
            Add("symmetry.x",        "Symmetry: X Axis", ShortcutCategory.Symmetry,
                KeyCombo.Of(KeyCode.X, EventModifiers.Control),
                (s, sv, e) => s.SymmetryXEnabled = !s.SymmetryXEnabled);
            Add("symmetry.y",        "Symmetry: Y Axis", ShortcutCategory.Symmetry,
                KeyCombo.None,
                (s, sv, e) => s.SymmetryYEnabled = !s.SymmetryYEnabled);
            Add("symmetry.z",        "Symmetry: Z Axis", ShortcutCategory.Symmetry,
                KeyCombo.None,
                (s, sv, e) => s.SymmetryZEnabled = !s.SymmetryZEnabled);
            Add("symmetry.sideLockX", "Side Lock X", ShortcutCategory.Symmetry,
                KeyCombo.Of(KeyCode.X, EventModifiers.Control | EventModifiers.Shift),
                (s, sv, e) => s.SideLockX = !s.SideLockX,
                desc: "Keep edits on one side of the X plane.");
            // Symmetry ▸ Diagnostics (2.0.85). M is the pill's View; pressing a view's key again turns it off.
            Add("symmetry.showUnmatched", "Show Unmatched Points", ShortcutCategory.Symmetry,   // display.mirrorDebug until 2.0.90 (RenamedIds)
                KeyCombo.Of(KeyCode.M),
                (s, sv, e) => MeshEditorSceneViewHandler.ToggleSymmetryView(s, MeshEditorSceneViewHandler.UnmatchedView),
                unavailable: AnyAxis,
                desc: "Color the points by their mirror partner: paired green, on the center line cyan, unmatched red. Again: off.");
            Add("symmetry.showFollow", "Show What Unpaired Points Follow", ShortcutCategory.Symmetry,
                KeyCombo.None,
                (s, sv, e) => MeshEditorSceneViewHandler.ToggleSymmetryView(s, MeshEditorSceneViewHandler.FollowView),
                unavailable: AnyAxis);
            Add("symmetry.showDistance", "Show Distance to the Mirror Surface", ShortcutCategory.Symmetry,
                KeyCombo.None,
                (s, sv, e) => MeshEditorSceneViewHandler.ToggleSymmetryView(s, MeshEditorSceneViewHandler.DistanceView),
                unavailable: AnyAxis);
            Add("symmetry.checkSymmetry", "Check Symmetry", ShortcutCategory.Symmetry,
                KeyCombo.None,
                (s, sv, e) => { s.CheckSymmetry(); SceneView.RepaintAll(); },
                desc: "Print how symmetric each mesh is, what each axis pairs, and whether a mirrored edit looks mirrored (Console and run log).");
            Add("symmetry.restorePose", "Restore Pose", ShortcutCategory.Symmetry,
                KeyCombo.None,
                (s, sv, e) => { s.RestorePose(); SceneView.RepaintAll(); },
                unavailable: s => MeshEditorSession.CanRestorePose ? null : "Symmetry ▸ Pose has moved nothing",
                desc: "Put back every bone Symmetry ▸ Pose moved.");

            // ── Session ──────────────────────────────────────────────────
            Add("session.previousShape", "Previous Shape", ShortcutCategory.Session,   // session.prevBlendShape until 2.0.90
                KeyCombo.Of(KeyCode.PageUp),
                (s, sv, e) => MeshEditorSceneViewHandler.CycleBlendShape(s, -1),
                desc: "Edit the shape above in the list (the basis is first).");
            Add("session.nextShape",     "Next Shape",     ShortcutCategory.Session,   // session.nextBlendShape until 2.0.90
                KeyCombo.Of(KeyCode.PageDown),
                (s, sv, e) => MeshEditorSceneViewHandler.CycleBlendShape(s, 1),
                desc: "Edit the shape below in the list.");

            RegisterFixed();
        }

        /// <summary>
        /// THE FIXED CONTROLS (2.0.90), listed greyed in the rebind window and checked for conflicts, never
        /// dispatched by the registry: the Scene view handler, the modal transform and the tools match them.
        /// They are the editor's essentials (the owner: radius, strength and such stay fixed). The ones with
        /// a key combo are the ones a command bound to the same key would take away.
        /// </summary>
        static void RegisterFixed()
        {
            // Tab and Esc were rebindable until 2.0.90, but entering, the Hierarchy and the window kept Tab
            // and Esc anyway; the ids stay, so a binding saved under them is ignored.
            Fixed("session.exitTab", "Enter or leave edit mode", KeyCombo.Of(KeyCode.Tab),
                "Scene view, Hierarchy, Mesh Editor window",
                "Leaving opens the review of every unsaved change. Several meshes selected in the Hierarchy enter together.");
            Fixed("session.exitEsc", "Leave edit mode, or cancel", KeyCombo.Of(KeyCode.Escape),
                "Esc first cancels a size adjustment, a drag, a move, a line or the help panel; with nothing in progress it leaves");
            Fixed("fixed.undo", "Undo", KeyCombo.Of(KeyCode.Z, EventModifiers.Control), "Scene view, Mesh Editor window");
            Fixed("fixed.redo", "Redo", KeyCombo.Of(KeyCode.Y, EventModifiers.Control), "Scene view, Mesh Editor window");
            Fixed("fixed.redoShift", "Redo (Blender's key)", KeyCombo.Of(KeyCode.Z, EventModifiers.Control | EventModifiers.Shift), "Scene view, Mesh Editor window");
            Fixed("fixed.delete", "Delete menu", KeyCombo.Of(KeyCode.Delete), "Unity's Delete key opens the Delete menu instead of deleting the object");
            Fixed("fixed.brushRadius", "Brush radius", KeyCombo.Of(KeyCode.F),
                "A brush, Circle Select, or proportional editing on: move the mouse, click or Enter sets, Esc cancels");
            Fixed("fixed.brushStrength", "Brush strength", KeyCombo.Of(KeyCode.F, EventModifiers.Shift), "The sculpt brushes and the weight tools");
            Fixed("fixed.brushTarget", "Target weight", KeyCombo.Of(KeyCode.F, EventModifiers.Control), "Paint Draw and the fills");
            Fixed("fixed.proportionalScroll", "Proportional radius", KeyCombo.None, "Proportional editing on, also during a move", keys: () => "Ctrl+Scroll");
            Fixed("fixed.modal", "Move, rotate, scale by value", KeyCombo.None, "With something selected",
                keys: () => Twice("transform.move") + ", " + Twice("transform.rotate") + ", " + Twice("transform.scale"));
            Fixed("fixed.modalAxis", "Lock to an axis", KeyCombo.None, "During a move, rotate or scale", keys: () => "X, Y, Z");
            Fixed("fixed.modalTyping", "Type a value (= for units)", KeyCombo.None, "During a move, rotate, scale or slide",
                keys: () => "0-9 . - / Tab =");
            Fixed("fixed.modalConfirm", "Confirm / cancel", KeyCombo.None, "During a move, rotate, scale, slide or size adjustment",
                keys: () => "Enter or click / Esc or right-click");
            Fixed("fixed.modalSlide", "Edge Slide, and back", KeyCombo.None, "During a move", keys: () => "G");
            Fixed("fixed.slideEven", "Even / Flipped", KeyCombo.None, "During a slide", keys: () => "E / F");
            Fixed("fixed.lineFill", "Soft tips / radius / clear", KeyCombo.None, "Line Fill", keys: () => "T / F or Scroll / Esc");
            Fixed("fixed.contextMenu", "The Mesh Editor menu", KeyCombo.None, "Scene view", keys: () => "Shift+right-click");
            Fixed("fixed.clickSelect", "Select / add / take off", KeyCombo.None, "Box Select, Move, Rotate, Scale", keys: () => "Click / Shift+click / Ctrl+click");
            Fixed("fixed.loop", "Edge loop", KeyCombo.None, "Box Select, Move, Rotate, Scale",
                "In face mode the face loop. On an open edge the rim; double-click it again for the whole boundary.", keys: () => "Double-click");
            Fixed("fixed.ring", "Edge ring", KeyCombo.None, "Box Select, Move, Rotate, Scale", keys: () => "Alt+double-click");
            Fixed("fixed.path", "Shortest path / fill region", KeyCombo.None, "On an element that is not selected",
                keys: () => "Ctrl+click / Ctrl+Shift+click");
            Fixed("fixed.pushPull", "Push or pull along the surface", KeyCombo.None, "Grab, Elastic Grab", keys: () => "Ctrl+drag");
            Fixed("fixed.paintModifiers", "Subtract / all groups", KeyCombo.None, "The weight tools; Shift for Paint Smooth and Paint Average. Paint Restore restores every unlocked bone group, Shift the painted group only (a mask painted: the other way round)", keys: () => "Ctrl+drag / Shift+drag");
            Fixed("fixed.separatePanel", "Run an item / move / run / close", KeyCombo.None, "The Separate or Duplicate panel",
                keys: () => "1-5 / Up, Down / Enter / Esc or P");
        }

        /// <summary>A command's key pressed twice, "G G", or "—" when it is unbound.</summary>
        internal static string Twice(string id)
        {
            string key = ShortcutRegistry.KeyText(id);
            return key.Length == 0 ? "—" : key + " " + key;
        }

        static void Add(string id, string name, ShortcutCategory cat,
            KeyCombo combo,
            Action<MeshEditorSession, SceneView, Event> invoke,
            Func<MeshEditorSession, string> unavailable = null,
            string desc = null)
        {
            ShortcutRegistry.Register(new ShortcutDef
            {
                Id = id,
                DisplayName = name,
                Category = cat,
                DefaultCombo = combo,
                Description = desc,
                Invoke = invoke,
                Unavailable = unavailable
            });
        }

        static void Fixed(string id, string name, KeyCombo combo, string context, string desc = null, Func<string> keys = null)
        {
            ShortcutRegistry.Register(new ShortcutDef
            {
                Id = id,
                DisplayName = name,
                Category = ShortcutCategory.Session,
                DefaultCombo = combo,
                Description = desc,
                Context = context,
                KeyText = keys,
                Fixed = true,
                Rebindable = false
            });
        }
    }
}
