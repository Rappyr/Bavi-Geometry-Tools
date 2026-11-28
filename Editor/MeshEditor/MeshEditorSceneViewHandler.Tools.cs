using BaviGeometry.Common;
using BaviGeometry.MeshEditor.UI;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor;
using BaviGeometry.MeshEditor.Rendering;
using BaviGeometry.MeshEditor.SelectionTools;
using BaviGeometry.MeshEditor.SculptTools;
using BaviGeometry.MeshEditor.TransformTools;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using SelectionMode = BaviGeometry.MeshEditor.Core.SelectionMode;

namespace BaviGeometry.MeshEditor
{
    /// <summary>Tool predicates, modal (G/R/S) input, weight sampling, proportional-radius overlay, and sculpt brush hover.</summary>
    public static partial class MeshEditorSceneViewHandler
    {
        // ────────────────────────────────────────────────
        // Sculpt Helpers
        // ────────────────────────────────────────────────

        internal static bool IsSculptTool(EditorTool tool)
        {
            return tool == EditorTool.SculptGrab || tool == EditorTool.SculptElasticGrab
                || tool == EditorTool.SculptSmooth || tool == EditorTool.SculptErase
                || tool == EditorTool.SculptBlendshapeErase
                || IsWeightPaintTool(tool);
        }

        /// <summary>
        /// Tools whose press reads the picture — a raycast, a reach, a projection — and so make it
        /// current first (MeshEditorSession.EnsurePictureCurrent). The transform gizmos are not
        /// among them: Unity picks their handle in Layout from the picture the user saw.
        /// </summary>
        internal static bool ReadsPictureOnPress(EditorTool tool) =>
            IsSculptTool(tool) || tool == EditorTool.BoxSelect || tool == EditorTool.CircleSelect;

        /// <summary>
        /// A left press in Move, Rotate or Scale, before the gizmo sees it (2.0.111). The gizmo sits on the
        /// selection and takes any press near it, so a double-click on the loops beside a selected loop never
        /// reached loop select (the owner, 2026-11-07). Now the second press of a double-click on an edge
        /// selects its loop (Alt: its ring; Shift adds, Ctrl removes) wherever the gizmo is. Any other press
        /// goes on to the gizmo and the click paths; it forgets the last click first, because a press the
        /// gizmo takes notes none. True when the press selected a loop (the event is then used).
        /// </summary>
        internal static bool TakeLoopClickBeforeGizmo(MeshEditorSession session, Event evt, Camera camera)
        {
            if (evt.type != EventType.MouseDown || evt.button != 0) return false;
            if (!TakeLeftPressBeforeGizmo(session, evt.mousePosition, evt.clickCount, evt.modifiers, camera)) return false;
            evt.Use();
            return true;
        }

        /// <summary>
        /// <see cref="TakeLoopClickBeforeGizmo"/> for a left press given by its values: a test's own Event reads
        /// as Ignore outside a GUI pass, so the tests call this. True when the press selected a loop.
        /// </summary>
        internal static bool TakeLeftPressBeforeGizmo(MeshEditorSession session, Vector2 gui, int clickCount, EventModifiers modifiers, Camera camera)
        {
            bool control = (modifiers & EventModifiers.Control) != 0, shift = (modifiers & EventModifiers.Shift) != 0;
            if (MeshEditorSession.IsLoopClickCount(clickCount) && session.SelectLoopAt(gui, camera,
                    control ? SelectionMode.Subtract : shift ? SelectionMode.Add : SelectionMode.Replace, ring: (modifiers & EventModifiers.Alt) != 0))
                return true;
            session.ForgetClick();
            return false;
        }

        /// <summary>
        /// Brushes that converge at <see cref="MeshEditorSession.WeightPaintSmoothSpeed"/>. Average
        /// is not one of them: it approaches its target at the Draw rate, like Draw and Restore.
        /// </summary>
        internal static bool UsesSmoothRate(EditorTool tool) =>
            tool == EditorTool.WeightPaintSmooth || tool == EditorTool.WeightPaintSmoothAll;

        /// <summary>Brushes that approach at <see cref="MeshEditorSession.WeightPaintBrushSpeed"/>.</summary>
        internal static bool UsesBrushRate(EditorTool tool) =>
            tool == EditorTool.WeightPaintDraw || tool == EditorTool.WeightPaintRestore
            || tool == EditorTool.WeightPaintAverage;

        internal static bool IsWeightPaintTool(EditorTool tool)
        {
            return tool == EditorTool.WeightPaintDraw
                || tool == EditorTool.WeightPaintSmooth
                || tool == EditorTool.WeightPaintAverage
                || tool == EditorTool.WeightPaintSmoothAll
                || tool == EditorTool.WeightPaintRestore
                || tool == EditorTool.WeightGradientFill
                || tool == EditorTool.WeightLineFill
                || tool == EditorTool.WeightFloodFill;
        }

        // Events on which a single mesh's weight tool can write weights. Mirrors the owner
        // dispatcher: a press, a release, keys, or anything while a stroke or line is live.
        static bool SingleMeshWeightsMayChange(MeshEditorSession session, Event evt)
        {
            switch (evt.type)
            {
                case EventType.Layout:
                case EventType.MouseMove:
                    return false;
                case EventType.MouseDown:
                case EventType.MouseUp:
                case EventType.KeyDown:
                case EventType.ScrollWheel:
                    return true;
                default:
                    return session.ToolDragActive ||
                        (session.ActiveTool == EditorTool.WeightLineFill && _lineFill.HasActivePoints);
            }
        }

        /// <summary>How far the active brush's stroke reaches, in world units, for the ring.</summary>
        static float BrushReachRadius(MeshEditorSession session)
            => session.ActiveTool == EditorTool.SculptElasticGrab
                ? _elasticGrabBrush.ReachRadius(session.SculptBrush)
                : session.SculptBrush.Radius;

        static bool ShouldDrawSculptBrushCursor(EditorTool tool)
        {
            return SupportsBrushRadiusAdjust(tool);
        }

        internal static bool SupportsBrushRadiusAdjust(EditorTool tool)
        {
            return tool == EditorTool.SculptGrab
                || tool == EditorTool.SculptElasticGrab
                || tool == EditorTool.SculptSmooth
                || tool == EditorTool.SculptErase
                || tool == EditorTool.SculptBlendshapeErase
                || tool == EditorTool.WeightPaintDraw
                || tool == EditorTool.WeightPaintSmooth
                || tool == EditorTool.WeightPaintAverage
                || tool == EditorTool.WeightPaintSmoothAll
                || tool == EditorTool.WeightPaintRestore;
        }

        internal static bool SupportsBrushStrengthAdjust(EditorTool tool)
        {
            return tool == EditorTool.SculptGrab
                || tool == EditorTool.SculptElasticGrab
                || tool == EditorTool.SculptSmooth
                || tool == EditorTool.SculptErase
                || tool == EditorTool.SculptBlendshapeErase
                || tool == EditorTool.WeightPaintDraw
                || tool == EditorTool.WeightPaintSmooth
                || tool == EditorTool.WeightPaintAverage
                || tool == EditorTool.WeightPaintSmoothAll
                || tool == EditorTool.WeightPaintRestore
                || tool == EditorTool.WeightGradientFill
                || tool == EditorTool.WeightLineFill
                || tool == EditorTool.WeightFloodFill;
        }

        internal static bool SupportsBrushTargetAdjust(EditorTool tool)
        {
            return tool == EditorTool.WeightPaintDraw
                || tool == EditorTool.WeightGradientFill
                || tool == EditorTool.WeightLineFill
                || tool == EditorTool.WeightFloodFill;
        }

        /// <summary>
        /// A left click while the brush size, strength or target is adjusted (F, Shift+F, Ctrl+F)
        /// confirms the adjustment, wherever the click lands. The setting is the session's one
        /// <see cref="SculptBrushSettings"/>, not a mesh's, so the click ends it here, once, before
        /// any tool or mesh sees it. It used to reach each tool first, and each tool's own gates
        /// decided whether anything confirmed it:
        ///
        /// | Gate | What it did to the confirming click |
        /// |---|---|
        /// | With several meshes and Paint across meshes off, only the mesh under the cursor takes a press | A click off every mesh reached no tool, so the adjustment stayed on (the owner's report of 2026-10-09) |
        /// | A tool runs only on a mesh whose active group is paintable | With every group locked, or none chosen, nothing confirmed it, on one mesh or several |
        /// | Gradient, Line and Flood Fill take every mesh's press | The first mesh confirmed; the next one took the same click as a press, so a gradient, a line point or a fill started there |
        ///
        /// Called by the Scene view handler and by the weight brushes' test seam
        /// (<see cref="WeightBrushEvent"/>).
        /// </summary>
        /// <returns>Whether the click confirmed an adjustment, and so is used.</returns>
        internal static bool ConfirmsBrushAdjust(MeshEditorSession session)
        {
            if (!IsSculptTool(session.ActiveTool) || !session.SculptBrush.IsAdjusting) return false;
            session.SculptBrush.EndAdjust();
            return true;
        }

        static bool IsModifierOnlyKey(KeyCode key)
        {
            return key == KeyCode.LeftControl || key == KeyCode.RightControl
                || key == KeyCode.LeftShift || key == KeyCode.RightShift
                || key == KeyCode.LeftAlt || key == KeyCode.RightAlt
                || key == KeyCode.LeftCommand || key == KeyCode.RightCommand;
        }

        static string ColorToHex(Color c)
        {
            return $"#{(byte)(Mathf.Clamp01(c.r) * 255):X2}{(byte)(Mathf.Clamp01(c.g) * 255):X2}{(byte)(Mathf.Clamp01(c.b) * 255):X2}";
        }

        /// <summary>
        /// Route mouse + key events while a modal transform is active. Consumes
        /// all input so regular tool shortcuts don't fire during the modal.
        /// </summary>
        static void HandleModalInput(SceneView sceneView, Event evt)
        {
            if (!_modal.Active) return;
            // A proportional setting changed from the toolbar (the modal swallows its keys): the
            // drag follows before anything is drawn.
            _modal.SyncProportional(sceneView);

            switch (evt.type)
            {
                case EventType.MouseMove:
                case EventType.MouseDrag:
                    _modal.OnMouseMove(sceneView, evt.mousePosition);
                    evt.Use();
                    sceneView.Repaint();
                    break;

                case EventType.MouseDown:
                    if (evt.button == 0)
                    {
                        KeyDisplay.Did("Confirm " + _modal.ModeName);
                        _modal.Confirm();
                        evt.Use();
                        sceneView.Repaint();
                    }
                    else if (evt.button == 1)
                    {
                        KeyDisplay.Did("Cancel " + _modal.ModeName);
                        _modal.Cancel();
                        evt.Use();
                        sceneView.Repaint();
                    }
                    break;

                case EventType.KeyDown:
                    // A slide has one typed field (Blender's idx_max 0): Tab steps nowhere.
                    if (_modal.Mode == ModalTransformMode.Slide && evt.keyCode == KeyCode.Tab)
                    {
                        evt.Use();
                        break;
                    }
                    // Typed values first (Docs/31, T2): digits, units, Tab, Backspace, = …
                    if (_modal.HandleTypedKey(evt, sceneView))
                    {
                        KeyDisplay.Did(_modal.ModeName + ": typed value");
                        evt.Use();
                        sceneView.Repaint();
                        break;
                    }
                    switch (evt.keyCode)
                    {
                        case KeyCode.X:
                            KeyDisplay.Did(_modal.ModeName + ": X axis");
                            _modal.SetAxisLock(ModalAxisLock.X);
                            evt.Use();
                            sceneView.Repaint();
                            break;
                        case KeyCode.Y:
                            KeyDisplay.Did(_modal.ModeName + ": Y axis");
                            _modal.SetAxisLock(ModalAxisLock.Y);
                            evt.Use();
                            sceneView.Repaint();
                            break;
                        case KeyCode.Z:
                            KeyDisplay.Did(_modal.ModeName + ": Z axis");
                            _modal.SetAxisLock(ModalAxisLock.Z);
                            evt.Use();
                            sceneView.Repaint();
                            break;
                        case KeyCode.G when !evt.control && !evt.alt && !evt.command:
                            // G during the move: Edge Slide (or Vertex Slide); during the slide: the move again (Docs/32).
                            string toward = _modal.Mode == ModalTransformMode.Slide ? "Back to Move" : "Edge Slide";
                            string refusal = _modal.ToggleSlide(evt.mousePosition);
                            if (refusal != null) KeyDisplay.Refused(toward, refusal); else KeyDisplay.Did(toward);
                            if (refusal != null && MeshEditorSession.IsActive) MeshEditorSession.Instance.ReportSelectStatus(refusal + ".");
                            evt.Use();
                            sceneView.Repaint();
                            break;
                        case KeyCode.E when _modal.Mode == ModalTransformMode.Slide:
                            KeyDisplay.Did("Slide: even");
                            _modal.ToggleSlideEven();
                            evt.Use();
                            sceneView.Repaint();
                            break;
                        case KeyCode.F when _modal.Mode == ModalTransformMode.Slide:
                            KeyDisplay.Did("Slide: flipped");
                            _modal.ToggleSlideFlipped();
                            evt.Use();
                            sceneView.Repaint();
                            break;
                        case KeyCode.Return:
                        case KeyCode.KeypadEnter:
                            KeyDisplay.Did("Confirm " + _modal.ModeName);
                            _modal.Confirm();
                            evt.Use();
                            sceneView.Repaint();
                            break;
                        case KeyCode.Escape:
                            KeyDisplay.Did("Cancel " + _modal.ModeName);
                            _modal.Cancel();
                            evt.Use();
                            sceneView.Repaint();
                            break;
                        default:
                            // Swallow all other keys so tool shortcuts don't fire
                            if (!IsModifierOnlyKey(evt.keyCode))
                                evt.Use();
                            break;
                    }
                    break;

                case EventType.ScrollWheel:
                    // Ctrl+Scroll adjusts the proportional-edit radius live during
                    // a modal transform (Blender-style). Other scrolls are swallowed
                    // so the viewport doesn't zoom while the modal is active.
                    if (evt.control && MeshEditorSession.IsActive
                        && MeshEditorSession.Instance.Proportional.Enabled)
                    {
                        _modal.AdjustProportionalRadius(sceneView, evt.delta.y);
                        evt.Use();
                        sceneView.Repaint();
                    }
                    else
                    {
                        evt.Use();
                    }
                    break;
            }
        }

        // A slide asked for from the menu: its callback runs outside the Scene view's GUI, where
        // nothing can be projected, so the slide starts at the view's next event (StartRequestedSlide).
        static int _requestedSlide;   // 0 none, 1 Edge Slide, 2 Vertex Slide
        static Vector2 _requestedSlideMouse;

        internal static void RequestSlide(Vector2 mousePos, bool vertexOnly)
        {
            _requestedSlide = vertexOnly ? 2 : 1;
            _requestedSlideMouse = mousePos;
            SceneView.RepaintAll();
        }

        /// <summary>The view's event after the menu's Slide item: begin the move and switch it to the slide at once.</summary>
        static void StartRequestedSlide(MeshEditorSession session, SceneView sceneView)
        {
            int kind = _requestedSlide;
            _requestedSlide = 0;
            if (kind == 0 || _modal.Active || !session.Selection.HasSelection) return;
            if (!_modal.Begin(session, ModalTransformMode.Move, _requestedSlideMouse)) return;
            string refusal = _modal.ToggleSlide(_requestedSlideMouse, vertexOnly: kind == 2);
            if (refusal != null)
            {
                _modal.Cancel();
                session.ReportSelectStatus(refusal + ".");
                return;
            }
            sceneView.wantsMouseMove = true;
            sceneView.Repaint();
        }

        /// <summary>Try to start a modal transform on double-tap of G/R/S.</summary>
        internal static bool TryBeginModalOnDoubleTap(MeshEditorSession session, SceneView sceneView, KeyCode key, Vector2 mousePos)
        {
            double now = EditorApplication.timeSinceStartup;
            bool doubleTap = key == _lastGRSKey && (now - _lastGRSTime) <= DoubleTapSeconds;
            _lastGRSKey = key;
            _lastGRSTime = now;

            if (!doubleTap) return false;
            if (!session.Selection.HasSelection) return false;

            ModalTransformMode mode = key == KeyCode.G ? ModalTransformMode.Move
                                    : key == KeyCode.R ? ModalTransformMode.Rotate
                                    : ModalTransformMode.Scale;
            if (_modal.Begin(session, mode, mousePos))
            {
                // The keys pressed: the second tap starts the move by mouse or typed value, not the Move tool again.
                KeyDisplay.Rename(_modal.ModeName + " by mouse or typed value");
                sceneView.wantsMouseMove = true;
                sceneView.Repaint();
                return true;
            }
            return false;
        }

        /// <summary>
        /// The vertex under the cursor as the session numbers it (welded, across every mesh): of the face under the
        /// cursor, the corner nearest it on screen, where its dot is drawn (the heatmap's hover rule). -1 off the mesh.
        /// The mesh is the one under the cursor, never the nearest vertex of another mesh (page 21, finding 41).
        /// </summary>
        internal static int VertexUnderCursor(MeshEditorSession session, Vector2 gui)
        {
            BVHHit hit = session.RaycastPicture(gui);
            Vector3[] drawn = session.Picture?.DisplayWelded;
            SurfaceTopology topology = session.EditSet?.Topology;
            if (!hit.Valid || drawn == null || topology == null || (uint)hit.TriangleIndex >= (uint)topology.TriangleCount) return -1;
            int found = -1;
            float best = float.MaxValue;
            for (int k = 0; k < 3; k++)
            {
                int w = topology.CornerVertex[3 * hit.TriangleIndex + k];
                if ((uint)w >= (uint)drawn.Length) continue;
                float d = (HandleUtility.WorldToGUIPoint(drawn[w]) - gui).sqrMagnitude;
                if (d < best) { best = d; found = w; }
            }
            return found;
        }

        /// <summary>The mesh a session vertex belongs to, and the vertex's number in that mesh's own groups.</summary>
        internal static MeshEditOwner OwnerOfVertex(MeshEditorSession session, int welded, out int local)
        {
            local = welded;
            EditableMeshData data = session.EditData;
            if (session.EditSet.Owners.Count <= 1) return session.EditSet.Owners[session.FocusedOwnerId];
            if (data?.WeldedOwners == null || (uint)welded >= (uint)data.WeldedOwners.Length) return null;
            MeshEditOwner owner = session.EditSet.Owners[data.WeldedOwners[welded]];
            local = welded - data.OwnerWeldedOffsets[owner.Id];
            return owner;
        }

        internal static void SampleWeightUnderCursor(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            session.EnsurePictureCurrent();
            int welded = VertexUnderCursor(session, evt.mousePosition);
            if (welded < 0) return;
            MeshEditOwner owner = OwnerOfVertex(session, welded, out int local);
            VertexGroup group = owner?.Groups?.ActiveGroup;
            if (group != null && (uint)local < (uint)group.Weights.Length) session.SculptBrush.TargetWeight = group.Weights[local];
        }

        // The last pick, so the same key on the same vertex steps to its next group (as the Weight Transfer viewer's click):
        // only while it is still the painted group in the same session; a row clicked in between starts again.
        static MeshEditorSession _pickedSession;
        static int _pickedOwner = -1, _pickedVertex = -1, _pickedRank;

        /// <summary>Weights under this are left out of a pick (the Weight Transfer viewer's own floor).</summary>
        const float PickFloor = 0.005f;

        /// <summary>
        /// Pick Group Under Cursor (D, 2026-11-25): paint the strongest bone or custom group of the vertex under the cursor,
        /// on the mesh under the cursor; the same key on the same vertex steps to the next strongest. Masks are left out.
        /// The pick follows Sync groups by name, focuses that mesh and opens the Bones list. Works with any tool, and with
        /// no group painted yet: it is the quick way to choose one.
        /// </summary>
        /// <summary>
        /// The bone and custom groups weighted at one vertex of a mesh, strongest first (a tie: the earlier row); masks
        /// and weights under <see cref="PickFloor"/> left out. What Pick Group Under Cursor steps through.
        /// </summary>
        internal static List<int> GroupsAtVertex(VertexGroupCollection collection, int local)
        {
            var ranked = new List<int>();
            List<VertexGroup> groups = collection?.Groups;
            if (groups == null || local < 0) return ranked;
            for (int i = 0; i < groups.Count; i++)
            {
                VertexGroup g = groups[i];
                if (g == null || g.Type == VertexGroupType.Mask || (uint)local >= (uint)g.Weights.Length || g.Weights[local] < PickFloor) continue;
                ranked.Add(i);
            }
            ranked.Sort((a, b) => groups[b].Weights[local] != groups[a].Weights[local]
                ? groups[b].Weights[local].CompareTo(groups[a].Weights[local]) : a.CompareTo(b));
            return ranked;
        }

        internal static void PickGroupUnderCursor(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            session.EnsurePictureCurrent();
            int welded = VertexUnderCursor(session, evt.mousePosition);
            int local = -1;
            MeshEditOwner owner = welded >= 0 ? OwnerOfVertex(session, welded, out local) : null;
            if (owner?.Groups == null) { session.ReportSelectStatus("Pick group: no mesh under the cursor."); return; }
            string meshName = owner.Renderer != null ? owner.Renderer.name : "this mesh";
            List<VertexGroup> groups = owner.Groups.Groups;
            List<int> ranked = GroupsAtVertex(owner.Groups, local);
            if (ranked.Count == 0) { session.ReportSelectStatus($"Pick group: no bone weights here on {meshName}."); return; }
            bool again = _pickedSession == session && owner.Id == _pickedOwner && welded == _pickedVertex
                         && _pickedRank < ranked.Count && owner.Groups.ActiveIndex == ranked[_pickedRank];
            _pickedRank = again ? (_pickedRank + 1) % ranked.Count : 0;
            _pickedSession = session;
            _pickedOwner = owner.Id;
            _pickedVertex = welded;
            int index = ranked[_pickedRank];
            if (owner.Id != session.FocusedOwnerId) session.FocusOwner(owner.Id);
            // One list (Docs/50): the picked group's row, on every mesh that has that bone.
            if (session.UsesOneGroupList) session.ChooseInOneList(owner.Id, index, exact: true);
            else session.SetActiveGroup(owner.Id, index);
            session.RequestBonesView = true;
            // The window scrolls the picked row into view (the owner's pick S-6, page 50).
            session.RequestReveal(owner.Id, paintedRow: true);
            VertexGroup picked = groups[index];
            session.ReportSelectStatus($"Painting {picked.Name} ({picked.Weights[local]:0.00}) on {meshName}");
            sceneView?.Repaint();
        }

        /// <summary>
        /// Show Mesh in List (Shift+D, the owner 2026-11-26): focus the mesh under the cursor, and the window opens its
        /// heading and its list and scrolls to it. The view (Blendshapes, Bones, Masks) stays as it is.
        /// </summary>
        internal static void ShowMeshInList(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            session.EnsurePictureCurrent();
            int welded = VertexUnderCursor(session, evt.mousePosition);
            MeshEditOwner owner = welded >= 0 ? OwnerOfVertex(session, welded, out _) : null;
            if (owner == null) { session.ReportSelectStatus("Show mesh: no mesh under the cursor."); return; }
            if (owner.Id != session.FocusedOwnerId) session.FocusOwner(owner.Id);
            session.RequestReveal(owner.Id, paintedRow: false);
            session.ReportSelectStatus($"Showing {(owner.Renderer != null ? owner.Renderer.name : "this mesh")} in the list.");
            sceneView?.Repaint();
        }

        internal static void ResetTargetWeight(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            session.SculptBrush.TargetWeight = 1f;
            SceneView.RepaintAll();
        }

        // ────────────────────────────────────────────────
        // Proportional Edit Adjust Overlay
        // ────────────────────────────────────────────────

        static readonly Color _propAdjustColor = new Color(0.9f, 0.9f, 0.9f, 0.8f);

        static void DrawProportionalAdjustOverlay(MeshEditorSession session, SceneView sceneView)
        {
            var prop = session.Proportional;
            if (!prop.IsAdjusting) return;

            Handles.BeginGUI();

            Vector2 center = prop.AdjustCenter;
            float screenRadius = prop.Radius * 200f;
            string label = $"Prop. Radius: {prop.Radius:F3}";

            // Draw circle
            Handles.color = _propAdjustColor;
            int segments = 64;
            Vector3 prev = new Vector3(center.x + screenRadius, center.y, 0);
            for (int i = 1; i <= segments; i++)
            {
                float angle = (float)i / segments * Mathf.PI * 2f;
                Vector3 next = new Vector3(
                    center.x + Mathf.Cos(angle) * screenRadius,
                    center.y + Mathf.Sin(angle) * screenRadius, 0);
                Handles.DrawLine(prev, next);
                prev = next;
            }

            // Label
            GUIStyle style = new GUIStyle(EditorStyles.boldLabel);
            style.normal.textColor = _propAdjustColor;
            style.alignment = TextAnchor.MiddleCenter;
            Rect labelRect = new Rect(center.x - 100, center.y - 30, 200, 20);
            GUI.Label(labelRect, label, style);

            Handles.EndGUI();
        }

        static void UpdateSculptHover(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            if (session.SculptBrush.IsAdjusting) return; // don't update hover during adjust

            Vector2 mousePos = evt.mousePosition;
            var data = session.EditData;
            // Also require live DisplayPositions: UseDisplayPositions can stay
            // true after SkinnedDisplay.Clear nulls the array (e.g. when skinned
            // display is toggled off while a composite preview is active) — in
            // that window the surface-normal lookup below would NRE on null.
            bool useDisp = session.UseDisplayPositions && data.HasDisplayPositions;

            // The same raycast a press makes (session.RaycastPicture), so the ring is drawn where
            // the press will land. Only the normal is the hover's own.
            BVHHit hit = session.RaycastPicture(mousePos);
            _sculptHitValid = hit.Valid;
            _sculptHitWelded = -1;
            if (hit.Valid)
            {
                _sculptHitLocalPos = hit.ClosestPoint;
                if ((uint)hit.NearestVertexOriginal < (uint)data.Weld.OriginalToWelded.Length)
                    _sculptHitWelded = data.Weld.OriginalToWelded[hit.NearestVertexOriginal];
                int ti = hit.TriangleIndex * 3;
                if (useDisp)
                {
                    _sculptHitWorldPos = hit.DisplayWorldPoint;   // the posed (or composited) surface, world space
                    Vector3 a = data.DisplayPositions[data.Triangles[ti]];
                    Vector3 b = data.DisplayPositions[data.Triangles[ti + 1]];
                    Vector3 c = data.DisplayPositions[data.Triangles[ti + 2]];
                    _sculptHitNormal = Vector3.Cross(b - a, c - a).normalized;
                }
                else
                {
                    _sculptHitWorldPos = data.LocalToWorld.MultiplyPoint3x4(hit.ClosestPoint);
                    Vector3 a = data.Positions[data.Triangles[ti]];
                    Vector3 b = data.Positions[data.Triangles[ti + 1]];
                    Vector3 c = data.Positions[data.Triangles[ti + 2]];
                    Vector3 localNormal = Vector3.Cross(b - a, c - a).normalized;
                    _sculptHitNormal = data.LocalToWorld.MultiplyVector(localNormal).normalized;
                }
            }

            if (evt.type != EventType.Repaint)
                sceneView.Repaint();
        }

    }
}
