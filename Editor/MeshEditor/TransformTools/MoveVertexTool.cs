using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// Move (translate) selected vertices using Handles.PositionHandle.
    /// Supports proportional editing and symmetry. Weights and start positions
    /// are cached at drag start (Blender-style) to prevent mirror drift.
    /// </summary>
    public class MoveVertexTool
    {
        bool _isDragging;
        Vector3 _startPivot;
        Quaternion _startFrame = Quaternion.identity;
        Vector3 _lastDelta;
        Vector3 _carried;   // a carried-on move's world delta (Keep adjusting with the gizmo), else zero
        TransformCommand _started;   // the settings the drag started with: a radius changed mid-drag (Ctrl+Scroll) does not reach it
        readonly DragCache _cache = new DragCache();
        readonly GizmoDragThreshold _threshold = new GizmoDragThreshold();

        public bool IsDragging => _isDragging;
        /// <summary>The gizmo is held but has not moved 3 px yet (GizmoDragThreshold): Esc cancels it.</summary>
        internal bool IsHoldingGizmo => !_isDragging && _threshold.Holding;
        public void CancelDrag() { _isDragging = false; }

        /// <summary>The session's end: the drag is over and the cache's buffers go (DragCache.Drop). MeshEditorSceneViewHandler.DropToolsAfterSession calls it.</summary>
        internal void DropCache() { _isDragging = false; _cache.Drop(); }

        /// <summary>The drag cache the first drag frame builds: what a test fills and applies a transform to, as with ModalTransformState.Cache.</summary>
        internal DragCache Cache => _cache;

        public void OnSceneGUI(MeshEditorSession session, SceneView sceneView)
        {
            if (!session.Selection.HasSelection) return;

            Event evt = Event.current;

            // Detect drag end: Unity's handle system owns hotControl during drag.
            // When the handle releases (MouseUp), hotControl returns to 0 but the
            // MouseUp event itself is consumed by the handle — so we detect completion
            // by checking hotControl == 0 while _isDragging is still true.
            if (_isDragging && GUIUtility.hotControl == 0)
            {
                _isDragging = false;
                session.EditData.ApplyToMesh(session.ActiveMesh);
                session.EditData.MarkBVHDirty();
                // The Adjust panel shows the drag as a move by value (Docs/31, T3).
                session.NoteTransform(TransformCommand.WithSessionSettings(session, TransformCommand.Operation.Move,
                    Quaternion.Inverse(_startFrame) * _lastDelta).WithSettingsOf(_started));
            }

            // Drawn where the selection is seen (Docs/31: a layered shape preview included); a
            // move's world delta is the same from there.
            Vector3 pivot = _isDragging ? _startPivot : PivotResolver.ResolveDrawn(session);

            _threshold.See(evt);
            EditorGUI.BeginChangeCheck();
            Vector3 newPos = Handles.PositionHandle(pivot, PivotResolver.ResolveHandleRotation(session));

            // A drag starts 3 px from the press (GizmoDragThreshold): a double-click's first press may land here.
            if (EditorGUI.EndChangeCheck() && (_isDragging || _threshold.Passed(evt.mousePosition)))
            {
                if (!_isDragging)
                {
                    // Keep adjusting with the gizmo: the last move's step is taken back and this drag
                    // goes on from its value (MeshEditorSession.TakeTransformToContinue).
                    TransformCommand carried = session.TakeTransformToContinue(TransformCommand.Operation.Move);
                    session.RecordUndo("Move Vertices", includeWeights: false);
                    _startPivot = pivot;
                    _startFrame = PivotResolver.ResolveHandleRotation(session);
                    _carried = carried != null ? _startFrame * carried.Value : Vector3.zero;
                    _started = TransformCommand.WithSessionSettings(session, TransformCommand.Operation.Move, Vector3.zero);
                    _cache.BuildForTransform(session);
                    _isDragging = true;
                }

                Vector3 worldDelta = _carried + (newPos - _startPivot);
                _lastDelta = worldDelta;
                DragCache.ApplyMove(session, _cache, worldDelta);
            }
        }
    }
}
