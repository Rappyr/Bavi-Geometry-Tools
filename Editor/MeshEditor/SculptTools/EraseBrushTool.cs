using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// Unified erase brush. In <see cref="EraseMode.Changes"/> mode it reverts the user's sculpt
    /// edits; in <see cref="EraseMode.Blendshape"/> mode it takes out the blendshape's
    /// contribution. Each tick blends the vertices under the brush toward their target.
    ///
    /// The reach is measured where the vertices are drawn at the press, in world units, and the
    /// mirror is carried across each live plane (<see cref="TickReach"/>, Docs/21-two-spaces.md).
    /// Mirrored vertices blend toward their OWN targets, so erasing needs no mirrored delta: a
    /// vertex in the footprint and its mirror image are each blended once per part that reaches it.
    /// </summary>
    public class EraseBrushTool
    {
        readonly EraseMode _mode;
        readonly TickReach _reach = new TickReach();
        bool _isDragging;
        Vector3[] _targetWelded = System.Array.Empty<Vector3>();   // reused from press to press

        public EraseBrushTool(EraseMode mode) { _mode = mode; }

        /// <summary>A cancel (focus lost, a key, the session's end): the stroke and its buffers go.</summary>
        public void CancelDrag()
        {
            _isDragging = false;
            _targetWelded = System.Array.Empty<Vector3>();
            _reach.Drop();
        }

        public void OnSceneGUI(MeshEditorSession session, SceneView sceneView, Event evt)
        {
            // Blendshape mode only available when editing a blendshape
            if (_mode == EraseMode.Blendshape && session.Mode != EditingMode.ModifyBlendShape)
                return;

            var brush = session.SculptBrush;

            if (brush.IsAdjusting)
            {
                HandleAdjustMode(session, sceneView, evt, brush);
                return;
            }

            // MOUSEDOWN: the picture the stroke measures in, then the first dab
            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt)
            {
                BVHHit hit = session.RaycastPicture(evt.mousePosition);
                if (hit.Valid)
                {
                    BeginStroke(session, hit);
                    evt.Use();
                    sceneView.Repaint();
                }
                return;
            }

            // MOUSEDRAG: a dab where the cursor is in the press's picture
            if (evt.type == EventType.MouseDrag && _isDragging)
            {
                DragStroke(session, HandleUtility.GUIPointToWorldRay(evt.mousePosition));
                evt.Use();
                sceneView.Repaint();
                return;
            }

            // MOUSEUP: finalize
            if (evt.type == EventType.MouseUp && evt.button == 0 && _isDragging)
            {
                EndStroke(session);
                sceneView.Repaint();
                evt.Use();
            }
        }

        // ── The stroke, after the raycast ──
        // The mouse handler above is the only caller in the editor. Tests and benchmarks call the
        // same methods: the press with a hit from the press's raycast (RaycastPicture), the drag
        // with the ray, which DragStroke raycasts in the press's picture as the handler does.

        /// <summary>The press: undo, the picture the stroke measures in, the targets, the first dab.</summary>
        internal void BeginStroke(MeshEditorSession session, BVHHit hit)
        {
            var data = session.EditData;
            // Nothing of a last stroke survives a press, even one that throws below.
            _isDragging = false;
            _reach.End();
            session.RecordUndo(_mode == EraseMode.Changes ? "Erase Changes" : "Erase Blendshape", includeWeights: false);   // a shape stroke (2.0.76)
            _reach.Begin(session);
            PrepareTargets(session, data);
            _strokeApplied = false;
            ApplyErase(session, data, session.SculptBrush, hit);
            _isDragging = true;
        }

        bool _strokeApplied;   // this stroke has applied once, in full

        /// <summary>
        /// A dab's apply: the stroke's first in full, every later one only what the dab marked
        /// (EditableMeshData.ApplyMarkedToMesh, Docs/35 A). Every write here is marked.
        /// </summary>
        void ApplyTick(MeshEditorSession session, EditableMeshData data)
        {
            if (_strokeApplied) data.ApplyMarkedToMesh(session.ActiveMesh);
            else
            {
                data.ApplyToMesh(session.ActiveMesh);
                _strokeApplied = true;
            }
        }

        /// <summary>One mouse-move: the ray raycast in the press's picture, and a dab where it lands.</summary>
        /// <returns>False when the ray missed the picture: nothing changed.</returns>
        internal bool DragStroke(MeshEditorSession session, Ray worldRay)
        {
            BVHHit hit = _reach.Raycast(session, worldRay);
            if (hit.Valid) DragStroke(session, hit);
            return hit.Valid;
        }

        /// <summary>One mouse-move with its hit already found in the press's picture.</summary>
        internal void DragStroke(MeshEditorSession session, BVHHit hit)
            => ApplyErase(session, session.EditData, session.SculptBrush, hit);

        /// <summary>The release.</summary>
        internal void EndStroke(MeshEditorSession session)
        {
            _isDragging = false;
            _reach.End();
            // The release writes nothing the last tick did not mark (Core/MovedVertexLog.cs, S3).
            session.EditData.MovedVertices?.NextCommitAddsNoWrites();
            session.EditData.ApplyToMesh(session.ActiveMesh);
            session.EditData.MarkBVHDirty();
        }

        internal bool IsStroking => _isDragging;

        void PrepareTargets(MeshEditorSession session, EditableMeshData data)
        {
            int weldedCount = data.Weld.WeldedCount;
            Vector3[] srcPositions = _mode == EraseMode.Changes
                ? session.CleanPositions
                : session.GetBasisPositionsSplit();

            if (_targetWelded.Length < weldedCount) _targetWelded = new Vector3[weldedCount];
            if (srcPositions != null)
            {
                for (int w = 0; w < weldedCount; w++)
                    _targetWelded[w] = srcPositions[data.Weld.WeldedToOriginal[w][0]];
            }
            else
            {
                System.Array.Copy(data.WeldedPositions, _targetWelded, weldedCount);
            }
        }

        void ApplyErase(MeshEditorSession session, EditableMeshData data, SculptBrushSettings brush, BVHHit hit)
        {
            _reach.Measure(session, hit, brush.Radius, brush.Falloff, brush.SoftEnds);
            float[] mask = session.GetToolMaskWeights();
            float strength = brush.Strength;
            bool sideLock = session.SideLockX;
            SymmetryMap sideMap = sideLock ? session.SymmetryX : null;
            // Side Lock X keeps the side under the cursor, tick by tick, as it always has. Which
            // side is a mesh question, so it is the point's bind position at the press.
            float sideSign = sideLock && _reach.BindPointOf(hit, data).x < 0f ? -1f : 1f;

            // The direct part, then each carried part: the order the old per-centre passes ran in.
            BlendTowardTargets(data, _reach.Direct, mask, strength, sideLock, sideSign, sideMap);
            for (int axis = 0; axis < 3; axis++)
            {
                Footprint carried = _reach.Carried(axis);
                if (carried != null) BlendTowardTargets(data, carried, mask, strength, sideLock, sideSign, sideMap);
            }
            ApplyTick(session, data);
        }

        void BlendTowardTargets(EditableMeshData data, Footprint part, float[] mask, float strength,
            bool sideLock, float sideSign, SymmetryMap sideMap)
        {
            for (int i = 0; i < part.Count; i++)
            {
                int w = part.Welded[i];
                if (sideLock && !SculptAxisLock.IsOnBrushSide(w, sideSign, 0, data, sideMap)) continue;
                float wt = part.Weight[i];
                if (mask != null && (uint)w < (uint)mask.Length) wt *= mask[w];
                if (wt < FootprintMeasure.MinFalloff) continue;
                data.WeldedPositions[w] = Vector3.Lerp(data.WeldedPositions[w], _targetWelded[w], wt * strength);
                data.MarkDisplayVertexDirty(w);
            }
        }

        void HandleAdjustMode(MeshEditorSession session, SceneView sceneView, Event evt,
            SculptBrushSettings brush)
        {
            if (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag)
            {
                brush.UpdateAdjust(evt.mousePosition);
                evt.Use();
                sceneView.Repaint();
            }
            else if (evt.type == EventType.MouseDown && evt.button == 0)
            {
                brush.EndAdjust();
                evt.Use();
            }
            else if (evt.type == EventType.KeyDown)
            {
                if (evt.keyCode == KeyCode.Escape)
                    brush.CancelAdjust();
                else if (evt.keyCode == KeyCode.F || evt.keyCode == KeyCode.Return)
                    brush.EndAdjust();
                evt.Use();
            }
        }
    }
}
