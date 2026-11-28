using System;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    /// <summary>
    /// THE REACH OF A TICK BRUSH — a brush that measures again on every mouse-move: Erase and
    /// Spatial Smooth, and the weight brushes as stage 5 moves them here (page 21's stage 4).
    /// The press copies the picture (<see cref="PictureSnapshot"/>); every tick
    /// raycasts that copy and measures a ball of the brush radius, in world units, around the
    /// point under the cursor in it (Docs/21-two-spaces.md). The mirror is carried, not measured
    /// again: each vertex takes the direct weight of the vertex that drives it across each live
    /// plane (<see cref="MirrorCarry"/>); with MirrorMatch.Spatial an unpaired vertex takes the
    /// weight of its mirror image, placed in the copy at the press (Docs/34).
    ///
    /// WHY A COPY. The overlay moves under a tick brush while it works — the stroke edits it, a
    /// posed display refreshes at most ten times a second, a single mesh clears it on every apply.
    /// Measuring against that would make the reach depend on the order of the ticks and on the
    /// throttle. The copy is the picture the user pressed on.
    ///
    /// WHAT IS FIXED AT THE PRESS: the picture, the bind positions, which mirror axes are live
    /// and the carry map of each. A map rebuilt during the stroke (an axis toggled off and on)
    /// would have found its links in positions the stroke had already moved.
    ///
    /// WHERE A TICK'S CURSOR POINTS. The cursor points at what is drawn now, and the tick
    /// measures where that point of the surface was at the press: the hit's triangle and
    /// weights, blended in the copy (PictureSnapshot.CentreOf). In a multi-mesh session the live
    /// picture is always what is drawn, and its raycast costs nothing extra. With ONE mesh an
    /// apply clears the posed display (finding 36), and until the next repaint the live raycast
    /// would fall back to the bind mesh, which is not where anything is drawn; there the tick
    /// raycasts the copy instead, whose tree is refitted once at the press (about 9 ms on 80k,
    /// where the live raycast refitted the bind tree on every tick). A brush that never asks
    /// this reach to raycast passes false to <see cref="Begin"/> and skips that refit: a weight
    /// brush gets its hit from the Scene view's own raycast, and its stroke never applies
    /// positions, which is what clears a single mesh's posed display.
    ///
    /// The footprints are geometry only. Erase and Smooth apply the mask and Side Lock X where
    /// they write, to the direct and the carried weight by the same expression. The weight
    /// brushes have no tool mask; they drop the far side from each part before it is cut per
    /// mesh (SculptAxisLock.KeepOnBrushSide, the same side test).
    /// </summary>
    internal sealed class TickReach
    {
        PictureSnapshot _picture;
        bool _raycastTheCopy;
        readonly Footprint _direct = new Footprint();
        readonly Footprint[] _carried = { new Footprint(), new Footprint(), new Footprint() };
        readonly CarryMap[] _maps = new CarryMap[3];
        readonly ImagePlacement[] _images = { new ImagePlacement(), new ImagePlacement(), new ImagePlacement() };
        Vector3[] _bindAtPress = Array.Empty<Vector3>();

        /// <summary>The last tick's direct footprint, weighed.</summary>
        internal Footprint Direct => _direct;

        /// <summary>The last tick's footprint carried across <paramref name="axis"/>, or null when that axis is not live this stroke.</summary>
        internal Footprint Carried(int axis) => _maps[axis] != null ? _carried[axis] : null;

        /// <summary>
        /// The press's copy of the picture, or null between strokes. The weight brushes check that
        /// it covers every vertex of the session before they measure in it (WeightBrushReach.Begin).
        /// </summary>
        internal PictureSnapshot Snapshot => _picture;

        /// <summary>
        /// The welded bind positions at the press, before the stroke moved anything. The mirror
        /// images are placed from them; Spatial Smooth's kernel measures in them. Do
        /// not write to it. Longer than the mesh when an earlier stroke's mesh was larger.
        /// </summary>
        internal Vector3[] BindAtPress => _bindAtPress;

        /// <summary>
        /// The press, once the session's symmetry maps (and with them the carry) are up to date:
        /// Erase and Smooth call it after RecordUndo, which does that upkeep; the weight brushes
        /// call it through WeightBrushReach.Begin, which first calls
        /// MeshEditorSession.EnsureSymmetryMapsForStroke (their RecordUndo comes later, runs inside
        /// a mesh view with several meshes, and never runs for a refused press). Copy the picture
        /// and the bind positions, make the copy's raycast ready when asked, and fix the live
        /// mirror axes and their maps for the whole stroke.
        /// </summary>
        /// <param name="raycastTheCopy">
        /// True (Erase, Smooth): with one mesh, ticks raycast the copy, so its tree is made ready
        /// here. False (the weight brushes): <see cref="Raycast"/> is never asked, so nothing is
        /// refitted; were it asked, it would raycast the live picture. With several meshes the
        /// live picture is always raycast, whatever this says.
        /// </param>
        internal void Begin(MeshEditorSession session, bool raycastTheCopy = true)
        {
            EditableMeshData data = session.EditData;
            _picture = session.BeginStrokePicture();
            _raycastTheCopy = raycastTheCopy && session.EditSet.Owners.Count < 2;
            if (_raycastTheCopy) _picture.PrepareRaycast(data);
            int count = data.Weld.WeldedCount;
            if (_bindAtPress.Length < count) _bindAtPress = new Vector3[count];
            Array.Copy(data.WeldedPositions, _bindAtPress, count);
            for (int axis = 0; axis < 3; axis++)
            {
                _maps[axis] = session.IsMirrorAxisActive(axis) ? session.CarryMapFor(axis) : null;
                // MirrorMatch.Spatial (Docs/34): the unpaired vertices' mirror images, placed in the
                // copy once for the stroke and measured on every tick beside the vertices.
                MirrorImages images = _maps[axis] != null ? session.MirrorImagesFor(axis) : null;
                if (images != null) session.PlaceMirrorImages(images, _bindAtPress, _picture.DisplayWelded, _images[axis]);
                else _images[axis].Clear();
            }
        }

        /// <summary>What a tick's ray hits on the surface as drawn: its triangle and weights, which <see cref="Measure"/> locates in the copy.</summary>
        internal BVHHit Raycast(MeshEditorSession session, Ray worldRay)
            => _raycastTheCopy ? _picture.Raycast(worldRay, session.EditData) : session.RaycastPicture(worldRay);

        /// <summary>
        /// Where a hit is in bind space at the press: its triangle's corners in
        /// <see cref="BindAtPress"/>, blended by its weights. For mesh questions about the point
        /// under the cursor — which side of a plane it is on, for Side Lock X.
        /// </summary>
        internal Vector3 BindPointOf(BVHHit hit, EditableMeshData data)
        {
            Vector3 bary = hit.Barycentric;
            int ti = hit.TriangleIndex * 3;
            if (hit.TriangleIndex < 0 || ti + 2 >= data.Triangles.Length || Mathf.Abs(bary.x + bary.y + bary.z - 1f) > 1e-3f)
                return hit.ClosestPoint;
            int[] toWelded = data.Weld.OriginalToWelded;
            return _bindAtPress[toWelded[data.Triangles[ti]]] * bary.x
                 + _bindAtPress[toWelded[data.Triangles[ti + 1]]] * bary.y
                 + _bindAtPress[toWelded[data.Triangles[ti + 2]]] * bary.z;
        }

        /// <summary>
        /// One tick: the ball of <paramref name="radius"/> world units around the hit as drawn at
        /// the press, weighed by <paramref name="falloff"/>, and its carried mirrors. With
        /// <paramref name="soft"/> the curve's ends are soft (Soft Ends, 2.0.89): the geometry
        /// brushes pass it, the weight brushes never do.
        /// </summary>
        internal void Measure(MeshEditorSession session, BVHHit hit, float radius, FalloffType falloff, bool soft = false)
        {
            Vector3 centre = PictureSnapshot.CentreOf(hit, _picture.DisplayWelded, session.EditData);
            _picture.Grid(radius).Ball(centre, radius, _direct);
            _direct.Weigh(radius, falloff, 1f, soft);
            for (int axis = 0; axis < 3; axis++)
            {
                if (_maps[axis] != null)
                {
                    MirrorCarry.Carry(_direct, _maps[axis], _carried[axis]);
                    _images[axis].AddBallFromGrid(centre, radius, falloff, _carried[axis], soft);
                }
                else _carried[axis].Clear();
            }
        }

        /// <summary>The release. The buffers stay for the next stroke.</summary>
        internal void End()
        {
            _picture?.Release();
            _picture = null;
            _direct.Clear();
            for (int axis = 0; axis < 3; axis++) { _carried[axis].Clear(); _maps[axis] = null; _images[axis].Clear(); }
        }

        /// <summary>A cancel or the session's end: the release, and the buffers go too.</summary>
        internal void Drop()
        {
            End();
            foreach (ImagePlacement placement in _images) placement.Drop();
            // The footprints too: End only clears them, which keeps arrays as long as the largest
            // reach (found when SessionEndReleaseTests began stroking Shape Smooth, S3).
            _direct.Drop();
            foreach (Footprint carried in _carried) carried.Drop();
            _bindAtPress = Array.Empty<Vector3>();
        }
    }
}
