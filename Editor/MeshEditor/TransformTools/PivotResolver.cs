using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

// Parent namespace for MeshEditorSession, PivotMode, EditorTool
using BaviGeometry.MeshEditor;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// Computes the pivot point for transform operations based on the current pivot mode.
    /// </summary>
    public static class PivotResolver
    {
        /// <summary>
        /// The pivot where the selection is drawn: each selected vertex's edited position through
        /// its own frame — its skin frame with Skinned Display on, its mesh's live frame with it off
        /// — which is exactly where the drag puts it (DragCache.FillWorld). A preview drawn over
        /// the selection does not move it: a transform turns the edited vertices about this
        /// point, and a pivot on the previewed surface would add a translation of the preview's
        /// offset. In a multi-mesh session with P off it follows each mesh's live frame, so the
        /// pivot stays on the overlay after the avatar moves (finding 37).
        /// </summary>
        public static Vector3 Resolve(MeshEditorSession session)
        {
            var sel = session.Selection;
            if (!sel.HasSelection)
                return Vector3.zero;
            if (session.Pivot == PivotMode.Active && sel.ActiveVertex >= 0)
                return Drawn(session, sel.ActiveVertex);
            Vector3 sum = Vector3.zero;
            int count = 0;
            foreach (int w in sel.Selected) { sum += Drawn(session, w); count++; }
            return count > 0 ? sum / count : Vector3.zero;
        }

        /// <summary>
        /// Where the selection is SEEN: the picture's positions, which include a shape preview
        /// layered over the edited shape (another shape's slider on). The gizmo, the modal's guides
        /// and the proportional ring stand here, so they sit on the dots (the owner's report on
        /// 2.0.52: with another shape shown the gizmo stood off the selection). The transform
        /// still turns and scales about <see cref="Resolve"/>, the edited positions' point: a
        /// rotation about the previewed point would also shift the edited shape by the preview's
        /// offset. A move is the same world delta from either point. Equal to <see cref="Resolve"/>
        /// when nothing is layered.
        /// </summary>
        public static Vector3 ResolveDrawn(MeshEditorSession session)
        {
            var sel = session.Selection;
            if (!sel.HasSelection) return Vector3.zero;
            if (session.Picture == null || session.InOwnerContext) return Resolve(session);
            Vector3[] drawn = session.Picture.SourceWelded(out Matrix4x4 m);
            if (drawn == null) return Resolve(session);
            if (session.Pivot == PivotMode.Active && sel.ActiveVertex >= 0)
                return (uint)sel.ActiveVertex < (uint)drawn.Length ? m.MultiplyPoint3x4(drawn[sel.ActiveVertex]) : Resolve(session);
            Vector3 sum = Vector3.zero;
            int count = 0;
            foreach (int w in sel.Selected)
            {
                if ((uint)w >= (uint)drawn.Length) return Resolve(session);
                sum += m.MultiplyPoint3x4(drawn[w]);
                count++;
            }
            return count > 0 ? sum / count : Vector3.zero;
        }

        /// <summary>
        /// The same pivot in the edit frame — bind positions times the session's edit frame —
        /// which is the space the mirror rings are laid out in before they are drawn.
        /// </summary>
        public static Vector3 ResolveInEditFrame(MeshEditorSession session)
        {
            var sel = session.Selection;
            var data = session.EditData;
            if (!sel.HasSelection)
                return Vector3.zero;
            if (session.Pivot == PivotMode.Active && sel.ActiveVertex >= 0)
                return data.GetWorldPosition(sel.ActiveVertex);
            Vector3 sum = Vector3.zero;
            int count = 0;
            foreach (int w in sel.Selected) { sum += data.GetWorldPosition(w); count++; }
            return count > 0 ? sum / count : Vector3.zero;
        }

        static bool _frameFallbackReported;

        static Vector3 Drawn(MeshEditorSession session, int welded)
        {
            var data = session.EditData;
            int split = data.Weld.WeldedToOriginal[welded][0];
            Matrix4x4 frame = session.UsableEditToWorldOfSplit(split, ref _frameFallbackReported, "the transform pivot");
            return frame.MultiplyPoint3x4(data.WeldedPositions[welded]);
        }

        /// <summary>
        /// Compute the gizmo handle rotation for the current selection, respecting
        /// session.Orientation (Global/Local/Normal). When skinned display is active,
        /// Local/Normal are computed against the posed mesh so gizmos track the bones.
        /// </summary>
        public static Quaternion ResolveHandleRotation(MeshEditorSession session)
        {
            var sel = session.Selection;
            var data = session.EditData;
            if (!sel.HasSelection) return Quaternion.identity;

            bool useSkinned = session.SkinnedDisplayActive;

            switch (session.Orientation)
            {
                case TransformOrientation.Global:
                    return Quaternion.identity;

                case TransformOrientation.Local:
                    if (useSkinned)
                    {
                        Matrix4x4 bone = GetDrivingBoneMatrix(session);
                        return ExtractRotation(bone);
                    }
                    return session.ActiveRenderer != null
                        ? session.ActiveRenderer.transform.rotation
                        : Quaternion.identity;

                case TransformOrientation.Normal:
                {
                    Vector3 worldNormal = ComputeAverageWorldNormal(session, useSkinned);
                    if (worldNormal.sqrMagnitude < 1e-8f)
                        return Quaternion.identity;
                    worldNormal.Normalize();
                    // Gizmo +Z points along the averaged vertex normal (Blender convention).
                    Vector3 upRef = Mathf.Abs(worldNormal.y) > 0.99f ? Vector3.forward : Vector3.up;
                    return Quaternion.LookRotation(worldNormal, upRef);
                }

                default:
                    return Quaternion.identity;
            }
        }

        static Vector3 ComputeAverageWorldNormal(MeshEditorSession session, bool useSkinned)
        {
            var data = session.EditData;
            var sel = session.Selection;
            if (data.Normals == null || data.Normals.Length == 0)
                return Vector3.up;

            Vector3 sum = Vector3.zero;
            foreach (int w in sel.Selected)
            {
                int[] copies = data.Weld.WeldedToOriginal[w];
                if (copies == null || copies.Length == 0) continue;

                // Average normals across split copies first (handles split-edge vertices).
                Vector3 local = Vector3.zero;
                for (int i = 0; i < copies.Length; i++)
                    local += data.Normals[copies[i]];
                if (local.sqrMagnitude < 1e-12f) continue;
                local.Normalize();

                Vector3 world;
                if (useSkinned)
                {
                    // The drag's frame for this vertex, with its fallback (the helper below): a
                    // vertex on a bone scaled to zero has no skin frame to turn its normal by. It
                    // used to be skipped, and a selection of only such vertices left the gizmo
                    // world-aligned (identity) while the drag ran in its mesh's frame.
                    world = QuietUsableFrame(session, copies[0]).MultiplyVector(local);
                }
                else
                {
                    world = data.LocalToWorld.MultiplyVector(local);
                }
                if (world.sqrMagnitude < 1e-12f) continue;
                sum += world.normalized;
            }
            return sum;
        }

        static Matrix4x4 GetDrivingBoneMatrix(MeshEditorSession session)
        {
            var data = session.EditData;
            int w = ResolveDrivingVertex(session);
            // The index can outlive the buffer it came from, so it is checked against the weld map
            // rather than trusted — the edit frame is a correct answer and an exception is not.
            if (w < 0 || data.Weld == null || w >= data.Weld.WeldedToOriginal.Length)
                return data.LocalToWorld;
            int[] copies = data.Weld.WeldedToOriginal[w];
            if (copies == null || copies.Length == 0) return data.LocalToWorld;

            // Finding 25's guard, at the gizmo. A vertex on a bone scaled to zero, or one with no
            // bone weight, blends to a frame with no 3x3 part; DragCache puts that through
            // MeshEditorSession.UsableEditToWorldOfSplit and converts the drag in its own mesh's
            // frame instead (the edit frame with one mesh). Without the same test here the
            // unusable frame reached ExtractRotation, whose zero-column check
            // returned Quaternion.identity — so the gizmo went WORLD-aligned while the drag went
            // through the edit frame, and the two halves of one drag sat in two different frames.
            // Identity is not a neutral answer, it is a different one; it is only the same answer
            // on an avatar square to the world, which is why this was invisible. The fallback is
            // the drag's, through the drag's own helper: the driving vertex's own mesh frame,
            // which with several meshes is not the session's edit frame (finding 43). The two
            // fall-throughs above have no vertex, so they answer with the edit frame.
            return QuietUsableFrame(session, copies[0]);
        }

        /// <summary>
        /// The drag's frame for split vertex <paramref name="split"/> with its one fallback
        /// (MeshEditorSession.UsableEditToWorldOfSplit), without the Console line. The gizmo is
        /// worked out on every repaint, so the line would come once a frame; the flag is set
        /// beforehand so it never does. DragCache says it once for the drag itself, which is the
        /// moment the user can act on.
        /// </summary>
        static Matrix4x4 QuietUsableFrame(MeshEditorSession session, int split)
        {
            bool alreadyReported = true;
            return session.UsableEditToWorldOfSplit(split, ref alreadyReported, null);
        }

        /// <summary>
        /// Which vertex's skin frame the gizmo is oriented by: the driving vertex, which the drag
        /// is converted through too. One rule for both (TransformTools/DrivingVertex.cs); resolve
        /// them from two vertices and the two halves of one drag sit in two bone frames, with
        /// nothing said in the Console and nothing visibly wrong until the rig is posed.
        ///
        /// One frame for the whole gizmo, deliberately: per-vertex frames are Option C on
        /// Docs/20-editing-a-posed-mesh.md and are not authorised.
        /// </summary>
        static int ResolveDrivingVertex(MeshEditorSession session) => DrivingVertex.Resolve(session);

        static Quaternion ExtractRotation(Matrix4x4 m)
        {
            Vector3 forward = m.GetColumn(2);
            Vector3 upward = m.GetColumn(1);
            if (forward.sqrMagnitude < 1e-8f || upward.sqrMagnitude < 1e-8f)
                return Quaternion.identity;
            return Quaternion.LookRotation(forward, upward);
        }
    }
}
