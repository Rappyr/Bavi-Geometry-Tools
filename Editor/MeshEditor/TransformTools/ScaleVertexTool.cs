using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// Scale selected vertices relative to pivot using Handles.ScaleHandle.
    /// </summary>
    public class ScaleVertexTool
    {
        Vector3 _handleScale;
        Vector3 _applyPivot;
        Vector3 _carried = Vector3.one;   // a carried-on scale's factors (Keep adjusting with the gizmo)
        TransformCommand _started;   // the settings the drag started with
        bool _isDragging;
        Vector3 _startPivot;
        Quaternion _startRotation;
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
                session.NoteTransform(TransformCommand.WithSessionSettings(session, TransformCommand.Operation.Scale, Vector3.Scale(_handleScale, _carried)).WithSettingsOf(_started));
            }

            // The handle where the selection is seen; the scale about the edited positions' pivot
            // (PivotResolver.ResolveDrawn).
            Vector3 pivot = _isDragging ? _startPivot : PivotResolver.ResolveDrawn(session);
            Quaternion rotation = _isDragging ? _startRotation : PivotResolver.ResolveHandleRotation(session);

            if (!_isDragging) _handleScale = Vector3.one;

            _threshold.See(evt);
            EditorGUI.BeginChangeCheck();
            Vector3 newScale = Handles.ScaleHandle(_handleScale, pivot, rotation, HandleUtility.GetHandleSize(pivot));

            // A drag starts 3 px from the press (GizmoDragThreshold): a double-click's first press may land here.
            if (EditorGUI.EndChangeCheck() && (_isDragging || _threshold.Passed(evt.mousePosition)))
            {
                if (!_isDragging)
                {
                    TransformCommand carried = session.TakeTransformToContinue(TransformCommand.Operation.Scale);
                    _carried = carried != null ? carried.Value : Vector3.one;
                    _started = TransformCommand.WithSessionSettings(session, TransformCommand.Operation.Scale, Vector3.zero);
                    session.RecordUndo("Scale Vertices", includeWeights: false);
                    _startPivot = pivot;
                    _applyPivot = PivotResolver.Resolve(session);
                    _startRotation = rotation;
                    _cache.BuildForTransform(session);
                    _isDragging = true;
                }

                _handleScale = newScale;

                // Total scale from drag start (newScale is cumulative because handle accumulates)
                DragCache.ApplyScale(session, _cache, Vector3.Scale(newScale, _carried), _applyPivot, _startRotation);
            }
        }
    }
}
