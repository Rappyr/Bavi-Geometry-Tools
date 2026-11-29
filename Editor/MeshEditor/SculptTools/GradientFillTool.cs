using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// Gradient fill: click-drag a line → linearly interpolate weight from TargetWeight at start to 0 at end.
    /// </summary>
    public class GradientFillTool
    {
        internal bool IsDragging => _isDragging;
        bool _isDragging;
        bool _hasStartLocal;
        bool _ctrlHeld; // captured on MouseDown, stable for entire drag
        Vector3 _startLocal;
        Vector3 _endLocal;
        Vector3 _startWorld;
        Vector3 _endWorld;
        Vector2 _startScreen;
        Vector2 _endScreen;
        WeightFill.Snapshot _snapshot; // the groups the fill may write, as they were at the press

        public void CancelDrag()
        {
            _isDragging = false;
            _hasStartLocal = false;
        }

        public void OnSceneGUI(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            var group = session.VertexGroups?.ActiveGroup;
            if (group == null || group.IsLocked) return;

            var brush = session.SculptBrush;
            var data = session.EditData;

            if (brush.IsAdjusting)
            {
                WeightPaintAdjustUtility.HandleBrushAdjust(sceneView, evt, brush);
                return;
            }

            // Auto-enable weight visualization
            if (!session.ShowGroupWeights)
            {
                session.ShowGroupWeights = true;
                session.MarkOverlayDirty();
            }

            // Draw preview line while dragging in screen space so the tool is not mesh-bound.
            if (_isDragging && evt.type == EventType.Repaint)
            {
                Handles.BeginGUI();
                Color prev = Handles.color;
                Handles.color = new Color(1f, 1f, 0f, 0.8f);
                Handles.DrawAAPolyLine(2f,
                    new Vector3(_startScreen.x, _startScreen.y, 0f),
                    new Vector3(_endScreen.x, _endScreen.y, 0f));
                Handles.color = prev;
                Handles.EndGUI();
            }

            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                BVHHit hit = session.RaycastPicture(evt.mousePosition);
                session.RecordUndo("Gradient Fill Weight");

                // Capture restore reference so Paint Restore brush can revert to pre-gradient state
                if (session.PaintRestoreSnapshots == null && session.VertexGroups != null)
                    session.PaintRestoreSnapshots = WeightPaintBlendUtility.CaptureRestoreSnapshots(session);

                _isDragging = true;
                _ctrlHeld = evt.control;
                _hasStartLocal = hit.Valid;
                _startLocal = hit.Valid ? hit.ClosestPoint : Vector3.zero;
                // Several meshes: where the press landed on the combined surface, so every mesh paints the same side
                // and a mesh wholly on the other side takes the mirror (MeshEditorSession.TryFillPressLocal).
                if (session.TryFillPressLocal(out Vector3 pressLocal)) { _hasStartLocal = true; _startLocal = pressLocal; }
                _endLocal = _startLocal;
                _startScreen = evt.mousePosition;
                _endScreen = evt.mousePosition;
                _snapshot = WeightFill.Take(session, group);
                evt.Use();
                sceneView.Repaint();
                return;
            }

            if (evt.type == EventType.MouseDrag && _isDragging)
            {
                _endScreen = evt.mousePosition;

                // Live preview — apply gradient so dots update in real time
                ApplyGradient(session, data, group);
                evt.Use();
                sceneView.Repaint();
                return;
            }

            if (evt.type == EventType.MouseUp && evt.button == 0 && _isDragging)
            {
                _isDragging = false;
                ApplyGradient(session, data, group);

                if (group.Type == VertexGroupType.Bone)
                    session.CommitBoneWeightChanges();
                else
                    session.VertexGroups.IsDirty = true;

                session.MarkOverlayDirty();
                sceneView.Repaint();
                evt.Use();
            }
        }

        void ApplyGradient(MeshEditorSession session, EditableMeshData data, VertexGroup group)
        {
            Vector2 dir = _endScreen - _startScreen;
            float lenSq = dir.sqrMagnitude;
            if (lenSq < 1e-10f) return;

            float targetWeight = session.SculptBrush.TargetWeight;
            float opacity = session.SculptBrush.Strength;
            bool ctrlHeld = _ctrlHeld;
            WeightBlendMode blendMode = WeightPaintBlendUtility.ResolveMode(session.SculptBrush, ctrlHeld);

            int weldedCount = data.Weld.WeldedCount;
            var values = new float[weldedCount];
            var included = new bool[weldedCount];

            // The gradient's value at a point where the mesh is drawn: every vertex, and a far-side vertex's mirror image.
            Vector2 startScreen = _startScreen;
            float ValueAt(Vector3 world)
            {
                Vector2 toVert = HandleUtility.WorldToGUIPoint(world) - startScreen;
                float t = Mathf.Clamp01(Vector2.Dot(toVert, dir) / lenSq);
                return Mathf.Lerp(targetWeight, 0f, t);
            }

            for (int w = 0; w < weldedCount; w++)
            {
                included[w] = true;
                values[w] = ValueAt(GetProjectionWorldPosition(data, w, session.UseDisplayPositions));
            }

            float hitSign = _hasStartLocal && Mathf.Abs(_startLocal.x) > 1e-6f
                ? (_startLocal.x >= 0f ? 1f : -1f)
                : WeightPaintSymmetryUtility.ResolveDominantSide(values, session.SymmetryX);

            if (session.SideLockX)
            {
                for (int w = 0; w < weldedCount; w++)
                {
                    if (!included[w]) continue;
                    if (!SculptAxisLock.IsOnBrushSide(w, hitSign, 0, data, session.SymmetryX))
                    {
                        included[w] = false;
                        values[w] = 0f;
                    }
                }
            }

            float[] sourceSigns =
            {
                _hasStartLocal && Mathf.Abs(_startLocal.x) > 1e-6f
                    ? (_startLocal.x >= 0f ? 1f : -1f)
                    : WeightPaintSymmetryUtility.ResolveDominantSide(values, session.SymmetryX),
                _hasStartLocal && Mathf.Abs(_startLocal.y) > 1e-6f
                    ? (_startLocal.y >= 0f ? 1f : -1f)
                    : WeightPaintSymmetryUtility.ResolveDominantSide(values, session.SymmetryY),
                _hasStartLocal && Mathf.Abs(_startLocal.z) > 1e-6f
                    ? (_startLocal.z >= 0f ? 1f : -1f)
                    : WeightPaintSymmetryUtility.ResolveDominantSide(values, session.SymmetryZ)
            };

            WeightFill.Apply(session, data, group, values, included, ValueAt, true, sourceSigns, _snapshot, blendMode, opacity);
            session.MarkOverlayDirty();
        }

        static Vector3 GetProjectionWorldPosition(EditableMeshData data, int weldedIndex, bool useDisplay)
        {
            return useDisplay && data.HasDisplayPositions
                ? data.GetDisplayWorldPosition(weldedIndex)
                : data.GetWorldPosition(weldedIndex);
        }
    }
}
