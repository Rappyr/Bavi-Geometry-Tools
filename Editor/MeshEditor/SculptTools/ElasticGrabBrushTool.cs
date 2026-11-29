using BaviGeometry.Common;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// Elastic Grab brush: a grab with a wide, soft reach for organic deformation. The stroke is
    /// <see cref="GrabStroke"/>, shared with the Grab brush. Elastic differs in three settings:
    ///
    /// | Setting | Elastic | Why |
    /// |---|---|---|
    /// | Reach | 2.5 brush radii (the ring shows it) | A large, soft pull |
    /// | The curve's edge | The chosen curve out to 1.5 radii, then eased to zero at 2.5 (2.0.86) | Over 2.5 radii and a long drag, a curve that ends steeply (Sphere, Root, Constant) or on a corner (Linear, Inverse Square) showed as a fold at the reach. Eased, every curve ends flat; Smooth moves at most about 5 % of the drag less |
    /// | Connected Only | The vertices of the reach on the piece pressed, weighed by the straight line to the centre, as without it (2.0.89) | The only difference Connected Only makes is which pieces move; a walk along the surface opened a cut inside one piece (the owner's Trousers) |
    /// </summary>
    public class ElasticGrabBrushTool
    {
        /// <summary>How many brush radii an Elastic stroke reaches.</summary>
        internal const float ReachRadii = 2.5f;

        /// <summary>From this fraction of the reach (1.5 of the 2.5 radii) the curve is eased to zero.</summary>
        internal const float EaseFrom = 0.6f;

        readonly GrabStroke _stroke = new GrabStroke("Sculpt Elastic Grab", ReachRadii, easeFrom: EaseFrom);

        public void CancelDrag() => _stroke.Cancel();

        /// <summary>The session's end: the stroke is cancelled and its buffers go (GrabStroke.Drop). MeshEditorSceneViewHandler.DropToolsAfterSession calls it.</summary>
        internal void DropBuffers() => _stroke.Drop();

        /// <summary>How far a stroke reaches, in world units: 2.5 brush radii.</summary>
        internal float ReachRadius(SculptBrushSettings brush) => _stroke.ReachRadius(brush);

        public void OnSceneGUI(MeshEditorSession session, SceneView sceneView, Event evt)
            => _stroke.OnSceneGUI(session, sceneView, evt);

        // ── The stroke, after the raycast (see GrabBrushTool) ──

        internal void BeginStroke(MeshEditorSession session, BVHHit hit, bool pushPull) => _stroke.Begin(session, hit, pushPull);

        internal void DragStroke(MeshEditorSession session, Vector3 worldDelta) => _stroke.Drag(session, worldDelta);

        internal void EndStroke(MeshEditorSession session) => _stroke.End(session);

        internal bool IsStroking => _stroke.IsStroking;

        /// <summary>The stroke's affected set: welded index and composite weight, in the order written.</summary>
        internal void CopyAffected(List<int> welded, List<Vector3> compositeWeights) => _stroke.CopyAffected(welded, compositeWeights);

        /// <summary>For tests: the press's raw parts before Center Line shares them (GrabStroke.CopyRawParts).</summary>
        internal void CopyRawParts(List<int> welded, List<float> direct, List<Vector3> mirror) => _stroke.CopyRawParts(welded, direct, mirror);
    }
}
