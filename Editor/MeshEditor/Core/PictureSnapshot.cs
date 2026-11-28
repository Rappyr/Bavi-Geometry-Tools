using System;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE PICTURE AT THE PRESS, held for a stroke. The tick brushes — Erase and Spatial Smooth,
    /// and, since stage 5 (page 21's stage 4), the weight brushes — measure a footprint on
    /// every mouse-move, and
    /// the overlay moves under them while they work: the stroke edits it, the posed display
    /// refreshes at most ten times a second, and a single mesh clears it on every apply.
    /// Measuring against that would make the reach depend on the order of the ticks and on the
    /// throttle. So a stroke measures in the picture as it was when the user pressed.
    ///
    /// ITS RAYCAST (<see cref="Raycast"/>) is for one mesh only, where an apply clears the posed
    /// display and the live raycast would hit the bind mesh until the next repaint (TickReach
    /// says when it is used). Its cost is paid at the press (<see cref="PrepareRaycast"/>): a
    /// copy to split vertices and a refit of a tree kept from stroke to stroke, about 9 ms on an
    /// 80k mesh. Left to the first mouse-move it was a hitch in the middle of the drag. A stroke
    /// that never raycasts the copy never pays it (TickReach.Begin with raycastTheCopy false, for
    /// the weight brushes).
    ///
    /// One per session, reused stroke after stroke: its arrays, its grid and its tree are kept
    /// and refilled, and go with the session. The modal transform keeps one of its own, outside
    /// the session, and gives its buffers back at the session's end (<see cref="Drop"/>).
    /// </summary>
    internal sealed class PictureSnapshot
    {
        Vector3[] _welded = Array.Empty<Vector3>();
        int _count;
        bool _live;

        readonly PointGrid _grid = new PointGrid();
        bool _gridBuilt;

        Vector3[] _split = Array.Empty<Vector3>();
        BVHTree _tree;
        int[] _treeTriangles;
        bool _treeCurrent;

        /// <summary>True between <see cref="Capture"/> and <see cref="Release"/>.</summary>
        internal bool IsLive => _live;

        /// <summary>The picture at the press: world position of every welded vertex. Do not write to it.</summary>
        internal Vector3[] DisplayWelded => _welded;

        internal int Count => _count;

        /// <summary>Counts captures.</summary>
        internal int CaptureId { get; private set; }

        /// <summary>
        /// The Version and RestVersion of the picture this copy was taken from. The copy IS that
        /// picture, so a field measured on it is measured on the copy too: a modal transform's
        /// first Ctrl+Scroll re-weighs instead of measuring again.
        /// </summary>
        internal int SourceVersion { get; private set; }
        internal int SourceRestVersion { get; private set; }

        /// <summary>Copy the current picture. The caller has made it current (EnsurePictureCurrent).</summary>
        internal void Capture(Picture picture)
        {
            Vector3[] source = picture.DisplayWelded;
            _count = source?.Length ?? 0;
            if (_welded.Length < _count) _welded = new Vector3[_count];
            if (_count > 0) Array.Copy(source, _welded, _count);
            _gridBuilt = false;
            _treeCurrent = false;
            _live = true;
            CaptureId++;
            SourceVersion = picture.Version;
            SourceRestVersion = picture.RestVersion;
        }

        /// <summary>The stroke is over. The buffers stay for the next one.</summary>
        internal void Release() => _live = false;

        /// <summary>
        /// Not live, and the buffers go too: the copy, its grid, and the raycast's split copy and
        /// tree, with the tree's reference to the mesh's triangles. For a copy kept outside the
        /// session, at the session's end (the modal transform's, ModalTransformState.Drop). The
        /// next Capture allocates.
        /// </summary>
        internal void Drop()
        {
            _live = false;
            _welded = Array.Empty<Vector3>();
            _count = 0;
            _grid.Drop();
            _gridBuilt = false;
            _split = Array.Empty<Vector3>();
            _tree = null;
            _treeTriangles = null;
            _treeCurrent = false;
        }

        /// <summary>A grid over the snapshot with cells of <paramref name="cell"/> world metres, built on first use in the stroke.</summary>
        internal PointGrid Grid(float cell)
        {
            if (!_gridBuilt || _grid.Cell != cell)
            {
                _grid.Build(_welded, _count, cell);
                _gridBuilt = true;
            }
            return _grid;
        }

        /// <summary>
        /// Make <see cref="Raycast"/> ready for this capture: the welded picture spread to the
        /// split vertices, and the tree refitted to it (built on the session's first stroke).
        /// The press calls it, so a tick never pays for it.
        /// </summary>
        internal void PrepareRaycast(EditableMeshData data)
        {
            if (!_treeCurrent)
            {
                int splitCount = data.VertexCount;
                if (_split.Length != splitCount) { _split = new Vector3[splitCount]; _tree = null; }
                int[] originalToWelded = data.Weld.OriginalToWelded;
                for (int s = 0; s < splitCount; s++) _split[s] = _welded[originalToWelded[s]];
                if (_tree == null || !ReferenceEquals(_treeTriangles, data.Triangles))
                {
                    _tree = BVHTree.ForPicking(_split, data.Triangles);
                    _treeTriangles = data.Triangles;
                }
                // S3 (SpeedPaths.PartialRefit): only the branches over what the picture moved
                // since the last stroke, the same boxes bit for bit.
                else if (SpeedPaths.PartialRefit) _tree.RefitMoved(_split);
                else _tree.Refit(_split);
                _treeCurrent = true;
            }
        }

        /// <summary>
        /// What a tick's cursor is over in the snapshot: the same hit a press gets
        /// (MeshRaycast.RaycastWorld's display path) — the triangle, its barycentric weights and
        /// the world point — but against the picture the stroke measures in. Its ClosestPoint
        /// blends the LIVE effective positions, as a press's does; a tool that needs the bind
        /// point at the press blends its own copy (TickReach.BindPointOf).
        /// </summary>
        internal BVHHit Raycast(Ray worldRay, EditableMeshData data)
        {
            PrepareRaycast(data);
            BVHHit hit = _tree.Raycast(worldRay);
            if (!hit.Valid) return hit;
            int ti = hit.TriangleIndex * 3;
            Vector3[] effective = data.EffectivePositions;
            Vector3 bary = hit.Barycentric;
            Vector3 world = hit.ClosestPoint;
            hit.ClosestPoint = effective[data.Triangles[ti]] * bary.x
                             + effective[data.Triangles[ti + 1]] * bary.y
                             + effective[data.Triangles[ti + 2]] * bary.z;
            hit.DisplayWorldPoint = world;
            return hit;
        }

        /// <summary>
        /// Where a hit is in a picture: the hit triangle's corners in <paramref name="drawn"/>,
        /// blended by the hit's barycentric weights. Every raycast the editor makes carries the
        /// triangle and weights, so this is exact in every mode — P on or off, one mesh or
        /// several, a preview or not — and it never asks whether a world point "is set" (finding 44).
        ///
        /// A hit made by hand without them (a default BVHHit has triangle 0 and weights 0, which
        /// would blend to the world origin) falls back to its world point, or to its bind point
        /// through the edit frame.
        /// </summary>
        internal static Vector3 CentreOf(BVHHit hit, Vector3[] drawn, EditableMeshData data)
        {
            Vector3 bary = hit.Barycentric;
            int ti = hit.TriangleIndex * 3;
            bool hasTriangle = hit.TriangleIndex >= 0 && ti + 2 < data.Triangles.Length
                && Mathf.Abs(bary.x + bary.y + bary.z - 1f) < 1e-3f;
            if (!hasTriangle || drawn == null)
                return hit.DisplayWorldPoint != Vector3.zero ? hit.DisplayWorldPoint : data.LocalToWorld.MultiplyPoint3x4(hit.ClosestPoint);
            int[] toWelded = data.Weld.OriginalToWelded;
            return drawn[toWelded[data.Triangles[ti]]] * bary.x
                 + drawn[toWelded[data.Triangles[ti + 1]]] * bary.y
                 + drawn[toWelded[data.Triangles[ti + 2]]] * bary.z;
        }
    }
}
