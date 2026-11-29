using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// WHICH PIECE A MIRROR MAY MOVE, WITH CONNECTED ONLY (the owner, 2026-11-28). With the mirror
    /// on, a stroke or a proportional field also moves the other side: each paired vertex takes its
    /// partner's weight (<see cref="CarryMap"/>), and under Mirror Match Spatial each unpaired vertex
    /// takes the weight of its mirror image (<see cref="ImagePlacement"/>). Connected Only keeps the
    /// edit on the piece pressed; until this, the mirror checked only where the weight came from, so
    /// a shirt vertex whose mirror image landed on a chain lying on the shirt moved with the chain,
    /// "spikey/erratic". The owner's rule: a mirror moves another piece only "if the pair is a
    /// matching geometry piece not a asymmetrical detail".
    ///
    /// | From piece P to piece R | Allowed |
    /// |---|---|
    /// | R is P | Always: a piece mirrors onto itself as it does without Connected Only, its unpaired vertices through their images |
    /// | R is another piece | When R is P's mirror image: the pairs between them are at least <see cref="MatchingShare"/> of P's vertices and of R's (a left strap and its right twin) |
    ///
    /// A chain on one side only has no such twin, so nothing of it moves another piece, and nothing
    /// of another piece moves with it. Both shares count because a pair may sit half an edge off its
    /// partner's mirror image: a chain lying on a shirt's unpaired half pairs most of its vertices
    /// with the shirt (ConnectedOnlyMirrorPiecesTests' chain does), but those are a small share of the shirt. Built
    /// once per carry map and piece labelling, O(vertices).
    ///
    /// WITH EXACT TWINS ONLY (2026-11-29). The pairs are exact mirrors now, so on a sloppy export a
    /// left strap and its right strap share few or none, and they would stop counting as mirrors. So a
    /// vertex also counts for its piece when its mirror image lands within <c>PieceMatchTolerance</c>
    /// (half an average edge: the old pairs' tolerance) of its anchor: the same vertices the old pairs
    /// counted, near enough. This test only decides which pieces a mirror may move; the weight still
    /// comes from each vertex's own mirror image, so it is not a pairing.
    /// </summary>
    internal sealed class MirrorPieces
    {
        /// <summary>The share of a piece's vertices that must be exactly paired with another piece for that piece to be its mirror image.</summary>
        internal const float MatchingShare = 0.5f;

        internal readonly CarryMap Map;
        internal readonly int[] Piece;
        internal readonly MirrorImages Images;
        readonly HashSet<long> _matching = new HashSet<long>();

        MirrorPieces(CarryMap map, int[] piece, MirrorImages images)
        {
            Map = map;
            Piece = piece;
            Images = images;
        }

        /// <summary>
        /// The table for <paramref name="map"/>'s pairs and <paramref name="piece"/>'s pieces (EditableMeshData.WeldedPiece),
        /// and, where given, the links of <paramref name="images"/> whose mirror image lands within <paramref name="matchTolerance"/>
        /// bind units of the anchor (exact twins only: see the class doc). <paramref name="bind"/> the bind positions.
        /// </summary>
        internal static MirrorPieces Build(CarryMap map, int[] piece, MirrorImages images = null, Vector3[] bind = null, float matchTolerance = 0f)
        {
            var table = new MirrorPieces(map, piece, images);
            if (map == null || piece == null) return table;
            var size = new Dictionary<int, int>();
            foreach (int p in piece) size[p] = size.TryGetValue(p, out int n) ? n + 1 : 1;
            var paired = new Dictionary<long, int>();
            void Count(int d, int v)
            {
                if ((uint)d >= (uint)piece.Length || (uint)v >= (uint)piece.Length) return;
                int from = piece[d], to = piece[v];
                if (from == to) return;
                long key = Key(from, to);
                paired[key] = paired.TryGetValue(key, out int n) ? n + 1 : 1;
            }
            int count = System.Math.Min(map.DriverOf.Length, piece.Length);
            for (int v = 0; v < count; v++)
            {
                int d = map.DriverOf[v];
                if (d >= 0) Count(d, v);
            }
            if (images != null && bind != null && matchTolerance > 0f)
            {
                float toleranceSq = matchTolerance * matchTolerance;
                int axis = images.Axis;
                for (int i = 0; i < images.Count; i++)
                {
                    int r = images.Receivers[i], a = images.Anchors[i];
                    if (a == r || (uint)r >= (uint)bind.Length || (uint)a >= (uint)bind.Length) continue;
                    Vector3 image = bind[r];
                    image[axis] = -image[axis];
                    if ((image - bind[a]).sqrMagnitude > toleranceSq) continue;
                    // Once, from the anchor to the receiver, as a pair counts once from its driver (the other way is the
                    // receiver's own link). Counting both ways halved the share a piece needs (the cold review, 2026-11-29).
                    Count(a, r);
                }
            }
            foreach (var kv in paired)
            {
                int from = (int)(kv.Key >> 32), to = (int)(uint)kv.Key;
                // Both ways: a chain on a shirt's unpaired half can pair most of its own vertices with
                // the shirt (a pair may sit half an edge off), but that is a small share of the shirt.
                if (kv.Value >= MatchingShare * size[from] && kv.Value >= MatchingShare * size[to]) table._matching.Add(kv.Key);
            }
            return table;
        }

        /// <summary>True when the table was built for these inputs.</summary>
        internal bool IsFor(CarryMap map, int[] piece, MirrorImages images = null)
            => ReferenceEquals(Map, map) && ReferenceEquals(Piece, piece) && ReferenceEquals(Images, images);

        /// <summary>May a mirror carry weight from a vertex of piece <paramref name="from"/> to one of piece <paramref name="to"/>?</summary>
        internal bool Mirrors(int from, int to) => from == to || _matching.Contains(Key(from, to));

        /// <summary>The same for two welded vertices: the driver (or an image's anchor) and the vertex that moves.</summary>
        internal bool MirrorsVertex(int driver, int receiver)
        {
            if (Piece == null) return true;
            if ((uint)driver >= (uint)Piece.Length || (uint)receiver >= (uint)Piece.Length) return false;
            return Mirrors(Piece[driver], Piece[receiver]);
        }

        static long Key(int from, int to) => ((long)from << 32) | (uint)to;
    }
}
