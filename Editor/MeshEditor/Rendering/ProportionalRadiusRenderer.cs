using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.TransformTools;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using BaviGeometry.MeshEditor;

namespace BaviGeometry.MeshEditor.Rendering
{
    /// <summary>
    /// Draws the proportional editing radius indicator.
    /// </summary>
    public static class ProportionalRadiusRenderer
    {
        static readonly Color RadiusColor = new Color(0.9f, 0.9f, 0.9f, 0.6f);
        static readonly Color RadiusColorFaint = new Color(0.9f, 0.9f, 0.9f, 0.2f);
        static readonly Color MirrorRadiusColor = new Color(0.4f, 0.75f, 1f, 0.4f);

        public static void Draw(MeshEditorSession session)
        {
            if (!session.Proportional.Enabled) return;
            if (!session.Selection.HasSelection) return;

            // Where the selection is seen (a layered shape preview included): the field measures its
            // reach in the picture, so the ring is drawn there too.
            Vector3 pivot = TransformTools.PivotResolver.ResolveDrawn(session);
            float radius = session.Proportional.Radius;
            Camera cam = Camera.current;
            if (cam == null) return;

            Vector3 forward = cam.transform.forward;

            // Main radius ring at the selection pivot
            Handles.color = RadiusColor;
            Handles.DrawWireDisc(pivot, forward, radius);
            Handles.DrawWireDisc(pivot, forward, radius * 0.998f);
            Handles.DrawWireDisc(pivot, forward, radius * 1.002f);

            Handles.color = RadiusColorFaint;
            Handles.DrawWireDisc(pivot, cam.transform.up, radius);
            Handles.DrawWireDisc(pivot, cam.transform.right, radius);

            // Mirror radius rings: where the field's mirror lands. The field is carried across each
            // plane a drag mirrors (Side Lock X turns X off), each selected vertex's weight going to
            // the vertices it drives (Core/CarryMap). So a ring sits at the mean of where those
            // vertices are DRAWN, and there is none when the selection drives nothing across the
            // plane (a mesh with no counterpart there, a separate mesh). It used to be the bind
            // mirror of the pivot put through one frame, which on a merged mesh could be another
            // mesh's part, and it showed X under Side Lock X.
            MirrorRingCentres(session, _ringOn, _ringCentre);
            for (int axis = 0; axis < 3; axis++)
            {
                if (!_ringOn[axis]) continue;
                Vector3 centre = _ringCentre[axis];
                if (Vector3.Distance(pivot, centre) < 0.001f) continue;
                Handles.color = MirrorRadiusColor;
                Handles.DrawWireDisc(centre, forward, radius);
                Handles.DrawWireDisc(centre, forward, radius * 0.998f);
                Handles.DrawWireDisc(centre, forward, radius * 1.002f);
            }
        }

        static readonly System.Collections.Generic.List<int> _anchored = new System.Collections.Generic.List<int>();
        const int MaxOwnImages = 64;   // selected vertices whose own mirror image places the ring, at most, per repaint
        static readonly bool[] _ringOn = new bool[3];
        static readonly Vector3[] _ringCentre = new Vector3[3];

        /// <summary>
        /// The proportional mirror rings' centres, per axis: whether one is drawn
        /// (<paramref name="on"/>) and its <see cref="MirrorCentre(MeshEditorSession, CarryMap, MirrorImages, Vector3[], out Vector3)"/>.
        /// Internal for the speed pass's identity test, since Draw needs a Scene view.
        ///
        /// THE PICTURE (SpeedPaths.RingsFrameTheirOwnVertices; Docs/34, S3 fix 7). The old path
        /// read the whole picture first, which with one mesh and P off frames every vertex on every
        /// repaint (and during a drag nothing else does). The new path asks the picture for the
        /// vertices it adds up only (Picture.DisplayWeldedAt), each the value the whole array would
        /// hold there, added in the same order.
        /// </summary>
        internal static void MirrorRingCentres(MeshEditorSession session, bool[] on, Vector3[] centres)
        {
            for (int axis = 0; axis < 3; axis++) on[axis] = false;
            bool own = SpeedPaths.RingsFrameTheirOwnVertices;
            Picture picture = session.Picture;
            Vector3[] drawn = own ? null : picture.DisplayWelded;
            int drawnCount = own ? picture.DisplayWeldedCount : drawn != null ? drawn.Length : -1;
            if (drawnCount < 0) return;
            for (int axis = 0; axis < 3; axis++)
            {
                if (!session.IsMirrorAxisActive(axis)) continue;
                if (!MirrorCentre(session, session.CarryMapFor(axis), session.MirrorImagesFor(axis), drawn, own ? picture : null, drawnCount, out Vector3 centre)) continue;
                on[axis] = true;
                centres[axis] = centre;
            }
        }

        /// <summary>
        /// The mean drawn position of the vertices the selection drives across one plane: their
        /// partners, and with Mirror Match Spatial the vertices whose mirror images they anchor
        /// (Docs/34); false when it drives none.
        /// </summary>
        internal static bool MirrorCentre(MeshEditorSession session, CarryMap carry, MirrorImages images, Vector3[] drawn, out Vector3 centre)
            => MirrorCentre(session, carry, images, drawn, null, drawn.Length, out centre);

        /// <summary>The same, reading each drawn position from <paramref name="drawn"/>, or from <paramref name="picture"/> one vertex at a time when it is null.</summary>
        static bool MirrorCentre(MeshEditorSession session, CarryMap carry, MirrorImages images, Vector3[] drawn, Picture picture, int drawnCount,
            out Vector3 centre)
        {
            centre = Vector3.zero;
            if (carry == null) return false;
            int count = 0;
            int n = carry.Offsets.Length - 1;
            foreach (int s in session.Selection.Selected)
            {
                if ((uint)s >= (uint)n) continue;
                for (int k = carry.Offsets[s]; k < carry.Offsets[s + 1]; k++)
                {
                    int r = carry.Receivers[k];
                    if (r == s || (uint)r >= (uint)drawnCount) continue;   // a centre vertex mirrors onto itself
                    centre += drawn != null ? drawn[r] : picture.DisplayWeldedAt(r);
                    count++;
                }
                if (images == null) continue;
                images.ReceiversOf(s, _anchored);
                foreach (int r in _anchored)
                {
                    // A self link (nothing of its mesh across the plane, 2026-11-29) is not the other side.
                    if (r == s || (uint)r >= (uint)drawnCount) continue;
                    centre += drawn != null ? drawn[r] : picture.DisplayWeldedAt(r);
                    count++;
                }
            }
            if (count == 0 && images != null)
            {
                // With exact twins only, a selection on a sloppy export may drive nobody by the pairs and anchor nobody:
                // the ring then sits at the selection's own mirror images (each through its own frame, exact at rest),
                // from the first few selected, so a large selection costs no more than a few frames a repaint.
                int axis = images.Axis, asked = 0;
                foreach (int s in session.Selection.Selected)
                {
                    if ((uint)s >= (uint)drawnCount) continue;
                    if (++asked > MaxOwnImages) break;
                    Vector3 at = drawn != null ? drawn[s] : picture.DisplayWeldedAt(s);
                    if (!SculptBrushRenderer.OwnMirrorImage(session, s, axis, at, out Vector3 image)) continue;
                    centre += image;
                    count++;
                }
            }
            if (count == 0) return false;
            centre /= count;
            return true;
        }
    }
}
