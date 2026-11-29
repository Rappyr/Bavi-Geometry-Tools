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
    /// Connected Only an image counts on its anchor's piece, where it lies on the surface (2.0.89),
    /// and only for a receiver on that piece or its mirror image (MirrorPieces, 2026-11-28).
    /// Each image's weight goes to its receiver, with the anchor as the driver (whose frame the
    /// write takes, the mirror rule).
    ///
    /// SINCE 2026-11-29 (exact twins only; Docs/52):
    ///
    /// | Case | Placed through | Why |
    /// |---|---|---|
    /// | A link to a vertex across the plane | the anchor's frame, as before | it follows the other side as drawn |
    /// | A self link (nothing of its mesh across the plane; MirrorImages.IsSelf) | the receiver's own frame | the owner's "It follows"; exact at rest |
    /// | Connected Only, the anchor on another piece or off the surface, the receiver on the pressed piece or its mirror | the receiver's own frame | before, it got nothing: a hole or a crease where a layer lies on the other side (Docs/52, section 2) |
    ///
    /// Placed once per press (the brushes; Grab only near its ball, <see cref="PlaceNear"/>), or when
    /// the picture, the bind positions or the links change (the proportional field). Buffers are kept
    /// from use to use.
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

        // What the placement read, for Connected Only's own-frame fallback (placed only when asked).
        Vector3[] _bind, _picture;
        Func<int, Matrix4x4> _frameOf;

        internal int LiveCount => _liveCount;

        internal void Clear()
        {
            Links = null;
            Stale = 0;
            _liveCount = 0;
            _gridCell = -1f;
            _bind = _picture = null;
            _frameOf = null;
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
            _state = Array.Empty<byte>();
            _foundDistance = Array.Empty<float>();
            _grid.Drop();
        }

        /// <summary>
        /// Place every image of <paramref name="links"/>: <paramref name="bind"/> the bind positions
        /// now, <paramref name="picture"/> where every vertex is drawn, <paramref name="anchorFrame"/>
        /// the frame that draws a welded vertex (edit space to world).
        /// </summary>
        internal void Place(MirrorImages links, Vector3[] bind, Vector3[] picture, Func<int, Matrix4x4> anchorFrame, FastFrame fast = null)
            => PlaceCore(links, bind, picture, anchorFrame, fast, false, default, 0f, 0f);

        /// <summary>
        /// A frame that can be read on any thread (the press skin's blend, or a mesh's one frame asked beforehand), or
        /// false: then the placement asks <c>anchorFrame</c> on the main thread afterwards.
        /// </summary>
        internal delegate bool FastFrame(int welded, out Matrix4x4 frame);

        /// <summary>
        /// From this many links the placement and the proportional measure run on several threads (2026-11-29: with exact
        /// twins only most far-side vertices of a sloppy export are links, about 40,000 on an 80k mesh). A field, so a
        /// test can send a small fixture down the threaded path.
        /// </summary>
        internal static int ParallelLinksFrom = 4096;

        // Per link, what the threaded pass found: 0 not placed, 1 stale, 2 placed, 3 needs the main thread's frame.
        byte[] _state = Array.Empty<byte>();
        float[] _foundDistance = Array.Empty<float>();

        /// <summary>
        /// <see cref="Place"/> for one ball (a Grab press): only the images that can lie within <paramref name="reach"/>
        /// of <paramref name="centre"/> are placed. An image lies within its offset, times the largest stretch of its
        /// anchor's frame, of where its anchor is drawn; <paramref name="worldPerBind"/> bounds that stretch for every
        /// frame of the press (PressSkin.StretchBound). The rest are left unplaced (not live, not stale), so a press
        /// computes frames for the images near the brush only, not for every far-side vertex of the mesh.
        /// </summary>
        internal void PlaceNear(MirrorImages links, Vector3[] bind, Vector3[] picture, Func<int, Matrix4x4> anchorFrame,
            Vector3 centre, float reach, float worldPerBind, FastFrame fast = null)
            => PlaceCore(links, bind, picture, anchorFrame, fast, true, centre, reach, worldPerBind);

        void PlaceCore(MirrorImages links, Vector3[] bind, Vector3[] picture, Func<int, Matrix4x4> anchorFrame, FastFrame fast,
            bool near, Vector3 centre, float reach, float worldPerBind)
        {
            Clear();
            if (links == null) return;
            Links = links;
            _bind = bind;
            _picture = picture;
            _frameOf = anchorFrame;
            int n = links.Count;
            if (Picture.Length < n)
            {
                Picture = new Vector3[n];
                Offset = new float[n];
                Live = new bool[n];
                _livePicture = new Vector3[n];
                _liveLink = new int[n];
            }
            if (_state.Length < n) _state = new byte[n];
            int axis = links.Axis;
            // Each link on its own (its own slots only): on several threads when there are many and a frame can be read
            // on any thread. Then, in link order on this thread: the frames only the session can give, the stale count and
            // the packed live list, so the result is the same whichever thread placed a link.
            void One(int i)
            {
                int r = links.Receivers[i], a = links.Anchors[i];
                if ((uint)r >= (uint)bind.Length || (uint)a >= (uint)bind.Length || (uint)a >= (uint)picture.Length)
                {
                    Live[i] = false;
                    _state[i] = 1;
                    return;
                }
                Vector3 image = bind[r];
                image[axis] = -image[axis];
                Vector3 offset = image - bind[a];
                float length = offset.magnitude;
                // A self link's offset is the vertex's own distance across the plane: no reach applies to it.
                if (a != r && length > links.Reach)
                {
                    Live[i] = false;
                    _state[i] = 1;
                    return;
                }
                Offset[i] = length;
                if (near)
                {
                    Vector3 at = picture[a];
                    float dx = at.x - centre.x, dy = at.y - centre.y, dz = at.z - centre.z;
                    float bound = reach + length * worldPerBind;
                    if (dx * dx + dy * dy + dz * dz > bound * bound)
                    {
                        Live[i] = false;
                        _state[i] = 0;
                        return;
                    }
                }
                if (fast != null && fast(a, out Matrix4x4 frame))
                {
                    Picture[i] = picture[a] + frame.MultiplyVector(offset);
                    _state[i] = 2;
                }
                else _state[i] = 3;
            }
            if (fast != null && n >= ParallelLinksFrom)
            {
                int chunk = Math.Max(512, n / (Environment.ProcessorCount * 4));
                System.Threading.Tasks.Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, n, chunk), range =>
                {
                    for (int i = range.Item1; i < range.Item2; i++) One(i);
                });
            }
            else
                for (int i = 0; i < n; i++) One(i);

            int stale = 0;
            for (int i = 0; i < n; i++)
            {
                byte state = _state[i];
                if (state == 1) { stale++; continue; }
                if (state == 0) continue;
                if (state == 3)
                {
                    int r = links.Receivers[i], a = links.Anchors[i];
                    Vector3 image = bind[r];
                    image[axis] = -image[axis];
                    Picture[i] = picture[a] + anchorFrame(a).MultiplyVector(image - bind[a]);
                }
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
        /// Only) only images on piece <paramref name="keepPiece"/> count (<see cref="OnPiece"/>); an
        /// image off it whose receiver may still move is measured through the receiver's own frame
        /// (<see cref="MayFallBack"/>), with the receiver as its own source.
        /// </summary>
        internal void AddBall(Vector3 centre, float reach, FalloffType falloff, float easeFrom, Footprint into,
            int[] piece = null, int keepPiece = -1, bool soft = false, MirrorPieces pieces = null)
        {
            if (Links == null) return;
            float inv = reach > 0f ? 1f / reach : 0f;
            float reachSq = reach * reach;
            for (int k = 0; k < _liveCount; k++)
            {
                int i = _liveLink[k];
                Vector3 p = _livePicture[k];
                int source = Links.Anchors[i];
                if (piece != null && !OnPiece(i, piece, keepPiece, pieces))
                {
                    if (!MayFallBack(i, piece, keepPiece, pieces)) continue;
                    p = OwnFrameImage(Links.Receivers[i]);
                    source = Links.Receivers[i];
                }
                float dx = p.x - centre.x, dy = p.y - centre.y, dz = p.z - centre.z;
                float sq = dx * dx + dy * dy + dz * dz;
                if (sq > reachSq) continue;
                float distance = Mathf.Sqrt(sq);
                if (!Footprint.WeightAt(distance, reach, inv, falloff, easeFrom, soft, out float weight)) continue;
                into.Add(Links.Receivers[i], distance, weight, source);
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
        /// other side is on no piece. With <paramref name="pieces"/>, the vertex that moves (the
        /// receiver) must also be on that piece or on its mirror image (<see cref="MirrorPieces"/>):
        /// before 2026-11-28 only the anchor was checked, and a shirt vertex whose image landed on a
        /// chain lying on the shirt moved with the chain (the owner). A self link (nothing of its mesh
        /// across the plane) is on its own piece: it counts when that is the pressed piece.
        /// </summary>
        bool OnPiece(int link, int[] piece, int keepPiece, MirrorPieces pieces)
        {
            int a = Links.Anchors[link], r = Links.Receivers[link];
            if (a == r) return (uint)r < (uint)piece.Length && piece[r] == keepPiece;
            return Offset[link] <= Links.SurfaceReach && piece[a] == keepPiece
                   && (pieces == null || pieces.MirrorsVertex(a, r));
        }

        /// <summary>
        /// Connected Only's own-frame fallback (2026-11-29): an image <see cref="OnPiece"/> refuses because its anchor
        /// lies on another piece (a chain lying on the shirt's other half) or off the surface, whose RECEIVER is on the
        /// pressed piece or on its mirror image. Until then such a vertex got nothing: a hole or a crease in the mirrored
        /// half (Docs/52, section 2). A self link has no fallback (it is already its own frame).
        /// </summary>
        bool MayFallBack(int link, int[] piece, int keepPiece, MirrorPieces pieces)
        {
            int a = Links.Anchors[link], r = Links.Receivers[link];
            if (a == r || _frameOf == null || (uint)r >= (uint)piece.Length) return false;
            return piece[r] == keepPiece || (pieces != null && pieces.Mirrors(keepPiece, piece[r]));
        }

        /// <summary>Receiver <paramref name="r"/>'s mirror image placed through its own frame, from what the placement read.</summary>
        Vector3 OwnFrameImage(int r)
        {
            Vector3 image = _bind[r];
            image[Links.Axis] = -image[Links.Axis];
            return _picture[r] + _frameOf(r).MultiplyVector(image - _bind[r]);
        }

        /// <summary>
        /// Proportional editing: each live image's distance to its nearest selected vertex, up to
        /// <paramref name="cutoff"/>, unweighed (the field weighs later, and again when only the
        /// radius changes). <paramref name="sources"/> is a tree over the selection in the picture;
        /// <paramref name="sourcesMin"/> and <paramref name="sourcesMax"/> its box, so an image farther
        /// than the cutoff from the box is skipped without a search (most of them, with exact twins).
        /// With <paramref name="piece"/> (Connected Only) the tree holds the selection on piece
        /// <paramref name="keepPiece"/> only, and only images on that piece count
        /// (<see cref="OnPiece"/>), or through the receiver's own frame (<see cref="MayFallBack"/>);
        /// they are appended, one piece after another.
        /// </summary>
        internal void MeasureToSources(KDTree sources, float cutoff, Footprint into, Vector3 sourcesMin, Vector3 sourcesMax,
            int[] piece = null, int keepPiece = -1, MirrorPieces pieces = null)
        {
            if (piece == null) into.Clear();
            if (Links == null || sources == null) return;
            float cutoffSq = cutoff * cutoff;
            if (piece == null && _liveCount >= ParallelLinksFrom)
            {
                // Without Connected Only every image is measured where it was placed, reading only the tree: several
                // threads, each writing its own slot, then the found ones appended in live order (the same entries in the
                // same order as one thread gives). The direct field's measure does the same (FootprintMeasure).
                if (_foundDistance.Length < _liveCount) _foundDistance = new float[_liveCount];
                Vector3 lo = sourcesMin, hi = sourcesMax;
                int count = _liveCount, chunk = Math.Max(512, count / (Environment.ProcessorCount * 4));
                System.Threading.Tasks.Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, count, chunk), range =>
                {
                    for (int k = range.Item1; k < range.Item2; k++)
                    {
                        _foundDistance[k] = -1f;
                        Vector3 q = Picture[_liveLink[k]];
                        float ex = q.x > hi.x ? q.x - hi.x : (q.x < lo.x ? lo.x - q.x : 0f);
                        float ey = q.y > hi.y ? q.y - hi.y : (q.y < lo.y ? lo.y - q.y : 0f);
                        float ez = q.z > hi.z ? q.z - hi.z : (q.z < lo.z ? lo.z - q.z : 0f);
                        if (ex * ex + ey * ey + ez * ez > cutoffSq) continue;
                        if (sources.FindNearest(q, cutoffSq, out float sq) < 0) continue;
                        float d = Mathf.Sqrt(sq);
                        if (d <= cutoff) _foundDistance[k] = d;
                    }
                });
                for (int k = 0; k < count; k++)
                {
                    float d = _foundDistance[k];
                    if (d < 0f) continue;
                    int i = _liveLink[k];
                    into.Add(Links.Receivers[i], d, Links.Anchors[i]);
                }
                return;
            }
            for (int k = 0; k < _liveCount; k++)
            {
                int i = _liveLink[k];
                Vector3 p = Picture[i];
                int anchor = Links.Anchors[i];
                if (piece != null && !OnPiece(i, piece, keepPiece, pieces))
                {
                    if (!MayFallBack(i, piece, keepPiece, pieces)) continue;
                    p = OwnFrameImage(Links.Receivers[i]);
                    anchor = Links.Receivers[i];
                }
                float ex = p.x > sourcesMax.x ? p.x - sourcesMax.x : (p.x < sourcesMin.x ? sourcesMin.x - p.x : 0f);
                if (ex * ex > cutoffSq) continue;
                float ey = p.y > sourcesMax.y ? p.y - sourcesMax.y : (p.y < sourcesMin.y ? sourcesMin.y - p.y : 0f);
                if (ey * ey > cutoffSq) continue;
                float ez = p.z > sourcesMax.z ? p.z - sourcesMax.z : (p.z < sourcesMin.z ? sourcesMin.z - p.z : 0f);
                if (ex * ex + ey * ey + ez * ez > cutoffSq) continue;
                int source = sources.FindNearest(p, cutoffSq, out float sq);
                if (source < 0) continue;
                float distance = Mathf.Sqrt(sq);
                if (distance <= cutoff) into.Add(Links.Receivers[i], distance, anchor);
            }
        }

    }
}
