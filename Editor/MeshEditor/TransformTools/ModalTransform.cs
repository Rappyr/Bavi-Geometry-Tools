using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.TransformTools
{
    public enum ModalTransformMode { None, Move, Rotate, Scale, Slide }
    public enum ModalAxisLock { None, X, Y, Z }

    /// <summary>
    /// Blender-style modal vertex transform. Triggered by double-tapping G/R/S.
    /// While active, mouse motion drives the transform, or typed numbers do once any is typed
    /// (Blender's numeric input, <see cref="NumericInput"/>; Docs/31, T2); X/Y/Z toggle axis lock;
    /// LMB or Enter confirms; Esc or RMB cancels. A confirmed transform becomes the one the
    /// Adjust Last Transform panel shows. Reuses DragCache + static
    /// appliers on DragCache so symmetry, proportional, center-lock, mask, and
    /// bone-aware posing behave identically to the gizmo tools. G during the move switches to Edge
    /// Slide or Vertex Slide, as Blender's G during G (ModalTransform.Slide.cs, Docs/32).
    /// </summary>
    public partial class ModalTransformState
    {
        ModalTransformMode _mode;
        ModalAxisLock _axisLock;
        Vector3 _startPivot;        // the edited positions' pivot: what the transform turns and scales about
        Vector3 _drawnPivot;        // where the selection is seen: the mouse maths and the guides
        Quaternion _startRotation;
        Vector2 _startMouse;
        Vector2 _lastMouse;
        readonly DragCache _cache = new DragCache();
        readonly NumericInput _typed = new NumericInput();
        Vector3 _viewForward = Vector3.forward;   // the view's axis at Begin: R's axis without a lock
        Vector3 _lastRotateAxis = Vector3.forward;
        Vector3 _lastScale = Vector3.one;

        // The picture at Begin, for a rebuild in the middle of the transform (Ctrl+Scroll
        // changes the radius; the toolbar's Proportional button and settings menu change the
        // rest): by then the live picture shows the drag, and the proportional field must be
        // measured where the vertices stood when it began. Kept with proportional off too, since
        // the toolbar can switch it on mid-transform. Live from Begin to Confirm or Cancel (End);
        // its buffers go at the session's end (Drop).
        readonly PictureSnapshot _pressPicture = new PictureSnapshot();

        // The proportional settings the cache was last built with. The modal swallows keys, so O
        // cannot change them mid-transform, but the toolbar can; the cache follows, so what moves
        // is what the button and the tint show (SyncProportional).
        bool _builtEnabled;
        FalloffType _builtFalloff;
        bool _builtConnected, _builtSoft;

        /// <summary>The drag cache Begin built: what a test or benchmark applies a transform to.</summary>
        internal DragCache Cache => _cache;

        // The session of the running transform, from Begin to Confirm or Cancel; null between.
        MeshEditorSession _session;

        // Last-frame readouts for the status overlay.
        public Vector3 LastMoveDelta;
        public float LastRotationDeg;
        public float LastScaleFactor = 1f;

        public bool Active => _mode != ModalTransformMode.None;
        public ModalTransformMode Mode => _mode;
        public ModalAxisLock AxisLock => _axisLock;
        public Vector3 Pivot => _startPivot;
        public Quaternion Rotation => _startRotation;

        /// <summary>The numbers typed so far (tests, the status bar).</summary>
        internal NumericInput Typed => _typed;

        PictureSnapshot PressPicture => _pressPicture.IsLive ? _pressPicture : null;

        public bool Begin(MeshEditorSession session, ModalTransformMode mode, Vector2 mouseGui)
        {
            if (mode == ModalTransformMode.None) return false;
            if (!session.Selection.HasSelection) return false;
            // A transform runs on the whole session: its cache reads the session's frames and its
            // field the session's indices. A mesh view is a scope inside a command and nothing
            // presses a transform there; refuse before an undo step is recorded.
            if (session.InOwnerContext) return false;

            _session = session;
            _mode = mode;
            _axisLock = ModalAxisLock.None;
            // A keyboard G/R/S has no press to make the picture current, so it does it here,
            // before the pivot is read from it.
            session.EnsurePictureCurrent();
            _startPivot = PivotResolver.Resolve(session);
            _drawnPivot = PivotResolver.ResolveDrawn(session);
            _startRotation = PivotResolver.ResolveHandleRotation(session);
            _startMouse = mouseGui;
            _lastMouse = mouseGui;
            _typed.Reset();
            Camera view = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.camera : null;
            _viewForward = view != null ? view.transform.forward : Vector3.forward;
            _lastRotateAxis = _viewForward;
            _lastScale = Vector3.one;

            string label = mode == ModalTransformMode.Move ? "Move Vertices"
                         : mode == ModalTransformMode.Rotate ? "Rotate Vertices"
                         : "Scale Vertices";
            session.RecordUndo(label, includeWeights: false);
            _undoSerial = session.LatestUndoSerial;
            _cache.BuildForTransform(session);
            RememberBuiltSettings();
            _pressPicture.Capture(session.Picture);

            LastMoveDelta = Vector3.zero;
            LastRotationDeg = 0f;
            LastScaleFactor = 1f;
            return true;
        }

        public void Cancel()
        {
            if (!Active) return;
            FinishPendingAdjust();
            DragCache.RestoreStartPositions(_session, _cache);
            _session.EditData.ApplyToMesh(_session.ActiveMesh);
            _session.EditData.MarkBVHDirty();
            End();
        }

        public void Confirm()
        {
            if (!Active) return;
            // Flush a pending radius change, and a proportional setting changed from the toolbar,
            // so what is committed is what the ring, the button and the tint show.
            if (_pendingAdjustScheduled || SettingsChanged())
            {
                Rebuild(null);
                FinishPendingAdjust();
            }
            _session.EditData.ApplyToMesh(_session.ActiveMesh);
            _session.EditData.MarkBVHDirty();
            _session.NoteTransform(AsCommand());
            End();
        }

        /// <summary>What was done, as a command by value: the Adjust Last Transform panel shows it and can run it again (Docs/31, T3).</summary>
        internal TransformCommand AsCommand()
        {
            switch (_mode)
            {
                case ModalTransformMode.Slide:
                    return SlideCommand();
                case ModalTransformMode.Move:
                    return TransformCommand.WithSessionSettings(_session, TransformCommand.Operation.Move, Quaternion.Inverse(_startRotation) * LastMoveDelta);
                case ModalTransformMode.Rotate:
                    var rotate = TransformCommand.WithSessionSettings(_session, TransformCommand.Operation.Rotate, new Vector3(LastRotationDeg, 0f, 0f));
                    rotate.RotateAxis = _axisLock == ModalAxisLock.X ? TransformCommand.Axis.X : _axisLock == ModalAxisLock.Y ? TransformCommand.Axis.Y
                        : _axisLock == ModalAxisLock.Z ? TransformCommand.Axis.Z : TransformCommand.Axis.View;
                    rotate.WorldAxis = _lastRotateAxis;
                    return rotate;
                default:
                    return TransformCommand.WithSessionSettings(_session, TransformCommand.Operation.Scale, _lastScale);
            }
        }

        /// <summary>
        /// The transform is over, confirmed or cancelled. The state is static in the Scene view
        /// handler, so it lets the session go here: with the session held, its EditData stayed
        /// reachable until the next modal transform, after the session too. The copy of the
        /// picture is no longer live; its buffers, and the cache's, stay for the next Begin, which
        /// would otherwise allocate them again on every press (megabytes on 5x80k).
        /// </summary>
        void End()
        {
            _mode = ModalTransformMode.None;
            _axisLock = ModalAxisLock.None;
            _typed.Reset();
            _pressPicture.Release();
            EndSlide();
            _session = null;
        }

        /// <summary>
        /// The session's end: give back the buffers that <see cref="End"/> keeps for the next
        /// Begin, the drag cache's and the copy of the picture's (page 22, "Lifecycle").
        /// MeshEditorSceneViewHandler.DropToolsAfterSession calls it.
        ///
        /// A transform still running then is dropped, not cancelled: its start positions belong
        /// to a session that has ended, and that session's meshes may be destroyed already. The
        /// Scene view cancels a transform when the mouse leaves it, so one still running at the
        /// session's end is rare.
        /// </summary>
        internal void Drop()
        {
            FinishPendingAdjust();
            End();
            _cache.Drop();
            _pressPicture.Drop();
            DropSlide();
        }

        /// <summary>Pressing the same axis clears the lock (Blender toggle behaviour).</summary>
        public void SetAxisLock(ModalAxisLock axis)
        {
            if (!Active || _mode == ModalTransformMode.Slide) return;   // a slide has no axes (Blender's T_NO_CONSTRAINT)
            _axisLock = _axisLock == axis ? ModalAxisLock.None : axis;
            // Re-evaluate the transform (the typed values, or the mouse) so the axis lock
            // visibly snaps the deformation.
            if (_typed.Active) { ApplyTyped(); return; }
            OnMouseMove(SceneView.currentDrawingSceneView, Event.current != null ? Event.current.mousePosition : _startMouse);
        }

        public void OnMouseMove(SceneView sceneView, Vector2 mouseGui)
        {
            if (!Active) return;
            if (sceneView == null || sceneView.camera == null) return;

            _lastMouse = mouseGui;
            if (_typed.Active) return;   // typed values hold the transform; the mouse waits
            var cam = sceneView.camera;
            switch (_mode)
            {
                case ModalTransformMode.Move: DoMove(cam, mouseGui); break;
                case ModalTransformMode.Rotate: DoRotate(cam, mouseGui); break;
                case ModalTransformMode.Scale: DoScale(cam, mouseGui); break;
                case ModalTransformMode.Slide: DoSlide(mouseGui); break;
            }
        }

        /// <summary>
        /// Adjust proportional-edit radius mid-modal (Blender-style Ctrl+Scroll).
        /// The Radius field updates immediately so the overlay circle reacts live,
        /// but the expensive cache rebuild + re-apply is coalesced via
        /// EditorApplication.update — so a burst of scroll events collapses to a
        /// single commit once motion settles for ADJUST_DEBOUNCE_SEC.
        /// </summary>
        public void AdjustProportionalRadius(SceneView sceneView, float scrollDeltaY)
        {
            if (!Active || _session == null || SessionEnded) return;
            var prop = _session.Proportional;
            if (!prop.Enabled) return;

            // Same step formula used by the non-modal Ctrl+Scroll path.
            float step = Mathf.Max(prop.Radius * 0.08f, 0.005f);
            prop.Radius = Mathf.Max(0.01f, prop.Radius - scrollDeltaY * step);

            _pendingAdjustStamp = EditorClock.Now();
            if (!_pendingAdjustScheduled)
            {
                _pendingAdjustScheduled = true;
                EditorApplication.update += PumpPendingAdjust;
            }
            if (sceneView != null) sceneView.Repaint();
        }

        /// <summary>
        /// The transform's session is no longer the current one: it ended while the transform ran.
        /// The Scene view's own modal is dropped at the session's end (Drop); this guards any other
        /// state, and the pump, which EditorApplication.update can run after Exit. A rebuild then
        /// would write start positions into the ended session and apply them to its destroyed
        /// working mesh, which throws on every update.
        /// </summary>
        bool SessionEnded => _session != MeshEditorSession.Instance;

        // ── Coalesced Ctrl+Scroll radius commit ──
        const double ADJUST_DEBOUNCE_SEC = 0.12;
        double _pendingAdjustStamp;
        bool _pendingAdjustScheduled;

        void PumpPendingAdjust()
        {
            if (!Active || _session == null) { FinishPendingAdjust(); return; }
            // Ended under the transform: stop, and let the session go without touching it.
            if (SessionEnded) { FinishPendingAdjust(); End(); return; }
            if (EditorClock.Now() - _pendingAdjustStamp < ADJUST_DEBOUNCE_SEC) return;

            // Commit: rebuild the cache against the new radius and re-apply the transform at
            // the last mouse position.
            Rebuild(null);
            // This runs from EditorApplication.update, where no event follows to show the
            // rebuilt reach (the mesh, the dots, the tint), so ask for the repaint here.
            SceneView.RepaintAll();

            FinishPendingAdjust();
        }

        /// <summary>
        /// The Scene view handler's call on every event of a modal transform: when proportional
        /// editing was switched on or off, or its falloff or Connected Only changed, from the
        /// toolbar, rebuild the cache in the picture at Begin and re-apply it.
        /// </summary>
        internal void SyncProportional(SceneView sceneView)
        {
            if (!Active || _session == null || SessionEnded || !SettingsChanged()) return;
            Rebuild(sceneView);
            if (sceneView != null) sceneView.Repaint();
        }

        bool SettingsChanged()
        {
            ProportionalEdit prop = _session.Proportional;
            if (prop.Enabled != _builtEnabled) return true;
            return prop.Enabled && (prop.Falloff != _builtFalloff || prop.ConnectedOnly != _builtConnected || prop.SoftEnds != _builtSoft);
        }

        void RememberBuiltSettings()
        {
            ProportionalEdit prop = _session.Proportional;
            _builtEnabled = prop.Enabled;
            _builtFalloff = prop.Falloff;
            _builtConnected = prop.ConnectedOnly;
            _builtSoft = prop.SoftEnds;
        }

        /// <summary>
        /// Build the cache again and re-apply the transform at the last mouse position. The start
        /// positions are put back first, so the cache captures the state before the drag.
        /// </summary>
        void Rebuild(SceneView sceneView)
        {
            DragCache.RestoreStartPositions(_session, _cache);
            // Putting the start back is an apply, and an apply clears a single mesh's posed
            // display (MeshEditorSession.Display.cs). Without it the cache's frames would fall
            // back to the edit frame on a posed rig, so the picture is made current here, as
            // Begin does before its build.
            _session.EnsurePictureCurrent();
            _cache.BuildForTransform(_session, PressPicture);
            RememberBuiltSettings();
            if (_mode == ModalTransformMode.Slide) PrepareSlideCache();
            if (_typed.Active) { ApplyTyped(); return; }
            SceneView view = sceneView != null ? sceneView : SceneView.lastActiveSceneView;
            if (view != null) OnMouseMove(view, _lastMouse);
        }

        // ---------------- typed values (Docs/31, T2) ----------------

        /// <summary>
        /// A key while the transform runs: digits, units, Tab and the rest go to the typed fields
        /// (<see cref="NumericInput"/>). True when taken; the transform follows the fields then, or
        /// the mouse again when the last field was emptied.
        /// </summary>
        internal bool HandleTypedKey(Event e, SceneView sceneView)
        {
            if (!Active || !_typed.HandleKey(e)) return false;
            if (_typed.Active) ApplyTyped();
            else
            {
                SceneView view = sceneView != null ? sceneView : SceneView.lastActiveSceneView;
                if (view != null && view.camera != null) OnMouseMove(view, _lastMouse);
            }
            return true;
        }

        /// <summary>
        /// The transform from the typed fields, as Blender reads them: G's numbers along X, Y, Z of
        /// the orientation (one number along the locked axis), R's an angle about the locked axis or
        /// the view's, S's a uniform factor until Tab makes the fields separate. An empty or
        /// unfinished field counts as no change.
        /// </summary>
        internal void ApplyTyped()
        {
            if (!Active || _session == null) return;
            int locked = _axisLock == ModalAxisLock.X ? 0 : _axisLock == ModalAxisLock.Y ? 1 : _axisLock == ModalAxisLock.Z ? 2 : -1;
            switch (_mode)
            {
                case ModalTransformMode.Slide:
                    _slideFactor = Field(0, TypedValue.Kind.Factor, 0f);
                    ApplySlideNow();
                    break;
                case ModalTransformMode.Move:
                {
                    Vector3 v = Vector3.zero;
                    if (locked >= 0) v[locked] = Field(0, TypedValue.Kind.Distance, 0f);
                    else v = new Vector3(Field(0, TypedValue.Kind.Distance, 0f), Field(1, TypedValue.Kind.Distance, 0f), Field(2, TypedValue.Kind.Distance, 0f));
                    LastMoveDelta = _startRotation * v;
                    DragCache.ApplyMove(_session, _cache, LastMoveDelta);
                    break;
                }
                case ModalTransformMode.Rotate:
                {
                    float angle = Field(0, TypedValue.Kind.Angle, 0f);
                    Vector3 axis = locked >= 0 ? LockedAxisWorld(_axisLock).normalized : _viewForward;
                    LastRotationDeg = angle;
                    _lastRotateAxis = axis;
                    DragCache.ApplyRotation(_session, _cache, Quaternion.AngleAxis(angle, axis), _startPivot);
                    break;
                }
                default:
                {
                    Vector3 s = Vector3.one;
                    if (locked >= 0) s[locked] = Field(0, TypedValue.Kind.Factor, 1f);
                    else if (!_typed.Separate) s = Vector3.one * Field(0, TypedValue.Kind.Factor, 1f);
                    else s = new Vector3(Field(0, TypedValue.Kind.Factor, 1f), Field(1, TypedValue.Kind.Factor, 1f), Field(2, TypedValue.Kind.Factor, 1f));
                    LastScaleFactor = s.x;
                    _lastScale = s;
                    DragCache.ApplyScale(_session, _cache, s, _startPivot, _startRotation);
                    break;
                }
            }
        }

        float Field(int i, TypedValue.Kind kind, float empty) => _typed.TryGet(i, kind, out float v) ? v : empty;

        void FinishPendingAdjust()
        {
            if (_pendingAdjustScheduled)
            {
                EditorApplication.update -= PumpPendingAdjust;
                _pendingAdjustScheduled = false;
            }
        }

        // ---------------- per-mode math ----------------

        static Vector3 GuiToWorldOnPivotPlane(Camera cam, Vector2 gui, Vector3 pivot)
        {
            Ray ray = HandleUtility.GUIPointToWorldRay(gui);
            Plane plane = new Plane(-cam.transform.forward, pivot);
            if (plane.Raycast(ray, out float enter)) return ray.GetPoint(enter);
            return pivot;
        }

        Vector3 LockedAxisWorld(ModalAxisLock a)
        {
            // Resolve axis in the frame chosen by session.Orientation.
            // _startRotation is identity for Global, object/bone frame for Local,
            // vertex-normal frame for Normal.
            switch (a)
            {
                case ModalAxisLock.X: return _startRotation * Vector3.right;
                case ModalAxisLock.Y: return _startRotation * Vector3.up;
                case ModalAxisLock.Z: return _startRotation * Vector3.forward;
            }
            return Vector3.zero;
        }

        void DoMove(Camera cam, Vector2 mouseGui)
        {
            Vector3 startWorld = GuiToWorldOnPivotPlane(cam, _startMouse, _drawnPivot);
            Vector3 curWorld = GuiToWorldOnPivotPlane(cam, mouseGui, _drawnPivot);
            Vector3 worldDelta = curWorld - startWorld;

            if (_axisLock != ModalAxisLock.None)
            {
                Vector3 axis = LockedAxisWorld(_axisLock).normalized;
                worldDelta = axis * Vector3.Dot(worldDelta, axis);
            }
            LastMoveDelta = worldDelta;
            DragCache.ApplyMove(_session, _cache, worldDelta);
        }

        void DoRotate(Camera cam, Vector2 mouseGui)
        {
            Vector2 pivotGui = HandleUtility.WorldToGUIPoint(_drawnPivot);
            Vector2 a = _startMouse - pivotGui;
            Vector2 b = mouseGui - pivotGui;
            if (a.sqrMagnitude < 1f || b.sqrMagnitude < 1f) return;

            // GUI Y is top-down; SignedAngle returns CCW-positive in math coords,
            // which corresponds to CW-positive visually in GUI space. Negate so a
            // visually CCW drag maps to a positive angle around the view forward.
            float angleDeg = -Vector2.SignedAngle(a, b);

            Vector3 rotAxis;
            if (_axisLock == ModalAxisLock.None)
            {
                rotAxis = cam.transform.forward;
            }
            else
            {
                rotAxis = LockedAxisWorld(_axisLock).normalized;
                // If the axis points away from the camera, the CCW gesture should
                // rotate the opposite way so the mesh tracks the cursor visually.
                if (Vector3.Dot(cam.transform.forward, rotAxis) > 0f)
                    angleDeg = -angleDeg;
            }

            LastRotationDeg = angleDeg;
            _lastRotateAxis = rotAxis;
            Quaternion totalDelta = Quaternion.AngleAxis(angleDeg, rotAxis);
            DragCache.ApplyRotation(_session, _cache, totalDelta, _startPivot);
        }

        void DoScale(Camera cam, Vector2 mouseGui)
        {
            Vector2 pivotGui = HandleUtility.WorldToGUIPoint(_drawnPivot);
            float startDist = Vector2.Distance(_startMouse, pivotGui);
            if (startDist < 2f) return;
            float curDist = Vector2.Distance(mouseGui, pivotGui);
            float factor = curDist / startDist;
            LastScaleFactor = factor;

            // Scale vector is expressed in the session orientation frame because
            // DragCache.ApplyScale interprets totalScale against _startRotation.
            Vector3 scaleVec;
            if (_axisLock == ModalAxisLock.None)
            {
                scaleVec = new Vector3(factor, factor, factor);
            }
            else
            {
                scaleVec = Vector3.one;
                int idx = _axisLock == ModalAxisLock.X ? 0 : _axisLock == ModalAxisLock.Y ? 1 : 2;
                scaleVec[idx] = factor;
            }
            _lastScale = scaleVec;
            DragCache.ApplyScale(_session, _cache, scaleVec, _startPivot, _startRotation);
        }

        // ---------------- scene overlay ----------------

        public void DrawSceneGUI(SceneView sceneView)
        {
            if (Active && _mode == ModalTransformMode.Slide) { DrawSlideGuides(); return; }
            if (!Active || _axisLock == ModalAxisLock.None) return;
            Vector3 axis = LockedAxisWorld(_axisLock).normalized;
            if (axis.sqrMagnitude < 0.5f) return;

            Color c = AxisColor(_axisLock);
            using (new Handles.DrawingScope(c))
            {
                float len = HandleUtility.GetHandleSize(_drawnPivot) * 500f;
                Handles.DrawAAPolyLine(2.5f, _drawnPivot - axis * len, _drawnPivot + axis * len);
            }
        }

        public static Color AxisColor(ModalAxisLock a)
        {
            switch (a)
            {
                case ModalAxisLock.X: return new Color(1f, 0.35f, 0.35f);
                case ModalAxisLock.Y: return new Color(0.45f, 1f, 0.45f);
                case ModalAxisLock.Z: return new Color(0.45f, 0.6f, 1f);
            }
            return Color.white;
        }

        /// <summary>The status bar's name of the running transform.</summary>
        public string ModeName => _mode == ModalTransformMode.Slide && _slide != null ? _slide.Title : _mode.ToString();

        /// <summary>The status bar's keys for the running transform.</summary>
        // The modal's own keys are fixed (Blender's modal keymap is too); Ctrl+Scroll is named while
        // proportional editing is on, the only time it does something (2.0.90).
        public string HintText => (_mode == ModalTransformMode.Slide
            ? "Type a Factor · E Even" + (_slideEven ? " · F Flip" : "") + " · G Move · Enter/LMB Confirm · Esc/RMB Cancel"
            : "Type a Value (= Units) · Tab Next Axis · X/Y/Z Axis Lock" + (_mode == ModalTransformMode.Move ? " · G Slide" : "") + " · Enter/LMB Confirm · Esc/RMB Cancel")
            + (_session != null && _session.Proportional.Enabled ? " · Ctrl+Scroll Radius" : "");

        public string BuildStatusText()
        {
            if (!Active) return string.Empty;
            if (_mode == ModalTransformMode.Slide) return SlideStatusText();
            string axisTag = _axisLock == ModalAxisLock.None ? "" : $" {_axisLock}";
            if (_typed.Active)
            {
                bool lockedAxis = _axisLock != ModalAxisLock.None;
                switch (_mode)
                {
                    case ModalTransformMode.Move:
                        return "Move " + _typed.Describe(lockedAxis ? new[] { _axisLock.ToString() } : new[] { "X", "Y", "Z" },
                            TypedValue.Kind.Distance, lockedAxis ? 1 : 3) + " m";
                    case ModalTransformMode.Rotate:
                        return $"Rotate{(lockedAxis ? axisTag : " (view)")}: " + _typed.Describe(null, TypedValue.Kind.Angle, 1) + "°";
                    default:
                        if (lockedAxis) return $"Scale{axisTag}: " + _typed.Describe(null, TypedValue.Kind.Factor, 1) + "×";
                        return "Scale: " + (_typed.Separate ? _typed.Describe(new[] { "X", "Y", "Z" }, TypedValue.Kind.Factor, 3) : _typed.Describe(null, TypedValue.Kind.Factor, 1)) + "×";
                }
            }
            switch (_mode)
            {
                case ModalTransformMode.Move:
                    if (_axisLock == ModalAxisLock.X) return $"Move X: {LastMoveDelta.x:+0.000;-0.000;0.000}";
                    if (_axisLock == ModalAxisLock.Y) return $"Move Y: {LastMoveDelta.y:+0.000;-0.000;0.000}";
                    if (_axisLock == ModalAxisLock.Z) return $"Move Z: {LastMoveDelta.z:+0.000;-0.000;0.000}";
                    return $"Move: ({LastMoveDelta.x:+0.00;-0.00;0.00}, {LastMoveDelta.y:+0.00;-0.00;0.00}, {LastMoveDelta.z:+0.00;-0.00;0.00})";
                case ModalTransformMode.Rotate:
                    return $"Rotate{axisTag}: {LastRotationDeg:+0.0;-0.0;0.0}°";
                case ModalTransformMode.Scale:
                    return $"Scale{axisTag}: {LastScaleFactor:0.000}×";
            }
            return string.Empty;
        }
    }
}
