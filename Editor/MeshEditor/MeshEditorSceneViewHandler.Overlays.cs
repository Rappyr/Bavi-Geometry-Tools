using BaviGeometry.Common;
using BaviGeometry.MeshEditor.UI;
using BaviGeometry.MeshEditor.UI.Shortcuts;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor;
using BaviGeometry.MeshEditor.Rendering;
using BaviGeometry.MeshEditor.SelectionTools;
using BaviGeometry.MeshEditor.SculptTools;
using BaviGeometry.MeshEditor.TransformTools;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>Blendshape cycling (PageUp/PageDown), the weight-info overlay, and the Scene View context menu.</summary>
    public static partial class MeshEditorSceneViewHandler
    {
        // ────────────────────────────────────────────────
        // Blendshape Cycling (PageUp / PageDown)
        // ────────────────────────────────────────────────

        internal static void CycleBlendShape(MeshEditorSession session, int delta)
        {
            // Read blendshape count/names from the working mesh — it reflects
            // mixer/mirror/split/delete/duplicate/reorder ops done during the session.
            Mesh mesh = session.ActiveMesh;
            if (mesh == null) return;
            int count = mesh.blendShapeCount;

            // Build the cycle order:
            //   [Basis]  (always)
            //   [shape 0 .. shape count-1]   (the shape Tab created is one of these)
            // Indices in this virtual list map back to SwitchBlendShape via the basis sentinel.
            var slots = new System.Collections.Generic.List<int>(count + 1);
            slots.Add(MeshEditorSession.BasisTarget);
            for (int i = 0; i < count; i++) slots.Add(i);
            if (slots.Count <= 1) return; // nothing to cycle between

            // Resolve the current slot from session state.
            int currentSlotIdx = session.Mode == BaviGeometry.MeshEditor.EditingMode.ModifyBaseMesh
                ? slots.IndexOf(MeshEditorSession.BasisTarget)
                : slots.IndexOf(session.ActiveBlendShapeIndex);
            if (currentSlotIdx < 0) currentSlotIdx = 0;

            int nextSlotIdx = ((currentSlotIdx + delta) % slots.Count + slots.Count) % slots.Count;
            int nextKey = slots[nextSlotIdx];

            string shapeName = nextKey == MeshEditorSession.BasisTarget ? null : mesh.GetBlendShapeName(nextKey);

            // Use in-place switch — skips expensive topology rebuilds (weld map, adjacency,
            // edge list, symmetry maps). Only resets positions and applies new deltas. Pending
            // edits stay in each shape's working delta, so cycling away and back restores them.
            session.SwitchBlendShape(nextKey, shapeName);
            SceneView.RepaintAll();
        }

        static Mesh GetMeshFromRenderer(Renderer r)
        {
            if (r is SkinnedMeshRenderer smr)
                return smr.sharedMesh;
            if (r is MeshRenderer)
            {
                var mf = r.GetComponent<MeshFilter>();
                return mf != null ? mf.sharedMesh : null;
            }
            return null;
        }

        // ────────────────────────────────────────────────
        // Weight Info Overlay
        // ────────────────────────────────────────────────

        static void DrawWeightInfoOverlay(MeshEditorSession session, SceneView sceneView, Rect barRect)
        {
            // Only show when exactly one vertex is selected
            if (session.Selection.Count != 1 || session.Selection.ActiveVertex < 0)
                return;

            int ownerId = session.EditSet.Data.WeldedOwners[session.Selection.ActiveVertex];
            var owner = session.EditSet.Owners[ownerId];
            var smr = owner.Renderer as SkinnedMeshRenderer;
            if (smr == null) return;

            Mesh mesh = owner.WorkingMesh;
            if (mesh == null) return;

            // Resolve welded → original vertex index
            int weldedIdx = session.Selection.ActiveVertex;
            int[] originals = session.EditData.Weld.WeldedToOriginal[weldedIdx];
            if (originals == null || originals.Length == 0) return;
            int vertIdx = originals[0] - session.EditSet.Data.OwnerSplitOffsets[ownerId];

            // Read bone weights for this vertex
            var allWeights = mesh.GetAllBoneWeights();
            var bonesPerVertex = mesh.GetBonesPerVertex();
            var bones = smr.bones;

            int weightOffset = 0;
            for (int v = 0; v < vertIdx && v < bonesPerVertex.Length; v++)
                weightOffset += bonesPerVertex[v];

            int count = vertIdx < bonesPerVertex.Length ? bonesPerVertex[vertIdx] : 0;

            // Collect and sort by weight descending
            var entries = new List<(string name, float weight)>();
            for (int i = 0; i < count; i++)
            {
                var bw = allWeights[weightOffset + i];
                string boneName = (bw.boneIndex >= 0 && bw.boneIndex < bones.Length && bones[bw.boneIndex] != null)
                    ? bones[bw.boneIndex].name
                    : $"Bone {bw.boneIndex}";
                if (bw.weight > 0.0001f)
                    entries.Add((boneName, bw.weight));
            }

            entries.Sort((a, b) => b.weight.CompareTo(a.weight));

            if (entries.Count == 0) return;

            // Draw panel (bottom-right, above status bar)
            float lineHeight = 16f;
            float headerHeight = 20f;
            float padding = 6f;
            float panelWidth = 260f;
            float panelHeight = headerHeight + entries.Count * lineHeight + padding * 2;

            float panelX = sceneView.position.width - panelWidth - 8;
            // Sit above the Help button (barRect.y - helpBtnH - 4) so the panel's
            // right edge doesn't cover it.
            const float helpBtnH = 20f;
            float panelY = barRect.y - helpBtnH - 4f - panelHeight - 6f;

            Rect bgRect = new Rect(panelX, panelY, panelWidth, panelHeight);
            EditorGUI.DrawRect(new Rect(bgRect.x - 1, bgRect.y - 1, bgRect.width + 2, bgRect.height + 2),
                new Color(0.15f, 0.15f, 0.15f, 0.9f));
            EditorGUI.DrawRect(bgRect, new Color(0.1f, 0.1f, 0.1f, 0.92f));

            if (_whiteMiniStyle == null)
            {
                _whiteMiniStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = new Color(0.95f, 0.95f, 0.95f, 1f) }
                };
            }

            var headerStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                normal = { textColor = Color.white },
                fontSize = 11
            };

            float y = bgRect.y + padding;
            GUI.Label(new Rect(bgRect.x + padding, y, panelWidth - padding * 2, headerHeight),
                $"Vertex {vertIdx} Weights ({entries.Count})", headerStyle);
            y += headerHeight;

            foreach (var (name, weight) in entries)
            {
                // Weight bar background
                float barWidth = (panelWidth - padding * 2 - 4) * weight;
                Rect weightBarRect = new Rect(bgRect.x + padding + 2, y + 1, barWidth, lineHeight - 2);
                Color barColor = weight > 0.5f
                    ? Color.Lerp(new Color(0.2f, 0.5f, 0.8f, 0.4f), new Color(0.3f, 0.8f, 0.4f, 0.5f), (weight - 0.5f) * 2f)
                    : new Color(0.2f, 0.5f, 0.8f, 0.3f);
                EditorGUI.DrawRect(weightBarRect, barColor);

                // Name and value
                GUI.Label(new Rect(bgRect.x + padding + 4, y, panelWidth - 60, lineHeight),
                    name, _whiteMiniStyle);
                GUI.Label(new Rect(bgRect.x + panelWidth - 54, y, 50, lineHeight),
                    weight.ToString("F4"), _whiteMiniStyle);
                y += lineHeight;
            }
        }

        // ────────────────────────────────────────────────
        // Right-Click Context Menu
        // ────────────────────────────────────────────────

        /// <summary>The welded vertex under the mouse while the heatmap is on, for its legend; -1 off the mesh.</summary>
        internal static int DisplacementHoverVertex { get; private set; } = -1;

        /// <summary>
        /// The vertex at the mouse (the heatmap's legend reads its displacement): of the face under
        /// it, the corner nearest the mouse on screen, where it is drawn. The same vertex a click
        /// there selects (checked in a batch editor), for one raycast a mouse move rather than a
        /// projection of every vertex.
        /// </summary>
        static void UpdateDisplacementHover(MeshEditorSession session, SceneView sceneView, Vector2 gui)
        {
            int before = DisplacementHoverVertex;
            DisplacementHoverVertex = VertexUnderCursor(session, gui);
            if (DisplacementHoverVertex != before) SceneView.RepaintAll();
        }

        static void AddWeightFacesItem(GenericMenu menu, string label, float opacity)
            => menu.AddItem(new GUIContent("View/Group Weights/" + label), Mathf.Approximately(OverlaySettings.WeightFaceOpacity, opacity),
                () => { OverlaySettings.WeightFaceOpacity = opacity; SceneView.RepaintAll(); });

        /// <summary>The triangle under <paramref name="gui"/> in the picture, or -1.</summary>
        internal static int PickTriangle(MeshEditorSession session, Vector2 gui)
        {
            BVHHit hit = session.RaycastPicture(gui);
            return hit.Valid ? hit.TriangleIndex : -1;
        }

        /// <summary>
        /// The symmetry colour views (MeshEditorSession.MirrorDebugMode), named for what they show, in the
        /// Diagnostics menu's order (2.0.85). Mode 1, the side each point was counted on (Side Match), went
        /// in 2.0.85: it checked the code's side labels, which nothing a user does depends on reading.
        /// </summary>
        internal const int UnmatchedView = 0, FollowView = 2, DistanceView = 3;

        internal static readonly (string label, int mode)[] SymmetryViews =
        {
            ("Show Unmatched Points", UnmatchedView),
            ("Show What Unpaired Points Follow", FollowView),
            ("Show Distance to the Mirror Surface", DistanceView),
        };

        /// <summary>The shortcut entry of a symmetry colour view (2.0.90).</summary>
        internal static string SymmetryViewShortcutId(int mode)
            => mode == UnmatchedView ? "symmetry.showUnmatched" : mode == FollowView ? "symmetry.showFollow" : "symmetry.showDistance";

        /// <summary>
        /// A symmetry colour view on, or off when it is the one on (the Diagnostics items and their keys,
        /// 2.0.90). Distance measures first when the last measure is not current, so its colours come with
        /// their numbers.
        /// </summary>
        internal static void ToggleSymmetryView(MeshEditorSession session, int mode)
        {
            if (session.ShowMirrorDebug && session.MirrorDebugMode == mode) session.ShowMirrorDebug = false;
            else
            {
                session.MirrorDebugMode = mode;
                session.ShowMirrorDebug = true;
                if (mode == DistanceView && !(session.LastSymmetryCheck?.IsCurrent(session.EditData) ?? false)) session.MeasureSymmetry();
            }
            SceneView.RepaintAll();
        }

        /// <summary>
        /// The Edge Slide item's hint: its own key when it has one, else the Move key twice and G
        /// ("G G G"), built from the binding in force (2.0.90; it was typed).
        /// </summary>
        internal static string EdgeSlideHint()
        {
            string own = ShortcutRegistry.Hint("transform.edgeSlide");
            if (own.Length > 0) return own;
            string move = ShortcutRegistry.KeyText("transform.move");
            return move.Length == 0 ? "" : $"  ({move} {move} G)";
        }

        static void ShowContextMenu(MeshEditorSession session, SceneView sceneView, Vector2 mousePos)
            => BuildContextMenu(session, sceneView.camera, mousePos).ShowAsContext();

        /// <summary>
        /// The Shift+right-click menu for <paramref name="session"/>, opened at <paramref name="mousePos"/>.
        /// Built apart from showing it, so a test can read its items. <paramref name="camera"/> null
        /// (a test): nothing is under the cursor.
        /// </summary>
        internal static GenericMenu BuildContextMenu(MeshEditorSession session, Camera camera, Vector2 mousePos)
        {
            var menu = new GenericMenu();
            // An item, or its greyed form saying why (": reason", one rule for the whole menu, 2.0.69).
            void Item(string path, bool on, string unavailable, GenericMenu.MenuFunction run)
            {
                if (unavailable != null) menu.AddDisabledItem(new GUIContent(path + ": " + unavailable));
                else menu.AddItem(new GUIContent(path), on, run);
            }
            // Keys come from the bindings in force, so a rebind shows here (2.0.69, Docs/33); since 2.0.90 every
            // command has an entry, bound or not, so binding one shows its key here too.
            string Key(string id) => ShortcutRegistry.Hint(id);
            // Why a command cannot run, from its key's entry, so the item and the key refuse alike (2.0.90).
            string Why(string id) => ShortcutRegistry.WhyUnavailable(id, session);

            // Selection, by Blender's names (2.0.69, the owner's decision 9). A toggles all and none;
            // Ctrl+A is the key that does what this item does.
            menu.AddItem(new GUIContent("Select All" + Key("selection.selectAll")), false, () =>
            { session.Selection.SelectAll(); session.Proportional.MarkDirty(); SceneView.RepaintAll(); });
            menu.AddItem(new GUIContent("Deselect All" + Key("selection.deselectAll")), false, () =>
            { session.Selection.ClearSelection(); session.Proportional.MarkDirty(); SceneView.RepaintAll(); });
            // The same as the key: in the select mode (faces in face mode), not always vertices.
            menu.AddItem(new GUIContent("Invert Selection" + Key("selection.invert")), false, () => session.InvertSelectionInMode());
            menu.AddItem(new GUIContent("Select More" + Key("selection.grow")), false, () =>
            { session.Selection.GrowSelection(); session.Proportional.MarkDirty(); SceneView.RepaintAll(); });
            menu.AddItem(new GUIContent("Select Less" + Key("selection.shrink")), false, () =>
            { session.Selection.ShrinkSelection(); session.Proportional.MarkDirty(); SceneView.RepaintAll(); });

            // Select Linked stays in sight; the rest of the select-by-trait commands (Docs/26) are under
            // Select Options (2.0.40, the owner's request: a compact selection section). Each opens the
            // Adjust Last Selection panel with its options.
            menu.AddItem(new GUIContent("Select Linked/Linked" + Key("selection.selectLinked")), false, () => session.RunSelectCommand(SelectCommands.SelectLinked));
            // Pick Linked: what is under the menu-open cursor, found now (while the position is still
            // the mesh's) rather than in the callback, when the cursor is on the menu.
            int linkedPick = camera == null ? -1 : MeshRaycast.PickVertex(mousePos, session.EditData, camera,
                xRay: session.XRayMode, useDisplay: session.UseDisplayPositions);
            int linkedTriangle = camera == null ? -1 : PickTriangle(session, mousePos);
            Item("Select Linked/Pick Linked" + Key("selection.pickLinked"), false, linkedPick >= 0 ? null : "nothing under the cursor", () =>
            {
                SelectCommands.PickLinked.Vertex = linkedPick;
                SelectCommands.PickLinked.Triangle = linkedTriangle;
                session.RunSelectCommand(SelectCommands.PickLinked);
            });
            // Its own key only when bound: Ctrl+click is Pick Shortest Path, a different command.
            menu.AddItem(new GUIContent("Select Linked/Shortest Path" + Key("selection.shortestPath")), false, () => session.RunSelectCommand(SelectCommands.ShortestPath));
            menu.AddItem(new GUIContent("Select Linked/Linked Flat Faces" + Key("selection.linkedFlatFaces")), false, () => session.RunSelectCommand(SelectCommands.LinkedFlatFaces));
            const string options = "Select Options/";
            menu.AddItem(new GUIContent(options + "Select Mirror" + Key("selection.mirror")), false, () => session.RunSelectCommand(SelectCommands.SelectMirror));
            menu.AddSeparator(options);
            // Greyed in the modes where the command refuses (MeshEditorSession.SelectBy), as Blender's do; the
            // reasons are the keys' own (ShortcutDefaults).
            Item(options + "Select Sharp Edges" + Key("selection.sharpEdges"), false, Why("selection.sharpEdges"), () => session.RunSelectCommand(SelectCommands.SelectSharpEdges));
            Item(options + "Select Seams (UV Borders)" + Key("selection.seams"), false, Why("selection.seams"), () => session.RunSelectCommand(SelectCommands.SelectSeams));
            Item(options + "Select Hard Edges (Split Normals)" + Key("selection.hardEdges"), false, Why("selection.hardEdges"), () => session.RunSelectCommand(SelectCommands.SelectHardEdges));
            menu.AddSeparator(options);
            Item(options + "Select All by Trait/Non Manifold" + Key("selection.nonManifold"), false, Why("selection.nonManifold"), () => session.RunSelectCommand(SelectCommands.SelectNonManifold));
            Item(options + "Select All by Trait/Loose Geometry" + Key("selection.looseGeometry"), false, Why("selection.looseGeometry"),
                () => session.RunSelectCommand(SelectCommands.LooseGeometry));
            menu.AddItem(new GUIContent(options + "Select All by Trait/Interior Faces" + Key("selection.interiorFaces")), false, () => session.RunSelectCommand(SelectCommands.InteriorFaces));
            menu.AddItem(new GUIContent(options + "Select All by Trait/Faces by Sides" + Key("selection.facesBySides")), false, () => session.RunSelectCommand(SelectCommands.FacesBySides));
            Item(options + "Select All by Trait/Ungrouped Vertices" + Key("selection.ungroupedVertices"), false, Why("selection.ungroupedVertices"),
                () => session.RunSelectCommand(SelectCommands.UngroupedVertices));
            // Hide and Reveal: Blender's Mesh > Show/Hide (a slash would nest the menu here; Docs/30).
            menu.AddItem(new GUIContent("Hide and Reveal/Hide Selected" + Key("display.hide")), false, () => session.ReportSelectStatus(session.HideSelected() + "."));
            menu.AddItem(new GUIContent("Hide and Reveal/Hide Unselected — Isolate" + Key("display.hideUnselected")), false, () => session.ReportSelectStatus(session.HideUnselected() + "."));
            Item("Hide and Reveal/Reveal Hidden" + Key("display.reveal"), false, session.HasHidden ? null : "nothing is hidden",
                () => session.ReportSelectStatus(session.Reveal() + "."));

            menu.AddSeparator("");

            // The core of the tools, left to right as in the Scene toolbar (2.0.38): the tool, what a click
            // selects, the pivot and orientation, then the falloff and Connected Only (every brush's and
            // proportional editing's) and Proportional Editing. The tools are the toolbar's own list.
            ToolList.AddTo(menu, session, "Tool/");

            // Slide (Docs/32), beside the Move, Rotate and Scale tools: G during the move (G G G) or from here.
            Item("Slide/Edge Slide" + EdgeSlideHint(), false, Why("transform.edgeSlide"), () => RequestSlide(mousePos, vertexOnly: false));
            Item("Slide/Vertex Slide" + Key("transform.vertexSlide"), false, Why("transform.vertexSlide"), () => RequestSlide(mousePos, vertexOnly: true));

            // The select mode (Docs/23): what a click, a box and a circle select.
            foreach (var (label, id, mode) in new[] { ("Vertex", "selection.modeVertex", ElementMode.Vertex), ("Edge", "selection.modeEdge", ElementMode.Edge), ("Face", "selection.modeFace", ElementMode.Face) })
            {
                ElementMode m = mode;
                menu.AddItem(new GUIContent("Select Mode/" + label + Key(id)), session.SelectMode == m, () => { session.SelectMode = m; SceneView.RepaintAll(); });
            }

            // Blender's order and names: Median Point first; Active Vertex, as it turns about the active vertex.
            foreach (PivotMode pivot in new[] { PivotMode.Median, PivotMode.Active })
            {
                PivotMode p = pivot;
                menu.AddItem(new GUIContent("Pivot/" + PivotSelectorElement.Label(p) + Key(p == PivotMode.Median ? "transform.pivotMedian" : "transform.pivotActive")),
                    session.Pivot == p, () => { session.Pivot = p; SceneView.RepaintAll(); });
            }
            foreach (TransformOrientation orientation in new[] { TransformOrientation.Global, TransformOrientation.Local, TransformOrientation.Normal })
            {
                TransformOrientation o = orientation;
                menu.AddItem(new GUIContent("Orientation/" + o + Key("transform.orientation" + o)), session.Orientation == o,
                    () => { session.Orientation = o; SceneView.RepaintAll(); });
            }
            string falloff = "Falloff" + Key("transform.proportional.cycleFalloff") + "/";
            foreach (FalloffType ft in System.Enum.GetValues(typeof(FalloffType)))
            {
                FalloffType captured = ft;
                menu.AddItem(new GUIContent(falloff + Falloff.Name(ft)), session.Proportional.Falloff == ft, () => session.SetFalloff(captured));
            }
            menu.AddItem(new GUIContent("Connected Only" + Key("transform.proportional.connected")), session.Proportional.ConnectedOnly,
                () => session.SetConnectedOnly(!session.Proportional.ConnectedOnly));
            menu.AddItem(new GUIContent("Soft Ends" + Key("transform.softEnds")), session.Proportional.SoftEnds,
                () => session.SetSoftEnds(!session.Proportional.SoftEnds));
            menu.AddItem(new GUIContent("Proportional Editing" + Key("transform.proportional.toggle")), session.Proportional.Enabled,
                () => { session.Proportional.Enabled = !session.Proportional.Enabled; SceneView.RepaintAll(); });

            menu.AddSeparator("");

            // The settings used less often, beneath the core: the weight brushes' mode and rates, and the view.
            PaintRateMenu.AddItems(menu, "Weight Paint/", session);
            // View: the toolbar's seven display toggles first, in its order (2.0.69; Weight Colors 2026-11-25), then the looks set once,
            // then the panels, then Debug (a mode the owner asked for, never remembered).
            menu.AddItem(new GUIContent("View/X-Ray" + Key("display.xray")), session.XRayMode,
                () => { session.XRayMode = !session.XRayMode; SceneView.RepaintAll(); });
            menu.AddItem(new GUIContent("View/Wireframe" + Key("display.wireframe")), session.ShowWireframe,
                () => { session.ShowWireframe = !session.ShowWireframe; SceneView.RepaintAll(); });
            menu.AddItem(new GUIContent("View/All Vertices" + Key("display.showAllVerts")), session.ShowAllVertices,
                () => { session.ShowAllVertices = !session.ShowAllVertices; SceneView.RepaintAll(); });
            // Group Weights is a cycle on the toolbar; here its three looks are a choice.
            foreach (GroupWeightsView view in new[] { GroupWeightsView.Faces, GroupWeightsView.Dots, GroupWeightsView.Off })
            {
                GroupWeightsView chosen = view;
                menu.AddItem(new GUIContent("View/Group Weights/" + ViewTogglesElement.GroupWeightsWord(view)), session.GroupWeightsView == view,
                    () => { session.SetGroupWeightsView(chosen); SceneView.RepaintAll(); });
            }
            // How solid the faces are on Faces (Docs/23, M6; "View ▸ Weights on Faces" until 2026-11-25, whose Off is Dots now).
            menu.AddSeparator("View/Group Weights/");
            AddWeightFacesItem(menu, "Solid Faces", OverlaySettings.WeightFacesSolid);
            AddWeightFacesItem(menu, "Translucent Faces", OverlaySettings.WeightFacesTranslucent);
            menu.AddItem(new GUIContent("View/Position Info" + Key("display.positionInfo")), OverlaySettings.ShowPositionInfo,
                () => { OverlaySettings.ShowPositionInfo = !OverlaySettings.ShowPositionInfo; SceneView.RepaintAll(); });
            menu.AddItem(new GUIContent("View/Vertex Weights" + Key("display.weightInfo")), session.ShowWeightInfo,
                () => { session.ShowWeightInfo = !session.ShowWeightInfo; SceneView.RepaintAll(); });
            // Its scale and opacity are behind the toolbar button's ▾ (2.0.63, the owner's choice).
            menu.AddItem(new GUIContent("View/Shape Heatmap" + Key("display.shapeHeatmap")), OverlaySettings.ShowDisplacement,
                () => { OverlaySettings.ShowDisplacement = !OverlaySettings.ShowDisplacement; SceneView.RepaintAll(); });
            menu.AddItem(new GUIContent("View/Keys Pressed" + Key("display.keysPressed")), OverlaySettings.ShowKeysPressed,
                () => { OverlaySettings.ShowKeysPressed = !OverlaySettings.ShowKeysPressed; SceneView.RepaintAll(); });
            menu.AddSeparator("View/");
            // The posed view has no key since 2.0.30 (Docs/24, D6): P is kept for Separate.
            Item("View/Skinned Display", session.UseSkinnedDisplay, session.IsSkinnedMesh ? null : "the mesh is not skinned",
                () => { session.UseSkinnedDisplay = !session.UseSkinnedDisplay; SceneView.RepaintAll(); });
            // The wireframe's look (Docs/23, decision 4): one list, exactly one item checked (2.0.69).
            menu.AddItem(new GUIContent("View/Wireframe Style/Pixel Lines"), !OverlaySettings.SmoothWire,
                () => { OverlaySettings.SmoothWire = false; SceneView.RepaintAll(); });
            foreach (float width in new[] { 1f, 1.5f, 2f, 3f })
            {
                float w = width;
                menu.AddItem(new GUIContent($"View/Wireframe Style/Smooth Lines, {w:0.#} px"), OverlaySettings.SmoothWire && Mathf.Approximately(OverlaySettings.WireWidth, w),
                    () => { OverlaySettings.WireWidth = w; OverlaySettings.SmoothWire = true; SceneView.RepaintAll(); });
            }
            menu.AddSeparator("View/Wireframe Style/");
            // The edges inside each polygon (Docs/25): hidden while a mesh's polygons are known, as in Blender.
            Item("View/Wireframe Style/Show Triangulation", OverlaySettings.ShowTriangulation,
                session.Elements?.FacesKeptInEveryMode == true ? null : "no mesh here has its polygons",
                () => { OverlaySettings.ShowTriangulation = !OverlaySettings.ShowTriangulation; SceneView.RepaintAll(); });
            menu.AddItem(new GUIContent("View/Hide Unity Gizmo"), session.HideUnityGizmo,
                () => { session.HideUnityGizmo = !session.HideUnityGizmo; UnityEditor.Tools.hidden = session.HideUnityGizmo; SceneView.RepaintAll(); });
            // How the toolbar names things (2.0.66): words, short words, or icons.
            menu.AddSeparator("View/");
            foreach (UI.ToolbarStyle.Kind style in new[] { UI.ToolbarStyle.Kind.Labels, UI.ToolbarStyle.Kind.Short, UI.ToolbarStyle.Kind.Icons })
            {
                UI.ToolbarStyle.Kind chosen = style;
                menu.AddItem(new GUIContent("View/Toolbar Style/" + chosen), UI.ToolbarStyle.Current == chosen,
                    () => { UI.ToolbarStyle.Current = chosen; OverlayPlacement.LayOutFirstPlacesAgain(); SceneView.RepaintAll(); });
            }
            // Our toolbars and panels back to where they start, beside Unity's own (OverlayPlacement).
            // It forgets where the user put them, so it asks first.
            menu.AddItem(new GUIContent("View/Reset Panel Positions…"), false, () =>
            {
                if (!EditorUtility.DisplayDialog("Reset Panel Positions",
                        "Reset the Mesh Editor's toolbars and panels to their default positions? Your custom layout will be lost.", "Reset", "Cancel"))
                    return;
                OverlayPlacement.ResetAll();
                SceneView.RepaintAll();
            });

            // Debug: guessed quads on meshes whose polygons are known, to see and compare the guess
            // (Docs/29; the owner's request). The repaint cost moved to Tools ▸ Diagnostics (2.0.69).
            menu.AddItem(new GUIContent("View/Debug/Guess Quads on Every Mesh"), MeshEditorSession.GuessQuadsEverywhere,
                () => session.SetGuessQuadsEverywhere(!MeshEditorSession.GuessQuadsEverywhere));

            menu.AddSeparator("");

            // The geometry edits (Docs/24), in a section of their own above Symmetry (2.0.38, the owner's
            // order: less common, and they change the mesh). Greyed items say why
            // in their label (a stroke, a modal transform, Prefab Mode, or nothing they can act on).
            DeleteMenu.AddTo(menu, session, "Delete" + DeleteMenu.KeyHint() + "/");
            SplitFacesCommand.AddTo(menu, session);
            SeparateMenu.AddTo(menu, session, "Separate or Duplicate" + SeparateMenu.KeyHint() + "/");
            JoinCommand.AddTo(menu, session);

            menu.AddSeparator("");

            // Symmetry. Match Tolerance is gone (2.0.36): nothing read it (page 19, finding 1).
            menu.AddItem(new GUIContent("Symmetry/X Axis" + Key("symmetry.x")), session.SymmetryXEnabled,
                () => { session.SymmetryXEnabled = !session.SymmetryXEnabled; SceneView.RepaintAll(); });
            menu.AddItem(new GUIContent("Symmetry/Y Axis" + Key("symmetry.y")), session.SymmetryYEnabled,
                () => { session.SymmetryYEnabled = !session.SymmetryYEnabled; SceneView.RepaintAll(); });
            menu.AddItem(new GUIContent("Symmetry/Z Axis" + Key("symmetry.z")), session.SymmetryZEnabled,
                () => { session.SymmetryZEnabled = !session.SymmetryZEnabled; SceneView.RepaintAll(); });

            menu.AddItem(new GUIContent("Symmetry/Side Lock X" + Key("symmetry.sideLockX")), session.SideLockX,
                () => { session.SideLockX = !session.SideLockX; SceneView.RepaintAll(); });
            menu.AddSeparator("Symmetry/");
            // Presets, Centre Line, Unpaired Points and Pose: the same items as the Sym ▾ (MirrorMatchMenu).
            MirrorMatchMenu.AddTo(menu, "Symmetry/");

            menu.AddSeparator("Symmetry/");
            // Diagnostics (2.0.85): questions, not settings, in one place. Check Symmetry prints every symmetry
            // number there is: how symmetric each mesh is, what each axis map pairs (Rebuild Map's old answer;
            // maps rebuild on their own since 2.0.23, so the item went) and whether a mirrored edit looks
            // mirrored on this pose (Check Mirror Fidelity's old answer). It asks for nothing and builds a map
            // only for as long as it measures.
            const string diagnostics = "Symmetry/Diagnostics/";
            menu.AddItem(new GUIContent(diagnostics + "Check Symmetry" + Key("symmetry.checkSymmetry")), false, () =>
            {
                session.CheckSymmetry();
                SceneView.RepaintAll();
            });
            menu.AddSeparator(diagnostics);
            // The colour views, by what they show; greyed with no axis on. Picking the one on turns it off.
            // Distance (Docs/34, S4) starts from the symmetry measure, printed, so its colours come with their numbers.
            foreach (var (label, mode) in SymmetryViews)
            {
                int m = mode;
                string id = SymmetryViewShortcutId(m);
                Item(diagnostics + label + Key(id), session.ShowMirrorDebug && session.MirrorDebugMode == m,
                    Why(id), () => ToggleSymmetryView(session, m));
            }

            menu.AddSeparator("");

            // Undo/Redo: the only menu path to the session's own history (Unity's Edit ▸ Undo is Unity's). Fixed keys.
            Item("Undo" + Key("fixed.undo"), false, session.CanUndo ? null : "nothing to undo", () => { session.TryUndoLatestAction(); });
            Item("Redo  (" + ShortcutRegistry.KeyText("fixed.redo") + ", " + ShortcutRegistry.KeyText("fixed.redoShift") + ")", false,
                session.CanRedo ? null : "nothing to redo", () => { session.TryRedoLatestAction(); });

            return menu;
        }

    }
}
