using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;
using SelectionMode = BaviGeometry.MeshEditor.Core.SelectionMode;

namespace BaviGeometry.MeshEditor.SelectionTools
{
    /// <summary>
    /// Box (rectangle) selection tool. Drag to define a screen-space rectangle: the vertices,
    /// edges or faces of the select mode inside it are selected (MeshEditorSession.Elements.cs).
    /// A click selects the one under the cursor; a double-click on an edge selects its loop, an
    /// Alt+double-click its ring (MeshEditorSession.Loops.cs).
    /// </summary>
    public class BoxSelectTool
    {
        bool _isDragging;
        bool _pressSelectedALoop;
        Vector2 _startPos;
        Vector2 _endPos;

        public bool IsDragging => _isDragging;
        public Rect CurrentRect => GetRect();

        public void CancelDrag() { _isDragging = false; _pressSelectedALoop = false; }

        static SelectionMode ModeOf(Event evt) => evt.control ? SelectionMode.Subtract : evt.shift ? SelectionMode.Add : SelectionMode.Replace;

        public void OnSceneGUI(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            // The second press of a double-click: the loop under the cursor (Alt: the ring), by
            // Blender's rules (Docs/25). Its release must not then select the single element the
            // first click already took. Alt+drag still orbits: only this second press is taken.
            if (MeshEditorSession.IsLoopClick(evt)
                && session.SelectLoopAt(evt.mousePosition, sceneView.camera, ModeOf(evt), ring: evt.alt))
            {
                _pressSelectedALoop = true;
                _isDragging = false;
                evt.Use();
                return;
            }
            if (evt.type == EventType.MouseUp && evt.button == 0 && _pressSelectedALoop)
            {
                _pressSelectedALoop = false;
                evt.Use();
                return;
            }

            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                _isDragging = true;
                _startPos = evt.mousePosition;
                _endPos = evt.mousePosition;
                session.Proportional.SuspendRebuild = true;
                evt.Use();
            }
            else if (evt.type == EventType.MouseDrag && _isDragging)
            {
                _endPos = evt.mousePosition;
                sceneView.Repaint();
                evt.Use();
            }
            else if (evt.type == EventType.MouseUp && evt.button == 0 && _isDragging)
            {
                _endPos = evt.mousePosition;
                _isDragging = false;
                session.Proportional.SuspendRebuild = false;

                PerformSelection(session, sceneView, ModeOf(evt), evt.shift);
                evt.Use();
            }
        }

        /// <summary>
        /// A press and release closer than this is a click. It was 2 px, so a hand that moved a
        /// little made a tiny box that caught nothing, and a click seemed not to select (the
        /// owner, 2026-10-09). Blender's mouse drag threshold is 3 px.
        /// </summary>
        internal const float ClickPixels = 4f;

        internal static bool IsClick(Vector2 press, Vector2 release) => (release - press).sqrMagnitude < ClickPixels * ClickPixels;

        void PerformSelection(MeshEditorSession session, SceneView sceneView, SelectionMode mode, bool shift)
        {
            Rect screenRect = GetRect();
            // A click, not a drag, picks the one element under the cursor; Ctrl+click on one not
            // selected draws the shortest path to it (Docs/27, B).
            if (IsClick(_startPos, _endPos))
            {
                if (!(mode == SelectionMode.Subtract && session.PickShortestPathAt(_startPos, sceneView.camera, fill: shift)))
                {
                    session.SelectElementAt(_startPos, sceneView.camera, mode);
                    KeyDisplay.Did(MeshEditorSceneViewHandler.SelectWhat(mode, session.Selection.HasSelection));
                }
            }
            else
            {
                session.SelectElementsInRect(screenRect, sceneView.camera, mode);
                // The keys pressed (2.0.102): a box is named on its release, where a click and a box are told apart.
                KeyDisplay.Did(mode == SelectionMode.Add ? "Box: add" : mode == SelectionMode.Subtract ? "Box: remove" : "Box select", drag: true);
            }
        }

        Rect GetRect()
        {
            float x = Mathf.Min(_startPos.x, _endPos.x);
            float y = Mathf.Min(_startPos.y, _endPos.y);
            float w = Mathf.Abs(_endPos.x - _startPos.x);
            float h = Mathf.Abs(_endPos.y - _startPos.y);
            return new Rect(x, y, w, h);
        }
    }

    /// <summary>
    /// Circle selection tool. LMB paints selection, MMB erases.
    /// F key adjusts radius interactively (same as sculpt brush).
    /// </summary>
    public class CircleSelectTool
    {
        public float Radius = 30f;
        bool _isPainting;
        SelectionMode _paintMode = SelectionMode.Add;
        Vector2 _currentPos;

        public void CancelDrag() { _isPainting = false; }

        // ── Interactive radius adjustment state (F key) ──
        public bool IsAdjustingRadius;
        Vector2 _adjustCenter;
        float _adjustStartValue;

        public Vector2 CurrentPosition => _currentPos;
        public bool IsActive => _isPainting;

        /// <summary>Begin interactive radius adjustment (F key).</summary>
        public void BeginRadiusAdjust(Vector2 mousePos)
        {
            IsAdjustingRadius = true;
            _adjustCenter = mousePos;
            _adjustStartValue = Radius;
        }

        /// <summary>Confirm and end adjustment.</summary>
        public void EndRadiusAdjust()
        {
            IsAdjustingRadius = false;
        }

        /// <summary>Cancel adjustment, restoring original radius.</summary>
        public void CancelRadiusAdjust()
        {
            Radius = _adjustStartValue;
            IsAdjustingRadius = false;
        }

        public void OnSceneGUI(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            // ── Radius adjustment mode (F key) ──
            if (IsAdjustingRadius)
            {
                HandleRadiusAdjust(sceneView, evt);
                return;
            }

            // Always track mouse position for brush preview
            if (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag)
            {
                _currentPos = evt.mousePosition;
                sceneView.Repaint();
            }

            // F key to begin radius adjustment
            if (evt.type == EventType.KeyDown && evt.keyCode == KeyCode.F && !evt.alt)
            {
                BeginRadiusAdjust(evt.mousePosition);
                evt.Use();
                return;
            }

            // LMB = add selection (Ctrl+LMB = subtract/deselect)
            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                _isPainting = true;
                _paintMode = evt.control ? SelectionMode.Subtract : SelectionMode.Add;
                _currentPos = evt.mousePosition;
                session.Selection.PushUndo();
                session.Proportional.SuspendRebuild = true;
                PaintSelection(session, sceneView, _paintMode);
                evt.Use();
            }
            else if (evt.type == EventType.MouseDrag && _isPainting)
            {
                _currentPos = evt.mousePosition;
                PaintSelection(session, sceneView, _paintMode);
                evt.Use();
            }
            else if (evt.type == EventType.MouseUp && evt.button == 0 && _isPainting)
            {
                _isPainting = false;
                session.Proportional.SuspendRebuild = false;
                session.Proportional.MarkDirty();
                evt.Use();
            }
        }

        void HandleRadiusAdjust(SceneView sceneView, Event evt)
        {
            if (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag)
            {
                float delta = (evt.mousePosition.x - _adjustCenter.x) * 0.5f;
                Radius = Mathf.Max(5f, _adjustStartValue + delta);
                evt.Use();
                sceneView.Repaint();
            }
            else if (evt.type == EventType.MouseDown && evt.button == 0)
            {
                EndRadiusAdjust();
                evt.Use();
            }
            else if (evt.type == EventType.KeyDown)
            {
                if (evt.keyCode == KeyCode.Escape)
                {
                    CancelRadiusAdjust();
                    evt.Use();
                }
                else if (evt.keyCode == KeyCode.F || evt.keyCode == KeyCode.Return)
                {
                    EndRadiusAdjust();
                    evt.Use();
                }
            }
        }

        void PaintSelection(MeshEditorSession session, SceneView sceneView, SelectionMode mode)
        {
            session.SelectElementsInCircle(_currentPos, Radius, sceneView.camera, mode);
        }
    }

    /// <summary>
    /// Renders selection gizmos (box rect, circle brush) in the scene view.
    /// </summary>
    public static class SelectionGizmoRenderer
    {
        static readonly Color BoxFillColor = new Color(0.3f, 0.5f, 1f, 0.1f);
        static readonly Color BoxOutlineColor = new Color(0.3f, 0.5f, 1f, 0.8f);
        static readonly Color CircleColor = new Color(1f, 1f, 1f, 0.9f);
        static readonly Color CircleFillColor = new Color(1f, 1f, 1f, 0.05f);

        public static void DrawBoxSelection(BoxSelectTool tool)
        {
            if (!tool.IsDragging) return;

            Rect r = tool.CurrentRect;
            Handles.BeginGUI();
            EditorGUI.DrawRect(r, BoxFillColor);

            // Outline
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1), BoxOutlineColor);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1, r.width, 1), BoxOutlineColor);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1, r.height), BoxOutlineColor);
            EditorGUI.DrawRect(new Rect(r.xMax - 1, r.y, 1, r.height), BoxOutlineColor);
            Handles.EndGUI();
        }

        public static void DrawCircleSelection(CircleSelectTool tool)
        {
            Handles.BeginGUI();
            Vector2 pos = tool.CurrentPosition;
            float r = tool.Radius;

            int segments = 64;

            // Draw circle outline
            Handles.color = CircleColor;
            Vector3 prev3 = new Vector3(pos.x + r, pos.y, 0);
            for (int i = 1; i <= segments; i++)
            {
                float angle = (float)i / segments * Mathf.PI * 2f;
                Vector3 next3 = new Vector3(pos.x + Mathf.Cos(angle) * r, pos.y + Mathf.Sin(angle) * r, 0);
                // Draw two lines offset by 1px for thickness
                Handles.DrawLine(prev3, next3);
                prev3 = next3;
            }

            // Draw crosshair at center
            float cross = 4f;
            Handles.DrawLine(new Vector3(pos.x - cross, pos.y, 0), new Vector3(pos.x + cross, pos.y, 0));
            Handles.DrawLine(new Vector3(pos.x, pos.y - cross, 0), new Vector3(pos.x, pos.y + cross, 0));

            Handles.EndGUI();
        }
    }
}
