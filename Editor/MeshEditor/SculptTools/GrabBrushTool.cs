using BaviGeometry.Common;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// Grab brush: click-drag to move the vertices within the brush radius, weighted by the
    /// falloff. The stroke itself — the reach measured in the picture, the mirror carried, the
    /// frames, and the mouse — is <see cref="GrabStroke"/>, shared with Elastic Grab. This class
    /// only configures it: a reach of one brush radius, weighed by the distance it was reached by.
    /// </summary>
    public class GrabBrushTool
    {
        readonly GrabStroke _stroke = new GrabStroke("Sculpt Grab", reachRadii: 1f);

        public void CancelDrag() => _stroke.Cancel();

        /// <summary>The session's end: the stroke is cancelled and its buffers go (GrabStroke.Drop). MeshEditorSceneViewHandler.DropToolsAfterSession calls it.</summary>
        internal void DropBuffers() => _stroke.Drop();

        /// <summary>How far a stroke reaches, in world units: the brush radius.</summary>
        internal float ReachRadius(SculptBrushSettings brush) => _stroke.ReachRadius(brush);

        public void OnSceneGUI(MeshEditorSession session, SceneView sceneView, Event evt)
            => _stroke.OnSceneGUI(session, sceneView, evt);

        // ── The stroke, after the raycast ──
        // OnSceneGUI is the only caller in the editor; tests and benchmarks call the
        // same three methods, so what they measure is the code a click runs, not a copy of it.

        /// <summary>The press: undo, the footprint, push/pull. <paramref name="pushPull"/> is Ctrl.</summary>
        internal void BeginStroke(MeshEditorSession session, BVHHit hit, bool pushPull) => _stroke.Begin(session, hit, pushPull);

        /// <summary>One mouse-move: the world-space drag since the press.</summary>
        internal void DragStroke(MeshEditorSession session, Vector3 worldDelta) => _stroke.Drag(session, worldDelta);

        /// <summary>The release.</summary>
        internal void EndStroke(MeshEditorSession session) => _stroke.End(session);

        internal bool IsStroking => _stroke.IsStroking;

        /// <summary>The stroke's affected set: welded index and composite weight, in the order written.</summary>
        internal void CopyAffected(List<int> welded, List<Vector3> compositeWeights) => _stroke.CopyAffected(welded, compositeWeights);

        /// <summary>For tests: the press's raw parts before Center Line shares them (GrabStroke.CopyRawParts).</summary>
        internal void CopyRawParts(List<int> welded, List<float> direct, List<Vector3> mirror) => _stroke.CopyRawParts(welded, direct, mirror);
    }
}
