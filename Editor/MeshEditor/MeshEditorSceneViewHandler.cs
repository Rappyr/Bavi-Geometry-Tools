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
    /// <summary>
    /// Main SceneView handler. Registers for SceneView.duringSceneGui,
    /// dispatches input to the active tool, and renders all overlays.
    /// </summary>
    [InitializeOnLoad]
    public static partial class MeshEditorSceneViewHandler
    {
        // Tool instances
        static BoxSelectTool _boxSelect = new BoxSelectTool();
        static CircleSelectTool _circleSelect = new CircleSelectTool();
        static MoveVertexTool _moveTool = new MoveVertexTool();
        static RotateVertexTool _rotateTool = new RotateVertexTool();
        static ScaleVertexTool _scaleTool = new ScaleVertexTool();
        static GrabBrushTool _grabBrush = new GrabBrushTool();
        static ElasticGrabBrushTool _elasticGrabBrush = new ElasticGrabBrushTool();
        static SpatialSmoothBrushTool _smoothBrush = new SpatialSmoothBrushTool();
        static EraseBrushTool _eraseChangesBrush = new EraseBrushTool(EraseMode.Changes);
        static EraseBrushTool _eraseBlendshapeBrush = new EraseBrushTool(EraseMode.Blendshape);
        static WeightPaintBrushTool _wpDraw = new WeightPaintBrushTool(WeightPaintMode.Draw);
        static WeightPaintBrushTool _wpSmooth = new WeightPaintBrushTool(WeightPaintMode.Smooth);
        static WeightPaintBrushTool _wpAverage = new WeightPaintBrushTool(WeightPaintMode.Average);
        static WeightPaintBrushTool _wpSmoothAll = new WeightPaintBrushTool(WeightPaintMode.SmoothAll);
        static WeightPaintBrushTool _wpRestore = new WeightPaintBrushTool(WeightPaintMode.Restore);
        static GradientFillTool _gradientFill = new GradientFillTool();
        static LineFillTool _lineFill = new LineFillTool();
        static FloodFillTool _floodFill = new FloodFillTool();

        // Blender-style modal transform state (double-tap G/R/S).
        static ModalTransformState _modal = new ModalTransformState();
        static KeyCode _lastGRSKey;
        static double _lastGRSTime;
        const double DoubleTapSeconds = 0.3;

        // Sculpt brush hover data (updated each frame for visual preview)
        static Vector3 _sculptHitWorldPos;
        static Vector3 _sculptHitNormal;
        static Vector3 _sculptHitLocalPos;
        static bool _sculptHitValid;
        static int _sculptHitWelded = -1;

        // Track sculpt drag state for deferring display updates
        static bool _sculptDragging;

        // Right-click context menu tracking
        static Vector2 _rmbDownPos;
        static bool _rmbTracking;

        // Cached styles for overlay UI
        static GUIStyle _whiteMiniStyle;
        static GUIStyle _helpBtnStyle;

        enum ShortcutPanelAnchor
        {
            Center,
            Side,
        }

        // Shortcut / welcome panel state
        static bool _showShortcutPanel;
        static ShortcutPanelAnchor _shortcutPanelAnchor = ShortcutPanelAnchor.Side;
        // Rect of the "Customize Shortcuts…" button inside the help panel. Captured during
        // draw and consumed early in OnToolGUI so tools don't swallow the click before
        // the button's own handler runs. Empty when panel is hidden.
        static Rect _customizeBtnRect;
        static Rect _closeBtnRect;
        static Rect _dockBtnRect;
        // The whole panel as last drawn, and how far it scrolls: the early test takes the wheel and the
        // clicks over it (2.0.90). Empty when the panel is hidden.
        static Rect _panelRect;
        static float _panelScrollMax;
        static bool _welcomeChecked;

        // Versioned pref key — bump the suffix when the welcome card content
        // changes materially so returning users see the updated version once.
        // v4 (2.0.90): the help panel became a key table read from the bindings.
        const string _welcomePrefKey = "BMeshEditor_HasSeenWelcome_v4";

        // Panel styles (lazy-initialized)
        static GUIStyle _panelTitleStyle;
        static GUIStyle _panelLabelStyle;
        static GUIStyle _panelKeyStyle;
        static GUIStyle _panelHeaderStyle;
        static GUIStyle _panelTipStyle;

        // Scroll position for shortcut panel when window is small
        static Vector2 _panelScrollPos;

        /// <summary>The Help pill's place: the bottom-right row, above the status bar's right end (2.0.90: one rect for the drawing and the early click test).</summary>
        internal static Rect HelpButtonRect(SceneView sceneView)
        {
            const float barHeight = 24f;
            float barY = sceneView.position.height - barHeight - 25f;
            return new Rect(sceneView.position.width - HelpButtonWidth - HelpButtonMargin, barY - 20f - 4f, HelpButtonWidth, 20f);
        }

        /// <summary>Whether the help panel is open (the Help pill is drawn blue then).</summary>
        internal static bool ShortcutPanelShown => _showShortcutPanel;

        // Test seams for the keys' tests (ShortcutCoverageTests): Circle Select, whose radius a key adjusts,
        // and the slide a key asked for (0 none, 1 Edge Slide, 2 Vertex Slide).
        internal static CircleSelectTool CircleSelectForTests => _circleSelect;
        internal static int PendingSlide { get => _requestedSlide; set => _requestedSlide = value; }
        /// <summary>A brush or paint stroke held (set at the press, cleared at the release); a test sets it in place of a mouse.</summary>
        internal static bool StrokeHeldForTests { get => _sculptDragging; set => _sculptDragging = value; }
        /// <summary>Whether a field is being typed in (Unity's EditorGUIUtility.editingTextField); tests set it and set it back.</summary>
        internal static System.Func<bool> EditingTextProbe = () => EditorGUIUtility.editingTextField;

        /// <summary>Toggle the shortcut/help panel from external code (e.g. toolbar button).</summary>
        public static void ToggleShortcutPanel()
        {
            if (_showShortcutPanel)
                CloseShortcutPanel();
            else
                OpenShortcutPanel(ShortcutPanelAnchor.Side);

            SceneView.RepaintAll();
        }

        static void OpenShortcutPanel(ShortcutPanelAnchor anchor)
        {
            _shortcutPanelAnchor = anchor;
            _showShortcutPanel = true;
            _panelScrollPos = Vector2.zero;
        }

        static void CloseShortcutPanel()
        {
            _showShortcutPanel = false;
            _panelScrollPos = Vector2.zero;
            _customizeBtnRect = Rect.zero;
            _closeBtnRect = Rect.zero;
            _dockBtnRect = Rect.zero;
            _panelRect = Rect.zero;
        }

        static void ToggleShortcutPanelAnchor()
        {
            _shortcutPanelAnchor = _shortcutPanelAnchor == ShortcutPanelAnchor.Center
                ? ShortcutPanelAnchor.Side
                : ShortcutPanelAnchor.Center;
            _panelScrollPos = Vector2.zero;
        }

        /// <summary>
        /// Cancel any in-progress drag on all tools.
        /// Called on focus loss (Alt+Tab), mouse leaving the window, and session enter
        /// to ensure no stale drag state persists.
        /// </summary>
        public static void CancelAllDrags() { CancelOwnerWeightDrags(true);
            _boxSelect.CancelDrag();
            _circleSelect.CancelDrag();
            _moveTool.CancelDrag();
            _rotateTool.CancelDrag();
            _scaleTool.CancelDrag();
            _grabBrush.CancelDrag();
            _elasticGrabBrush.CancelDrag();
            _smoothBrush.CancelDrag();
            _eraseChangesBrush.CancelDrag();
            _eraseBlendshapeBrush.CancelDrag();
            CancelSingleMeshWeightBrushes();
            _gradientFill.CancelDrag();
            _lineFill.CancelDrag();
            SettleAddedGroups();
            _sculptDragging = false;
            if (_modal.Active) _modal.Cancel();
            // Clear proportional rebuild suspension if a selection drag was force-cancelled.
            if (MeshEditorSession.IsActive)
                MeshEditorSession.Instance.Proportional.SuspendRebuild = false;
        }

        /// <summary>
        /// Cancel all drags except LineFillTool. Used on MouseLeaveWindow so
        /// LineFillTool's persistent placed-point state survives mouse-leave.
        /// </summary>
        static void CancelAllDragsExceptLineFill() { CancelOwnerWeightDrags(false);
            _boxSelect.CancelDrag();
            _circleSelect.CancelDrag();
            _moveTool.CancelDrag();
            _rotateTool.CancelDrag();
            _scaleTool.CancelDrag();
            _grabBrush.CancelDrag();
            _elasticGrabBrush.CancelDrag();
            _smoothBrush.CancelDrag();
            _eraseChangesBrush.CancelDrag();
            _eraseBlendshapeBrush.CancelDrag();
            CancelSingleMeshWeightBrushes();
            _gradientFill.CancelDrag();
            SettleAddedGroups();
            _sculptDragging = false;
            if (_modal.Active) _modal.Cancel();
            if (MeshEditorSession.IsActive)
                MeshEditorSession.Instance.Proportional.SuspendRebuild = false;
        }

        /// <summary>
        /// The single-mesh weight brushes' part of both cancels. A cancelled stroke keeps what it
        /// painted, so each brush ends its stroke as its release would and commits what it wrote
        /// into the active session (Q4: a cancelled Smooth All under a mask group used to leave the
        /// skin the save writes on the old weights, unmarked). With several meshes
        /// CancelOwnerWeightDrags marks the skin for the same reason. After the session has ended
        /// (Exit runs this with none active) the strokes are only forgotten.
        /// </summary>
        static void CancelSingleMeshWeightBrushes()
        {
            MeshEditorSession session = MeshEditorSession.IsActive ? MeshEditorSession.Instance : null;
            _wpDraw.CancelDrag(session);
            _wpSmooth.CancelDrag(session);
            _wpAverage.CancelDrag(session);
            _wpSmoothAll.CancelDrag(session);
            _wpRestore.CancelDrag(session);
        }

        /// <summary>
        /// A single mesh's weight tool is running its press now: an undo step it records is the one its added groups go on
        /// (MissingBoneGroups.StepRecorded), not one a window command records between a line's clicks.
        /// </summary>
        internal static bool InSingleMeshWeightTool { get; private set; }

        /// <summary>True from the first Scene view event of a session until its tools are released after it.</summary>
        static bool _toolsHoldSession;

        /// <summary>
        /// The session has ended: cancel every drag and give back what the static tools and the
        /// shared pieces keep between strokes, once (page 22, "Lifecycle"). It runs from
        /// MeshEditorSession.Exit (the Ended event, subscribed below), so it never waits for a
        /// Scene view event. While a session is active it does nothing.
        ///
        /// | Given back | What it kept |
        /// |---|---|
        /// | The modal transform (`ModalTransformState.Drop`) | Its drag cache and its copy of the picture (1 MB on 1x80k, 4.8 MB on 5x80k) |
        /// | The Move, Rotate and Scale gizmos' caches (`DropCache`) | Lists and arrays sized by the last drag |
        /// | The Grab and Elastic Grab strokes (`DropBuffers`) | Footprints, parts and affected lists sized by the last stroke's reach |
        /// | The multi-mesh weight tools (`_ownerWeightTools`, `_weightOwnersSession`) | The ended session itself, and each mesh's brushes |
        /// | `FootprintMeasure.DropPools` | The walk's and the queries' pools, sized by the largest session, and the last picture |
        /// | `TransformReach.DropPool`, `ProportionalTint.DropPools`, `VertexRenderer.DropTintCache` | Lists and dictionaries sized by the last proportional field |
        /// | Every tool's `CancelDrag` (`CancelAllDrags`) | The tick brushes' and weight brushes' buffers |
        ///
        /// A tool or shared piece that keeps a buffer or a session in a static outside a drag adds
        /// itself here.
        /// </summary>
        internal static void DropToolsAfterSession()
        {
            if (MeshEditorSession.IsActive) return;
            DropTools();
        }

        /// <summary>
        /// The running session is being replaced by another of the same chain (a topology
        /// operation, or Ctrl+Z and Ctrl+Y across one, Docs/24): the same list as after a session,
        /// run at once, since a session is active on both sides of the switch.
        /// </summary>
        internal static void DropToolsForSwitch() => DropTools();

        /// <summary>
        /// What a topology operation would interrupt right now, in plain words, or null: a modal
        /// transform (G, R or S) or a drag of a brush or a gizmo (Docs/24, step 1).
        /// </summary>
        internal static string TopologyBusyReason()
        {
            if (_modal.Active) return "a move, rotate or scale is running";
            if (_sculptDragging || _moveTool.IsDragging || _rotateTool.IsDragging || _scaleTool.IsDragging)
                return "a stroke is running";
            return null;
        }

        static void DropTools()
        {
            // First, so CancelAllDrags finds no transform running: one still running would be
            // cancelled into the ended session's data (see ModalTransformState.Drop).
            _modal.Drop();
            CancelAllDrags();
            _moveTool.DropCache();
            _rotateTool.DropCache();
            _scaleTool.DropCache();
            _grabBrush.DropBuffers();
            _elasticGrabBrush.DropBuffers();
            _ownerWeightTools.Clear();
            _weightOwnersSession = null;
            FootprintMeasure.DropPools();
            TransformReach.DropPool();
            ProportionalTint.DropPools();
            VertexRenderer.DropTintCache();
            _toolsHoldSession = false;
        }

        static MeshEditorSceneViewHandler()
        {
            SceneView.duringSceneGui += OnSceneGUI;
            EditorApplication.hierarchyWindowItemOnGUI += OnHierarchyGUI;
            MeshEditorSession.Ended += DropToolsAfterSession;
            MeshEditorSession.Ended += KeyDisplay.Clear;
            MeshEditorSession.Switching += DropToolsForSwitch;
        }

        static void OnSceneGUI(SceneView sceneView)
        {
            // The keys pressed (2.0.102): what is pressed before the handler, what it did after.
            bool editing = MeshEditorSession.IsActive;
            if (editing) KeyDisplay.BeginEvent(Event.current);
            try
            {
                // View > Debug > Measure Repaint Cost times each event and each layer (RepaintCost);
                // off, this is one flag test.
                if (!RepaintCost.Recording) OnSceneGUIEvent(sceneView);
                else
                {
                    EventType type = Event.current.type;
                    RepaintCost.BeginEvent();
                    try { OnSceneGUIEvent(sceneView); }
                    finally { RepaintCost.EndEvent(type); }
                }
                // An F nothing above used (a move was running) is still the session's, never Frame Selected (2.1.0).
                if (MeshEditorSession.IsActive) SceneKeyFocus.TakeLeftoverF(Event.current);
                // The session ended in this event (Tab or Esc: Exit and Save, with its review): the rest of the Scene view's
                // GUI is skipped for it. Unity 6's move tool, drawn next, threw "Value cannot be null. Parameter name:
                // camera" after the review (the owner's Unity 6 log, 2026-11-20). ExitGUI is what Unity asks for after a
                // modal window in a GUI pass.
                if (editing && !MeshEditorSession.IsActive && Event.current != null
                    && Event.current.type != EventType.Repaint && Event.current.type != EventType.Layout)
                    GUIUtility.ExitGUI();
            }
            finally
            {
                // Also when a key's popup (P, Shift+X) ended the GUI pass by throwing ExitGUI (a review, 2.0.102).
                if (editing && MeshEditorSession.IsActive) KeyDisplay.EndEvent(MeshEditorSession.Instance, Event.current);
            }
        }

        static void OnSceneGUIEvent(SceneView sceneView)
        {
            Event evt = Event.current;

            // TAB to enter edit mode when no session is active
            if (!MeshEditorSession.IsActive)
            {
                // Restore Unity's native gizmo visibility when not editing
                UnityEditor.Tools.hidden = false;

                // The tools are static and keep per-stroke buffers sized by the mesh (the
                // tick brushes' press copies are megabytes on a 5 x 80k session). Exit gives them
                // back already (MeshEditorSession.Ended); this is only a backstop, and does
                // nothing once they are given back.
                if (_toolsHoldSession) DropToolsAfterSession();

                HandleEntryTab(evt, sceneView);
                return;
            }

            var session = MeshEditorSession.Instance;
            _toolsHoldSession = true;
            // F reaches the session wherever the keyboard is (2.1.0, SceneKeyFocus).
            SceneKeyFocus.Watch(sceneView, evt);
            // Unity 6's right-click menu stays shut during a session (2026-11-20; nothing in 2022).
            if (evt.rawType == EventType.MouseUp && evt.button == 1) SceneKeyFocus.HoldOffSceneMenu(sceneView);
            // Hidden elements changed by an undo or redo: picking and the renderers follow (Docs/30).
            session.SyncHiddenState();

            // A left press that is not a double-click's second forgets the last click, before anything takes it
            // (a G/R/S confirm, the overlay's buttons, a gizmo): only the click paths note a press again, so a
            // double-click never takes back a step from before its first press (2.0.111, a review).
            if (evt.type == EventType.MouseDown && evt.button == 0 && !MeshEditorSession.IsLoopClickCount(evt.clickCount))
                session.ForgetClick();

            // Unity's Delete, before anything else sees it (the experience review of 2026-10-10).
            if (HandleUnityDelete(session, evt)) return;
            // Unity's Frame Selected (and Lock View, Find) as a command: read as the session's F key (2026-11-20).
            if (TakeUnityFrameCommands(sceneView, evt)) return;

            // Cancel any in-progress drag when the mouse leaves the SceneView window.
            // EventType.Ignore can fire spuriously during normal editor panel repaints
            // and should NOT cancel drags — only genuine mouse-leave is reliable.
            // LineFillTool maintains persistent state (placed points) that must survive
            // mouse-leave — only cancel its transient drag target, not the whole tool.
            if (evt.type == EventType.MouseLeaveWindow)
            {
                CancelAllDragsExceptLineFill();
                _lineFill.CancelMouseLeave();
                return;
            }

            // Hide Unity's built-in tool gizmo while editing
            if (session.HideUnityGizmo)
                UnityEditor.Tools.hidden = true;

            // Handle keyboard shortcuts
            HandleKeyboardShortcuts(session, sceneView, evt);

            // Session may have been closed by Escape key
            if (!MeshEditorSession.IsActive) return;

            // Handle undo/redo shortcuts
            if (evt.type == EventType.KeyDown && evt.control)
            {
                if (evt.keyCode == KeyCode.Z && !evt.shift)
                {
                    KeyDisplay.Did("Undo");
                    if (session.TryUndoLatestAction())
                        evt.Use();
                }
                else if ((evt.keyCode == KeyCode.Z && evt.shift) || evt.keyCode == KeyCode.Y)
                {
                    KeyDisplay.Did("Redo");
                    if (session.TryRedoLatestAction())
                        evt.Use();
                }
            }

            // ─── Rendering (draw before tool dispatch so gizmos render on top) ───
            if (evt.type == EventType.Repaint)
            {
                // Guard against destroyed renderer/mesh during rapid scene operations
                if (session.ActiveRenderer == null || session.ActiveMesh == null)
                    return;

                // Enforce all blendshape weights to 0 during edit mode.
                // Deltas for the active shape are baked into EditData.Positions, so any
                // non-zero SMR weight would double-apply the blendshape visually.
                if (session.ActiveRenderer is SkinnedMeshRenderer smrSync)
                {
                    for (int i = 0; i < session.ActiveMesh.blendShapeCount; i++)
                    {
                        if (smrSync.GetBlendShapeWeight(i) != 0f)
                            smrSync.SetBlendShapeWeight(i, 0f);
                    }
                }

                // Update skinned display if enabled.
                // Defer mesh-version updates during active sculpt drag OR transform
                // drag (G/R/S handles + modal G/R/S) to avoid expensive per-frame
                // CPU skinning + BVH rebuild. Bone changes still apply immediately.
                // Display refreshes on mouse-up.
                bool anyDragging = _sculptDragging
                                || _moveTool.IsDragging
                                || _rotateTool.IsDragging
                                || _scaleTool.IsDragging
                                || _modal.Active;
                session.ToolDragActive = anyDragging;

                // Phase G: poll VertexGroups.WeightsVersion so any mask-painting tool
                // (brush, gradient, fill, smooth, copy, etc.) causes the display
                // composite to refresh, not just the brush MouseUp path.
                session.PollVertexGroupsForCompositeRefresh();

                // The picture: the edit frame (rootBone + bindpose for a skinned mesh, so an
                // armature rotated e.g. X=-90° is accounted for), then the skinned display or the
                // multi-mesh assembly. The one writer; it marks the dots dirty when it rewrote them.
                RepaintCost.BeginLayer();
                long refreshStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                int pictureBefore = session.Picture.Version;
                session.RefreshPicture(force: false, dragging: anyDragging, view: sceneView.GetInstanceID());
                RepaintCost.EndLayer(RepaintCost.Picture);

                // The proportional field, after the picture, so it is measured in this frame's
                // (never during a drag: the drag's cache governs then).
                RepaintCost.BeginLayer();
                session.UpdateProportionalField();
                RepaintCost.EndLayer(RepaintCost.Field);

                bool useDisp = session.UseDisplayPositions;

                // The GPU overlay (Docs/23): bring its buffers up to date with this frame's
                // picture and selection, and draw the session's own depth when only the edited
                // meshes hide the overlay. The old paths below are the fallback where the GPU
                // cannot run it, and the owner's comparison switches.
                RepaintCost.BeginLayer();
                bool overlay = session.Overlay != null && session.Overlay.BeginFrame(session, sceneView);
                RepaintCost.EndLayer(RepaintCost.OverlaySync);
                // A drag frame that redrew the picture: what that cost in all (the skinning, the
                // upload), for the posed display's drag throttle (ROADMAP O6).
                if (anyDragging && session.Picture.Version != pictureBefore)
                    SkinnedDisplayProvider.ObservedDragRefreshCost =
                        (System.Diagnostics.Stopwatch.GetTimestamp() - refreshStarted) / (double)System.Diagnostics.Stopwatch.Frequency;

                // Layer 0: while elements are hidden, the visible faces as a plain surface (their
                // renderers are off; Docs/30), then the group weights shaded across the faces.
                RepaintCost.BeginLayer();
                if (overlay) session.Overlay.DrawSurface(session, sceneView);
                if (overlay) session.Overlay.DrawWeightFaces(session, sceneView);
                if (overlay) session.Overlay.DrawDisplacement(session, sceneView);
                RepaintCost.EndLayer(RepaintCost.WeightFaces);

                // Layer 1: Wireframe
                RepaintCost.BeginLayer();
                if (session.ShowWireframe && (!overlay || !session.Overlay.DrawWireframe(session, sceneView)))
                    WireframeRenderer.Draw(session.EditData, session.XRayMode, useDisp);
                RepaintCost.EndLayer(RepaintCost.Wire);

                // Layer 2: the selected faces and edges (vertex mode too: a face whose corners are
                // all selected, an edge whose ends are).
                RepaintCost.BeginLayer();
                if (overlay) session.Overlay.DrawSelection(session, sceneView);
                RepaintCost.EndLayer(RepaintCost.Selection);

                // Layer 3: Clipping highlight
                RepaintCost.BeginLayer();
                ClippingHighlighter.Draw(session);
                RepaintCost.EndLayer(RepaintCost.Clipping);

                // Layer 4: Vertex dots
                RepaintCost.BeginLayer();
                if (!overlay || !session.Overlay.DrawDots(session, sceneView))
                {
                    if (session.ShowMirrorDebug)
                        VertexRenderer.DrawMirrorDebug(session, sceneView, useDisp);
                    else if (session.GPURenderer != null)
                        session.GPURenderer.Draw(session, sceneView, useDisp);
                    else
                        VertexRenderer.Draw(session, sceneView, useDisp);
                }
                RepaintCost.EndLayer(RepaintCost.Dots);

                // Layer 4: Proportional radius ring
                RepaintCost.BeginLayer();
                ProportionalRadiusRenderer.Draw(session);
                RepaintCost.EndLayer(RepaintCost.Rings);

                // Layer 5: Shared sculpt brush cursor for tools that actually use the shared radius.
                RepaintCost.BeginLayer();
                if (ShouldDrawSculptBrushCursor(session.ActiveTool))
                    SculptBrushRenderer.Draw(session, sceneView, _sculptHitWorldPos, _sculptHitNormal, _sculptHitLocalPos, _sculptHitValid,
                        BrushReachRadius(session), _sculptHitWelded);
                RepaintCost.EndLayer(RepaintCost.Brush);
            }

            // Update sculpt brush hover raycast (for brush preview)
            if (ShouldDrawSculptBrushCursor(session.ActiveTool) &&
                (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag || evt.type == EventType.Repaint))
            {
                bool repaint = evt.type == EventType.Repaint;
                if (repaint) RepaintCost.BeginLayer();
                UpdateSculptHover(session, sceneView, evt);
                if (repaint) RepaintCost.EndLayer(RepaintCost.Hover);
            }

            // A left click while the brush size, strength or target is adjusted (F, Shift+F, Ctrl+F)
            // confirms it here, wherever it lands, before any tool sees the click (ConfirmsBrushAdjust).
            if (evt.type == EventType.MouseDown && evt.button == 0 && ConfirmsBrushAdjust(session))
            {
                evt.Use();
                sceneView.Repaint();
                return;
            }

            // Track sculpt drag state for deferring display updates
            if (IsSculptTool(session.ActiveTool) && evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                _sculptDragging = true;
                // Set on the press, not on the next repaint: the first drag event arrives first.
                session.ToolDragActive = true;
            }
            if (evt.type == EventType.MouseUp && evt.button == 0)
            {
                _sculptDragging = false;
                session.ToolDragActive = false;
            }

            // Early hit-test for the asymmetry pill's View/Hide button. Mirrors the
            // Help-button hit-test pattern further down: consumes the click before
            // tool dispatch or the proportional radius-adjust block can eat it.
            // Without this, enabling proportional editing + moving vertices made
            // the button unresponsive (the Move tool's hot control or the
            // IsAdjusting evt.Use() + return swallowed the click).
            // The guessed-faces tip's button (Docs/29), taken early for the same reason.
            if (evt.type == EventType.MouseDown && evt.button == 0
                && GuessedFacesButtonRect.width > 0 && GuessedFacesButtonRect.Contains(evt.mousePosition))
            {
                PressGuessedFacesTip(session);
                evt.Use();
                sceneView.Repaint();
                return;
            }
            // The hidden pill's Reveal (Docs/30), the same way.
            if (evt.type == EventType.MouseDown && evt.button == 0
                && RevealButtonRect.width > 0 && RevealButtonRect.Contains(evt.mousePosition))
            {
                session.ReportSelectStatus(session.Reveal() + ".");
                evt.Use();
                sceneView.Repaint();
                return;
            }

            // The symmetry pill's View, Pose and Restore (2.0.85), the same way.
            if (evt.type == EventType.MouseDown && evt.button == 0
                && _asymViewBtnRect.width > 0 && _asymViewBtnRect.Contains(evt.mousePosition))
            {
                PressSymmetryPillView(session);
                evt.Use();
                sceneView.Repaint();
                return;
            }
            if (evt.type == EventType.MouseDown && evt.button == 0
                && _asymPoseBtnRect.width > 0 && _asymPoseBtnRect.Contains(evt.mousePosition))
            {
                Rect button = _asymPoseBtnRect;
                evt.Use();
                PressSymmetryPillPose(button);
                sceneView.Repaint();
                return;
            }
            if (evt.type == EventType.MouseDown && evt.button == 0
                && _asymRestoreBtnRect.width > 0 && _asymRestoreBtnRect.Contains(evt.mousePosition))
            {
                PressSymmetryPillRestore(session);
                evt.Use();
                sceneView.Repaint();
                return;
            }

            // Proportional edit interactive radius adjust (F key — mirrors sculpt brush UX)
            if (session.Proportional.IsAdjusting)
            {
                if (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag)
                {
                    session.Proportional.UpdateAdjust(evt.mousePosition);
                    evt.Use();
                    sceneView.Repaint();
                }
                else if (evt.type == EventType.MouseDown && evt.button == 0)
                {
                    session.Proportional.EndAdjust();
                    evt.Use();
                }
                // Its keys (F or Enter sets, Esc cancels) were taken by RouteToInProgress already.
                // Block all other input while adjusting
                if (evt.type != EventType.Repaint && evt.type != EventType.Layout)
                {
                    evt.Use();
                    return;
                }
            }

            // The help panel takes the wheel and the clicks over it, so they neither zoom the view nor reach
            // a tool under it (2.0.90). Its footer buttons are tested below.
            if (_showShortcutPanel && _panelRect.Contains(evt.mousePosition) && !_modal.Active)
            {
                if (evt.type == EventType.ScrollWheel)
                {
                    _panelScrollPos.y = Mathf.Clamp(_panelScrollPos.y + evt.delta.y * 16f, 0f, _panelScrollMax);
                    evt.Use();
                    sceneView.Repaint();
                }
                else if ((evt.type == EventType.MouseDown || evt.type == EventType.MouseDrag || evt.type == EventType.MouseUp)
                         && !_closeBtnRect.Contains(evt.mousePosition) && !_dockBtnRect.Contains(evt.mousePosition)
                         && !_customizeBtnRect.Contains(evt.mousePosition) && !HelpButtonRect(sceneView).Contains(evt.mousePosition))
                {
                    evt.Use();
                }
            }

            // Early Help-button hit-test: consume the click before tools see it
            if (evt.type == EventType.MouseDown && evt.button == 0 && !_modal.Active)
            {
                Rect hb = HelpButtonRect(sceneView);
                if (hb.Contains(evt.mousePosition))
                {
                    if (_showShortcutPanel)
                        CloseShortcutPanel();
                    else
                        OpenShortcutPanel(ShortcutPanelAnchor.Side);

                    evt.Use();
                    sceneView.Repaint();
                }
                else if (_showShortcutPanel && _closeBtnRect.width > 0
                    && _closeBtnRect.Contains(evt.mousePosition))
                {
                    CloseShortcutPanel();
                    evt.Use();
                    sceneView.Repaint();
                }
                else if (_showShortcutPanel && _dockBtnRect.width > 0
                    && _dockBtnRect.Contains(evt.mousePosition))
                {
                    ToggleShortcutPanelAnchor();
                    evt.Use();
                    sceneView.Repaint();
                }
                // Customize Shortcuts button inside the help panel. Handled early so
                // tool dispatch doesn't consume the click before the button sees it.
                else if (_showShortcutPanel && _customizeBtnRect.width > 0
                    && _customizeBtnRect.Contains(evt.mousePosition))
                {
                    UI.Shortcuts.ShortcutWindow.Open();
                    evt.Use();
                    sceneView.Repaint();
                }
            }

            // A press that reads the picture — a brush's raycast and reach, a fill's projection, a
            // selection's projection — makes it current first, past the display throttles. After
            // the overlay buttons above, which never read it; not for the transform gizmos, whose
            // handle Unity has already chosen from the picture the user saw.
            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt && !_modal.Active
                && ReadsPictureOnPress(session.ActiveTool))
                session.EnsurePictureCurrent();

            if (_requestedSlide != 0 && evt.type != EventType.Layout && evt.type != EventType.Used) StartRequestedSlide(session, sceneView);
            if (OverlaySettings.ShowDisplacement && DisplacementSettingsPopup.IsOpen && (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag))
                UpdateDisplacementHover(session, sceneView, evt.mousePosition);

            // ── Modal transform (double-tap G/R/S) takes over all input ──
            if (_modal.Active)
            {
                sceneView.wantsMouseMove = true;
                HandleModalInput(sceneView, evt);
                if (evt.type == EventType.Repaint) _modal.DrawSceneGUI(sceneView);
                DrawStatusBar(session, sceneView);
                if (evt.type == EventType.Layout)
                    HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
                return;
            }

            // A press still unused here reached the tools: the keys pressed may name it by the tool (2.0.102).
            KeyDisplay.ToolsSaw(evt);

            // Move, Rotate and Scale: a double-click selects its loop before the gizmo sees the press (2.0.111).
            bool isTransformMode = session.ActiveTool == EditorTool.Move ||
                                   session.ActiveTool == EditorTool.Rotate ||
                                   session.ActiveTool == EditorTool.Scale;
            if (isTransformMode) TakeLoopClickBeforeGizmo(session, evt, sceneView.camera);

            // A press with a weight tool shows the group weights again, in their last look (Off is for looking, not painting blind).
            if (session.GroupWeightsView == GroupWeightsView.Off && IsWeightPaintTool(session.ActiveTool) && evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
                session.SetGroupWeightsView(session.GroupWeightsShownView);
            // Dispatch one gesture over owner-local weight payloads, sharing aggregate history.
            if (session.EditSet.Owners.Count > 1 && IsWeightPaintTool(session.ActiveTool)) DispatchOwnerWeights(session, sceneView, evt);
            else
            {
            // One mesh: the press that starts a weight tool adds its painted bone's missing partner group (MissingBoneGroups,
            // 2026-11-29: one mesh never added it), before the tool records its undo step.
            bool singleWeights = IsWeightPaintTool(session.ActiveTool);
            if (singleWeights && evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt
                && !session.SculptBrush.IsAdjusting && !WeightToolOpen(session))
                MissingBoneGroups.AddAtPress(session, -1);
            InSingleMeshWeightTool = singleWeights;
            try
            {
            // The material limit reaches a single mesh's weight tools through this guard.
            using (session.GuardSingleMeshWeights(IsWeightPaintTool(session.ActiveTool) && SingleMeshWeightsMayChange(session, evt)))
            // Dispatch to active tool for input handling (Handles gizmos render on top)
            switch (session.ActiveTool)
            {
                case EditorTool.BoxSelect:
                    _boxSelect.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.CircleSelect:
                    _circleSelect.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.Move:
                    _moveTool.OnSceneGUI(session, sceneView);
                    break;
                case EditorTool.Rotate:
                    _rotateTool.OnSceneGUI(session, sceneView);
                    break;
                case EditorTool.Scale:
                    _scaleTool.OnSceneGUI(session, sceneView);
                    break;
                case EditorTool.SculptGrab:
                    _grabBrush.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.SculptElasticGrab:
                    _elasticGrabBrush.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.SculptSmooth:
                    _smoothBrush.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.SculptErase:
                    _eraseChangesBrush.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.SculptBlendshapeErase:
                    _eraseBlendshapeBrush.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.WeightPaintDraw:
                    _wpDraw.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.WeightPaintSmooth:
                    _wpSmooth.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.WeightPaintAverage:
                    _wpAverage.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.WeightPaintSmoothAll:
                    _wpSmoothAll.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.WeightPaintRestore:
                    _wpRestore.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.WeightGradientFill:
                    _gradientFill.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.WeightLineFill:
                    _lineFill.OnSceneGUI(session, sceneView, evt);
                    break;
                case EditorTool.WeightFloodFill:
                    _floodFill.OnSceneGUI(session, sceneView, evt);
                    break;
            }
            }
            finally { InSingleMeshWeightTool = false; }
            // The stroke or fill over (or none started): the groups its press added and left empty go again.
            if (singleWeights && MissingBoneGroups.Pending && !WeightToolOpen(session)) MissingBoneGroups.AfterStroke(session);
            }

            // Click-through: pick elements in transform modes when the gizmo did not take the press.
            // (A double-click's loop was taken above, before the gizmo.)
            bool isSculptMode = IsSculptTool(session.ActiveTool);
            if (isTransformMode && evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt
                && session.SelectMode != ElementMode.Vertex)
            {
                // Edge and face mode pick by the select mode (MeshEditorSession.Elements.cs).
                // Vertex clicks stay below.
                SelectionMode op = evt.control ? SelectionMode.Subtract : evt.shift ? SelectionMode.Add : SelectionMode.Replace;
                // Ctrl+click on an element not selected: the shortest path to it (Docs/27, B).
                if (!(evt.control && session.PickShortestPathAt(evt.mousePosition, sceneView.camera, fill: evt.shift)))
                {
                    session.SelectElementAt(evt.mousePosition, sceneView.camera, op);
                    KeyDisplay.Did(SelectWhat(op, session.Selection.HasSelection));
                }
                evt.Use();
            }
            else if (isTransformMode && evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                // Event wasn't consumed by the handle — click was in empty space
                long serialBefore = session.Selection.LatestUndoSerial;
                int picked = session.UseDisplayPositions
                    ? MeshRaycast.PickVertexDisplay(evt.mousePosition, session.EditData, sceneView.camera, xRay: session.XRayMode)
                    : MeshRaycast.PickVertex(evt.mousePosition, session.EditData, sceneView.camera, xRay: session.XRayMode);
                if (evt.control)
                {
                    // An unselected vertex: the shortest path to it (Docs/27, B); a selected one is taken off.
                    if (session.PickShortestPathAt(evt.mousePosition, sceneView.camera, fill: evt.shift)) { }
                    else if (picked >= 0) { session.Selection.PushUndo(); session.Selection.Deselect(picked); KeyDisplay.Did(SelectWhat(SelectionMode.Subtract)); }
                }
                else if (evt.shift)
                {
                    if (picked >= 0) { session.Selection.PushUndo(); session.Selection.Select(picked); KeyDisplay.Did(SelectWhat(SelectionMode.Add)); }
                }
                else
                {
                    session.Selection.ClearSelection();
                    if (picked >= 0) session.Selection.Select(picked);
                    KeyDisplay.Did(SelectWhat(SelectionMode.Replace, picked >= 0));
                }
                session.NoteClick(serialBefore);
                session.Proportional.MarkDirty();
                evt.Use();
            }

            // Context menu via Shift+RMB (plain RMB is reserved for Unity camera orbit)
            if (evt.type == EventType.MouseDown && evt.button == 1 && evt.shift && !evt.alt)
            {
                _rmbDownPos = evt.mousePosition;
                _rmbTracking = true;
                evt.Use();
            }
            if (evt.type == EventType.MouseUp && evt.button == 1 && _rmbTracking)
            {
                _rmbTracking = false;
                if (Vector2.Distance(evt.mousePosition, _rmbDownPos) < 5f)
                {
                    // Named where the menu opens: a drag of 5 px or more opens none (a review, 2.0.102).
                    KeyDisplay.Did("Menu");
                    ShowContextMenu(session, sceneView, _rmbDownPos);
                }
                evt.Use();
            }

            // Selection gizmos (2D overlays)
            if (evt.type == EventType.Repaint)
            {
                if (session.ActiveTool == EditorTool.BoxSelect)
                    SelectionGizmoRenderer.DrawBoxSelection(_boxSelect);
                else if (session.ActiveTool == EditorTool.CircleSelect)
                    SelectionGizmoRenderer.DrawCircleSelection(_circleSelect);
                else if (isSculptMode && session.SculptBrush.IsAdjusting)
                    SculptBrushRenderer.DrawAdjustOverlay(session, sceneView);
                else if (session.Proportional.IsAdjusting)
                    DrawProportionalAdjustOverlay(session, sceneView);
            }

            // Status bar info + shortcuts help
            DrawStatusBar(session, sceneView);

            // Prevent default scene interaction while in edit mode (ALL tools)
            if (evt.type == EventType.Layout)
                HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
        }

        /// <summary>What a click did to the selection, in the keys pressed (2.0.102).</summary>
        internal static string SelectWhat(SelectionMode op, bool anySelected = true) =>
            op == SelectionMode.Add ? "Add to selection" : op == SelectionMode.Subtract ? "Remove from selection"
            : anySelected ? "Select" : "Deselect all";

        /// <summary>Tab or Esc with no modifier: Exit and Save, a fixed key (2.0.90). Esc reaches it only with nothing in progress.</summary>
        internal static bool IsExitKey(Event evt)
            => evt != null && evt.type == EventType.KeyDown
               && (evt.modifiers & UI.Shortcuts.KeyCombo.ModMask) == 0
               && (evt.keyCode == KeyCode.Tab || evt.keyCode == KeyCode.Escape);

        /// <summary>
        /// SOMETHING IN PROGRESS TAKES ITS KEYS FIRST (2.0.90). Until then the commands came first, so Esc
        /// during a brush size adjustment left edit mode, and F to set it was taken by the F case:
        ///
        /// | In progress | F, Enter | Esc | Other keys |
        /// |---|---|---|---|
        /// | A brush's size, strength or target (F, Shift+F, Ctrl+F) | Set it | Put it back | Wait (taken, nothing happens) |
        /// | Circle Select's radius (F) | Set it | Put it back | Wait |
        /// | The proportional radius (F) | Set it | Put it back | Wait |
        /// | A drag: a box, a circle stroke, a gizmo, a brush or paint stroke | — | Cancel the drag; stay in edit mode | As before |
        /// | The help panel | — | Close it | As before |
        ///
        /// Line Fill keeps its own keys (its points, its radius), after this. A move, rotate or scale reads
        /// its keys itself (HandleModalInput). Returns true when the key was taken.
        /// </summary>
        internal static bool RouteToInProgress(MeshEditorSession session, Event evt)
        {
            if (evt == null || evt.type != EventType.KeyDown || evt.keyCode == KeyCode.None || IsModifierOnlyKey(evt.keyCode)) return false;
            KeyCode key = evt.keyCode;
            bool esc = key == KeyCode.Escape;
            bool set = key == KeyCode.F || key == KeyCode.Return || key == KeyCode.KeypadEnter;

            if (session.SculptBrush.IsAdjusting)
            {
                if (esc) session.SculptBrush.CancelAdjust();
                else if (set) session.SculptBrush.EndAdjust();
                evt.Use();
                return true;
            }
            if (_circleSelect.IsAdjustingRadius)
            {
                if (esc) _circleSelect.CancelRadiusAdjust();
                else if (set) _circleSelect.EndRadiusAdjust();
                evt.Use();
                return true;
            }
            if (session.Proportional.IsAdjusting)
            {
                if (esc) session.Proportional.CancelAdjust();
                else if (set) session.Proportional.EndAdjust();
                evt.Use();
                return true;
            }
            if (!esc) return false;
            if (AnyDragInProgress())
            {
                CancelAllDragsExceptLineFill();
                evt.Use();
                return true;
            }
            if (_showShortcutPanel)
            {
                CloseShortcutPanel();
                evt.Use();
                return true;
            }
            return false;
        }

        /// <summary>
        /// A mouse drag that Esc cancels: a box, a Circle Select stroke, a gizmo, a brush or a weight tool. A gizmo
        /// held but not yet moved 3 px counts (GizmoDragThreshold), so Esc then does not leave edit mode.
        /// </summary>
        static bool AnyDragInProgress()
            => _boxSelect.IsDragging || _circleSelect.IsActive
               || _moveTool.IsDragging || _rotateTool.IsDragging || _scaleTool.IsDragging
               || _moveTool.IsHoldingGizmo || _rotateTool.IsHoldingGizmo || _scaleTool.IsHoldingGizmo
               || _sculptDragging;

        /// <summary>
        /// UNITY'S DELETE IN EDIT MODE (the experience review of 2026-10-10). The Delete key and
        /// Edit > Delete send the Scene view a "SoftDelete" (or "Delete") command, and the Scene view
        /// deletes the selected GameObjects: in edit mode, usually the object being edited. Its
        /// renderer would leave the session (no undo or operation could run, and the exit review could
        /// not list it), and Ctrl+Z in the Scene view is the Mesh Editor's, not Unity's. Blender's
        /// Delete key opens the same menu as X; here it opens the same menu as Shift+X, and nothing
        /// is deleted until an item is chosen. During a move, rotate or scale the key only waits.
        /// The Delete key itself is handled too, in case it arrives as a key before Unity turns it
        /// into the command; one press opens one menu. Returns true when the event was Unity's Delete.
        /// </summary>
        internal static bool HandleUnityDelete(MeshEditorSession session, Event evt)
        {
            bool command = (evt.type == EventType.ValidateCommand || evt.type == EventType.ExecuteCommand)
                           && (evt.commandName == "SoftDelete" || evt.commandName == "Delete");
            bool key = evt.type == EventType.KeyDown && evt.keyCode == KeyCode.Delete
                       && (evt.modifiers & (EventModifiers.Shift | EventModifiers.Control | EventModifiers.Alt | EventModifiers.Command)) == 0;
            if (!command && !key) return false;
            // A text field being typed in takes its own Delete (a character, or its selected text).
            if (EditorGUIUtility.editingTextField) return false;
            // A ValidateCommand only asks whether the view takes the command: say yes, so Unity
            // sends it here and not to its own Delete.
            bool open = key || evt.type == EventType.ExecuteCommand;
            evt.Use();
            if (!open) return true;
            if (_modal.Active)
            {
                session.ReportStatus("Delete waits: a move, rotate or scale is running; finish it first.");
                return true;
            }
            DeleteMenu.ShowOncePerPress(session);
            return true;
        }

        /// <summary>
        /// UNITY'S FRAME SELECTED IN EDIT MODE IS THE MESH EDITOR'S F (the Unity 6 review, 2026-11-20; the owner: "we are
        /// supposed to block focusing since it conflicts with the F for radius control"). An F the Scene view's GUI does not
        /// get comes back to the view as a command from Unity's Edit menu shortcuts:
        ///
        /// | Command | Its key | When |
        /// |---|---|---|
        /// | "FrameSelected" | F | Edit ▸ Frame Selected; in Unity 6, F anywhere with the mouse over the view (its "Frame Selected in Window under Cursor"): over a toolbar, or while another window has the keyboard (measured with real keys) |
        /// | "FrameSelectedWithLock" | Shift+F | Edit ▸ Lock View to Selected |
        /// | "Find" | Ctrl+F | Edit ▸ Find, sent to the view that has the keyboard |
        ///
        /// The view did Frame Selected on the whole object. During a session the command is read as its key instead: the
        /// event becomes that key, at the mouse's last place over the view, and the handler reads it as usual (a size
        /// adjustment), so the camera never moves. An F the GUI does get is used there, and Unity sends no command.
        /// Returns true when the event was a ValidateCommand for one of them (taken: Unity then sends the command here).
        /// </summary>
        internal static bool TakeUnityFrameCommands(SceneView view, Event evt)
        {
            if (evt.type != EventType.ValidateCommand && evt.type != EventType.ExecuteCommand) return false;
            EventModifiers modifiers;
            switch (evt.commandName)
            {
                case "FrameSelected": modifiers = EventModifiers.None; break;
                case "FrameSelectedWithLock": modifiers = EventModifiers.Shift; break;
                case "Find": modifiers = EventModifiers.Control; break;
                default: return false;
            }
            if (evt.type == EventType.ValidateCommand) { evt.Use(); return true; }
            evt.type = EventType.KeyDown;
            evt.keyCode = KeyCode.F;
            evt.character = '\0';
            evt.modifiers = modifiers;
            evt.commandName = string.Empty;
            if (SceneKeyFocus.TryLastMouse(view, out Vector2 mouse)) evt.mousePosition = mouse;
            return false;
        }

        /// <summary>
        /// THE SCENE VIEW'S KEYS during a session, in this order (2.0.90):
        ///
        /// | Step | What | Why first |
        /// |---|---|---|
        /// | 1 | Nothing while a move, rotate or scale runs (its own keys, HandleModalInput) or while a field is typed in | The modal reads X, Y, Z, G, digits; a field reads letters |
        /// | 2 | Something in progress takes Esc, F and Enter: a size adjustment (F, Shift+F, Ctrl+F, Circle Select's F, the proportional radius), a drag, the help panel (<see cref="RouteToInProgress"/>) | Esc used to reach Exit first: it left edit mode instead of cancelling |
        /// | 3 | Line Fill's keys while a line is placed | Its points survive other keys |
        /// | 4 | Tab, and Esc with nothing in progress: Exit and Save (fixed) | Entering, the Hierarchy and the window use the same keys |
        /// | 5 | The commands (<see cref="UI.Shortcuts.ShortcutRegistry.TryInvoke"/>); a refused one says why | Rebindable |
        /// | 6 | F, Shift+F, Ctrl+F begin an adjustment; F is always taken (Unity's Frame Selected would frame the object) | Fixed |
        /// </summary>
        internal static void HandleKeyboardShortcuts(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            // While a modal transform is active, defer all key handling to the
            // modal input path (runs later in OnSceneGUI). Otherwise our generic
            // CancelAllDrags-on-keydown would cancel the modal itself.
            if (_modal.Active) return;

            // Proportional radius adjust via Ctrl+Scroll (avoids conflict with Unity zoom;
            // Shift+Scroll is unusable because Unity's SceneView consumes it for zoom speed)
            if (session.Proportional.Enabled && evt.type == EventType.ScrollWheel && evt.control)
            {
                // Scale proportionally: small radii get small steps, large radii get larger steps
                float step = session.Proportional.Radius * 0.08f;
                step = Mathf.Max(step, 0.005f); // minimum step so recovery from small values is fast
                session.Proportional.Radius = Mathf.Max(0.01f, session.Proportional.Radius - evt.delta.y * step);
                // No MarkDirty: the field's keys see the radius. The next repaint re-weighs it
                // (UpdateProportionalField) and measures again only when the radius outgrows the
                // last measure's cutoff, which then doubles (Core/ProportionalField.cs).
                evt.Use();
                sceneView.Repaint();
                return;
            }

            if (evt.type != EventType.KeyDown) return;

            // Skip text-input companion events (keyCode == None, character set).
            // Pressing a character key fires two KeyDown events: one with the keyCode
            // and a second with keyCode = None carrying the typed character.  The second
            // event matches no shortcut but would reach CancelAllDrags and destroy
            // LineFillTool's persistent point state.
            if (evt.keyCode == KeyCode.None) return;

            // A field being typed in (the Position or Adjust panel, a search) keeps its keys: Esc cancels the
            // typing there, letters are letters (2.0.90; Unity's Delete has had the same guard since 2.0.30).
            if (EditingTextProbe()) return;

            // Esc, F and Enter go to what is in progress first (2.0.90).
            if (RouteToInProgress(session, evt))
            {
                if (sceneView != null) sceneView.Repaint();
                return;
            }

            // ── LineFillTool-specific keys: handle BEFORE CancelAllDrags ──
            // LineFillTool maintains persistent state (placed points) that must
            // survive key presses. Route its keys here and return early so that
            // CancelAllDrags does not wipe the placed points.
            if (HandleOwnerLineKeys(session, evt)) return;
            if (session.ActiveTool == EditorTool.WeightLineFill)
            {
                switch (evt.keyCode)
                {
                    case KeyCode.F:
                        if (evt.control)
                        {
                            if (!session.SculptBrush.IsAdjusting && SupportsBrushTargetAdjust(session.ActiveTool))
                                session.SculptBrush.BeginTargetWeightAdjust(evt.mousePosition);
                            evt.Use();
                            return;
                        }

                        if (evt.shift)
                        {
                            if (!session.SculptBrush.IsAdjusting && SupportsBrushStrengthAdjust(session.ActiveTool))
                                session.SculptBrush.BeginStrengthAdjust(evt.mousePosition);
                            evt.Use();
                            return;
                        }

                        if (_lineFill.IsAdjustingRadius)
                        {
                            _lineFill.EndRadiusAdjust();
                            KeyDisplay.Did("Set radius");
                        }
                        else if (_lineFill.HasActivePoints)
                        {
                            _lineFill.BeginRadiusAdjust(evt.mousePosition, allPoints: false);
                            KeyDisplay.Did("Line radius");
                        }
                        evt.Use();
                        return;
                    case KeyCode.T:
                        if (!evt.control && !evt.shift && !evt.alt)
                        {
                            KeyDisplay.Did("Soft Tips");
                            using (session.GuardSingleMeshWeights(true))
                                _lineFill.ToggleSoftTips(session);
                        }
                        evt.Use();
                        return;
                    case KeyCode.Escape:
                        if (_lineFill.IsAdjustingRadius)
                        {
                            using (session.GuardSingleMeshWeights(true))
                                _lineFill.CancelRadiusAdjust(session);
                            evt.Use();
                            SceneView.RepaintAll();
                            return;
                        }
                        if (_lineFill.HasActivePoints)
                        {
                            _lineFill.CancelDrag();
                            evt.Use();
                            SceneView.RepaintAll();
                            return;
                        }
                        break;
                    case KeyCode.Return:
                        if (_lineFill.IsAdjustingRadius)
                        {
                            _lineFill.EndRadiusAdjust();
                            evt.Use();
                            return;
                        }
                        break;
                }
            }

            // Cancel any in-progress drag when a non-modifier key is pressed — prevents
            // stale drag state when switching tools mid-drag (e.g. pressing G while sculpting).
            // Modifier-only keys (Ctrl/Shift/Alt) must NOT cancel drags so that
            // modifier+drag combos work (e.g. Ctrl-hold to erase during paint stroke).
            if (!IsModifierOnlyKey(evt.keyCode))
                CancelAllDrags();

            // Tab, and Esc with nothing in progress: Exit and Save. Fixed keys (2.0.90): entering, the
            // Hierarchy and the Mesh Editor window use Tab and Esc too, so a rebind here only split them.
            if (IsExitKey(evt))
            {
                KeyDisplay.Did("Exit and Save");
                evt.Use();
                MeshEditorSession.RequestExit();
                return;
            }

            // The commands, rebindable (ShortcutRegistry). A key whose command cannot run now is used too,
            // and says why in the status bar. The switch below only handles F-key hold-to-adjust, which is
            // stateful and doesn't fit the press-combo-fires-action model.
            if (UI.Shortcuts.ShortcutRegistry.TryInvoke(evt, session, sceneView))
                return;

            switch (evt.keyCode)
            {
                case KeyCode.F: // Adjust radius: Sculpt (F / Shift+F / Ctrl+F), Circle Select (F), Proportional (F)
                    // LineFillTool handles unmodified F above — shared brush adjust handles Shift+F/Ctrl+F.
                    if (IsSculptTool(session.ActiveTool) && session.ActiveTool != EditorTool.WeightLineFill
                        && !session.SculptBrush.IsAdjusting)
                    {
                        if (evt.control && SupportsBrushTargetAdjust(session.ActiveTool))
                        {
                            session.SculptBrush.BeginTargetWeightAdjust(evt.mousePosition);
                            KeyDisplay.Did("Brush target weight");
                        }
                        else if (evt.shift && SupportsBrushStrengthAdjust(session.ActiveTool))
                        {
                            session.SculptBrush.BeginStrengthAdjust(evt.mousePosition);
                            KeyDisplay.Did("Brush strength");
                        }
                        else if (SupportsBrushRadiusAdjust(session.ActiveTool))
                        {
                            session.SculptBrush.BeginRadiusAdjust(evt.mousePosition);
                            KeyDisplay.Did("Brush radius");
                        }
                    }
                    else if (session.ActiveTool == EditorTool.CircleSelect && !_circleSelect.IsAdjustingRadius)
                    {
                        _circleSelect.BeginRadiusAdjust(evt.mousePosition);
                        KeyDisplay.Did("Circle radius");
                    }
                    else if (session.Proportional.Enabled && !session.Proportional.IsAdjusting
                        && !IsSculptTool(session.ActiveTool))
                    {
                        session.Proportional.BeginRadiusAdjust(evt.mousePosition);
                        KeyDisplay.Did("Proportional radius");
                    }
                    // Always consume F while editing to prevent Unity's Frame Selected
                    evt.Use();
                    break;
            }
        }

    }
}
