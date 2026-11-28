using System;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// WHERE THE MIRROR IMAGES ARE DRAWN, for one stroke or one proportional field (Docs/34, stage
    /// S2). Each linked unpaired vertex's image is the reflection of its bind position; it is drawn
    /// where its anchor is drawn, offset through the anchor's frame:
    ///
    ///     image (bind)    = reflect(bind[receiver])
    ///     image (picture) = picture[anchor] + frame(anchor) · (image − bind[anchor])
    ///
    /// A linear-blend skin is linear in the position for a fixed blend, so this is exactly where the
    /// image would be drawn if it were skinned like its anchor; at the bind pose, where every frame
    /// is the edit frame, it is the edit frame applied to the image. Then the image is measured like
    /// any vertex: a ball around the brush, the distance to the nearest selected vertex. With
    /// Connected Only an image counts on its anchor's piece, where it lies on the surface (2.0.89).
    /// Each image's weight goes to its receiver, with the anchor as the driver (whose frame the
    /// write takes, the mirror rule).
    ///
    /// Placed once per press (the brushes), or when the picture, the bind positions or the links
    /// change (the proportional field). Buffers are kept from use to use.
    /// </summary>
    internal sealed class ImagePlacement
    {
        /// <summary>The links placed, or null when nothing is placed.</summary>
        internal MirrorImages Links { get; private set; }

        /// <summary>Per link: where the image is drawn, how far it is from its anchor in bind units, and whether it is still within reach.</summary>
        internal Vector3[] Picture = Array.Empty<Vector3>();
        internal float[] Offset = Array.Empty<float>();
        internal bool[] Live = Array.Empty<bool>();

        /// <summary>Links an edit has moved out of reach since they were built.</summary>
        internal int Stale { get; private set; }

        // The live images, packed, for a grid (the tick brushes).
        Vector3[] _livePicture = Array.Empty<Vector3>();
        int[] _liveLink = Array.Empty<int>();
        int _liveCount;
        readonly PointGrid _grid = new PointGrid();
        float _gridCell = -1f;
        readonly Footprint _scratch = new Footprint();

        internal int LiveCount => _liveCount;

        internal void Clear()
        {
            Links = null;
            Stale = 0;
            _liveCount = 0;
            _gridCell = -1f;
        }

        /// <summary>The buffers go too (a tool's Drop at the session's end).</summary>
        internal void Drop()
        {
            Clear();
            Picture = Array.Empty<Vector3>();
            Offset = Array.Empty<float>();
            Live = Array.Empty<bool>();
            _livePicture = Array.Empty<Vector3>();
            _liveLink = Array.Empty<int>();
            _grid.Drop();
        }

        /// <summary>
        /// Place every image of <paramref name="links"/>: <paramref name="bind"/> the bind positions
        /// now, <paramref name="picture"/> where every vertex is drawn, <paramref name="anchorFrame"/>
        /// the frame that draws a welded vertex (edit space to world).
        /// </summary>
        internal void Place(MirrorImages links, Vector3[] bind, Vector3[] picture, Func<int, Matrix4x4> anchorFrame)
        {
            Clear();
            if (links == null) return;
            Links = links;
            int n = links.Count;
            if (Picture.Length < n)
            {
                Picture = new Vector3[n];
                Offset = new float[n];
                Live = new bool[n];
                _livePicture = new Vector3[n];
                _liveLink = new int[n];
            }
            int axis = links.Axis;
            int stale = 0;
            for (int i = 0; i < n; i++)
            {
                int r = links.Receivers[i], a = links.Anchors[i];
                if ((uint)r >= (uint)bind.Length || (uint)a >= (uint)bind.Length || (uint)a >= (uint)picture.Length)
                {
                    Live[i] = false;
                    stale++;
                    continue;
                }
                Vector3 image = bind[r];
                image[axis] = -image[axis];
                Vector3 offset = image - bind[a];
                float length = offset.magnitude;
                if (length > links.Reach)
                {
                    Live[i] = false;
                    stale++;
                    continue;
                }
                Picture[i] = picture[a] + anchorFrame(a).MultiplyVector(offset);
                Offset[i] = length;
                Live[i] = true;
                _livePicture[_liveCount] = Picture[i];
                _liveLink[_liveCount] = i;
                _liveCount++;
            }
            Stale = stale;
            if (stale > 0) links.NeedsRebuild = true;
        }

        /// <summary>
        /// The images within <paramref name="reach"/> of <paramref name="centre"/>, straight line,
        /// weighed by the footprint's rule and appended to <paramref name="into"/>: receiver,
        /// distance, weight, and the anchor as the source. In link order (ascending receiver).
        /// <paramref name="easeFrom"/> is the stroke's (Footprint.WeightAt), so an image and a vertex
        /// at the same distance still get the same weight. With <paramref name="piece"/> (Connected
        /// Only) only images on piece <paramref name="keepPiece"/> count: <see cref="OnPiece"/>.
        /// </summary>
        internal void AddBall(Vector3 centre, float reach, FalloffType falloff, float easeFrom, Footprint into,
            int[] piece = null, int keepPiece = -1, bool soft = false)
        {
            if (Links == null) return;
            float inv = reach > 0f ? 1f / reach : 0f;
            float reachSq = reach * reach;
            for (int k = 0; k < _liveCount; k++)
            {
                Vector3 p = _livePicture[k];
                float dx = p.x - centre.x, dy = p.y - centre.y, dz = p.z - centre.z;
                float sq = dx * dx + dy * dy + dz * dz;
                if (sq > reachSq) continue;
                int i = _liveLink[k];
                if (piece != null && !OnPiece(i, piece, keepPiece)) continue;
                float distance = Mathf.Sqrt(sq);
                if (!Footprint.WeightAt(distance, reach, inv, falloff, easeFrom, soft, out float weight)) continue;
                into.Add(Links.Receivers[i], distance, weight, Links.Anchors[i]);
            }
        }

        /// <summary>
        /// The same for a tick brush, through a grid over the images built at the first tick of a
        /// radius (a tick asks every mouse-move). Grid order: cell by cell, as the snapshot's.
        /// </summary>
        internal void AddBallFromGrid(Vector3 centre, float reach, FalloffType falloff, Footprint into, bool soft = false)
        {
            if (Links == null || _liveCount == 0) return;
            if (_gridCell != reach)
            {
                _grid.Build(_livePicture, _liveCount, reach);
                _gridCell = reach;
            }
            _grid.Ball(centre, reach, _scratch);
            float inv = reach > 0f ? 1f / reach : 0f;
            for (int e = 0; e < _scratch.Count; e++)
            {
                int i = _liveLink[_scratch.Welded[e]];
                float distance = _scratch.DistanceWorld[e];
                if (!Footprint.WeightAt(distance, reach, inv, falloff, 1f, soft, out float weight)) continue;
                into.Add(Links.Receivers[i], distance, weight, Links.Anchors[i]);
            }
        }

        /// <summary>
        /// Connected Only: link <paramref name="link"/>'s image is on piece <paramref name="keepPiece"/>
        /// when its anchor is, and it lies on the surface there (within
        /// <see cref="MirrorImages.SurfaceReach"/> of its anchor): an image floating clear of the
        /// other side is on no piece.
        /// </summary>
        bool OnPiece(int link, int[] piece, int keepPiece)
            => Offset[link] <= Links.SurfaceReach && piece[Links.Anchors[link]] == keepPiece;

        /// <summary>
        /// Proportional editing: each live image's distance to its nearest selected vertex, up to
        /// <paramref name="cutoff"/>, unweighed (the field weighs later, and again when only the
        /// radius changes). <paramref name="sources"/> is a tree over the selection in the picture.
        /// With <paramref name="piece"/> (Connected Only) the tree holds the selection on piece
        /// <paramref name="keepPiece"/> only, and only images on that piece count
        /// (<see cref="OnPiece"/>); they are appended, one piece after another.
        /// </summary>
        internal void MeasureToSources(KDTree sources, float cutoff, Footprint into, int[] piece = null, int keepPiece = -1)
        {
            if (piece == null) into.Clear();
            if (Links == null || sources == null) return;
            float cutoffSq = cutoff * cutoff;
            for (int k = 0; k < _liveCount; k++)
            {
                int i = _liveLink[k];
                if (piece != null && !OnPiece(i, piece, keepPiece)) continue;
                int source = sources.FindNearest(Picture[i], cutoffSq, out float sq);
                if (source < 0) continue;
                float distance = Mathf.Sqrt(sq);
                if (distance <= cutoff) into.Add(Links.Receivers[i], distance, Links.Anchors[i]);
            }
        }

    }
}
