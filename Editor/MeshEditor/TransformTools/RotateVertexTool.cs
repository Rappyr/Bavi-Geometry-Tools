using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// Rotate selected vertices around the pivot using Handles.RotationHandle.
    /// </summary>
    public class RotateVertexTool
    {
        Quaternion _handleRotation;
        Quaternion _startRotation;
        Vector3 _applyPivot;
        Quaternion _carried = Quaternion.identity;   // a carried-on rotation (Keep adjusting with the gizmo)
        TransformCommand _started;   // the settings the drag started with
        bool _isDragging;
        Vector3 _startPivot;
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

            if (_isDragging && GUIUtility.hotControl == 0)
            {
                _isDragging = false;
                session.EditData.ApplyToMesh(session.ActiveMesh);
                session.EditData.MarkBVHDirty();
                session.NoteTransform(RotationCommand(session, _handleRotation * Quaternion.Inverse(_startRotation) * _carried, _startRotation).WithSettingsOf(_started));
            }

            // The handle where the selection is seen; the rotation about the edited positions' pivot
            // (PivotResolver.ResolveDrawn).
            Vector3 pivot = _isDragging ? _startPivot : PivotResolver.ResolveDrawn(session);

            if (!_isDragging)
                _startRotation = PivotResolver.ResolveHandleRotation(session);

            _threshold.See(evt);
            EditorGUI.BeginChangeCheck();
            Quaternion newRot = Handles.RotationHandle(_startRotation, pivot);

            // A drag starts 3 px from the press (GizmoDragThreshold): a double-click's first press may land here.
            if (EditorGUI.EndChangeCheck() && (_isDragging || _threshold.Passed(evt.mousePosition)))
            {
                if (!_isDragging)
                {
                    TransformCommand carried = session.TakeTransformToContinue(TransformCommand.Operation.Rotate);
                    _carried = carried != null
                        ? Quaternion.AngleAxis(carried.Value.x, carried.RotationAxisWorld(_startRotation).normalized)
                        : Quaternion.identity;
                    _started = TransformCommand.WithSessionSettings(session, TransformCommand.Operation.Rotate, Vector3.zero);
                    session.RecordUndo("Rotate Vertices", includeWeights: false);
                    _handleRotation = _startRotation;
                    _startPivot = pivot;
                    _applyPivot = PivotResolver.Resolve(session);
                    _cache.BuildForTransform(session);
                    _isDragging = true;
                }

                // Cumulative delta from drag start (not incremental)
                Quaternion totalDelta = newRot * Quaternion.Inverse(_startRotation) * _carried;
                _handleRotation = newRot;

                DragCache.ApplyRotation(session, _cache, totalDelta, _applyPivot);
            }
        }

        /// <summary>
        /// A drag's total rotation as a command (Docs/31, T3): about the orientation's X, Y or Z when
        /// it is one of them (a gizmo ring), else about its own axis (the trackball).
        /// </summary>
        internal static TransformCommand RotationCommand(MeshEditorSession session, Quaternion total, Quaternion frame)
        {
            total.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f) angle -= 360f;
            var command = TransformCommand.WithSessionSettings(session, TransformCommand.Operation.Rotate, new Vector3(angle, 0f, 0f));
            command.RotateAxis = TransformCommand.Axis.Free;
            command.WorldAxis = axis;
            var named = new[] { (TransformCommand.Axis.X, frame * Vector3.right), (TransformCommand.Axis.Y, frame * Vector3.up), (TransformCommand.Axis.Z, frame * Vector3.forward) };
            foreach (var (name, along) in named)
            {
                float d = Vector3.Dot(axis.normalized, along.normalized);
                if (Mathf.Abs(d) < 0.99999f) continue;
                command.RotateAxis = name;
                if (d < 0f) command.Value = new Vector3(-angle, 0f, 0f);
                break;
            }
            return command;
        }
    }
}
