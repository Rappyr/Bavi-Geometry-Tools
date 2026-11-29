using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE IMAGE LINKS OF ONE MIRROR PLANE (Docs/34, stage S2; <see cref="MirrorMatch.Spatial"/>).
    /// For every UNPAIRED vertex, the vertex of its own mesh nearest to its mirror image, on the
    /// other side of the plane or on it, within <see cref="Reach"/>: its ANCHOR.
    ///
    /// WHAT AN ANCHOR IS FOR. An unpaired vertex takes the weight of its mirror image: the point at
    /// its reflection, measured against the brush (or the selection) like any vertex. That point
    /// is not a vertex, so it has no place in the picture of its own. The anchor gives it one: the
    /// image is drawn where the anchor is drawn, offset through the anchor's frame
    /// (<see cref="ImagePlacement"/>). At the bind pose every frame is the edit frame, so the image's
    /// distance to the brush is the vertex's distance to the mirrored brush centre — the old
    /// version's mirrored ball, exactly. On a posed mesh the image follows the other side as it is
    /// drawn, so the far side moves as the mirror of the near side: the shape mirror (Docs/20), not
    /// the view mirror. The anchor's frame is also the frame the write takes (the mirror rule).
    ///
    /// WHY THE ANCHOR IS FOUND HERE, NOT AT THE PRESS. Who mirrors whom is a mesh question, answered
    /// in bind space and free of the pose (page 22). It is built with the pairing, from the same
    /// bind positions, and checked again at each press: an edit since the build can have moved an
    /// unpaired vertex out of reach, and nothing rebuilds the pairing for that (an unpaired vertex
    /// makes no claim the staleness check could test). A link found stale at a press marks the
    /// links for a rebuild before the next one (<see cref="NeedsRebuild"/>).
    ///
    /// THE CENTRE BAND. The pairing makes every vertex within about a quarter edge of the plane its
    /// own partner, so two vertices there that mirror each other (twins either side of a centre
    /// seam, a millimetre apart) are never linked: on a posed mesh one can be reached and the other
    /// not (the S1 harness: 1.66 mm on the owner's Trousers, 157 such twins). So a centre vertex that
    /// is off the plane is linked too, to the nearest vertex on the plane's other side, and takes its
    /// image's weight as its mirror part instead of its own (<see cref="CentreLinked"/>). A vertex on
    /// the plane itself (within <see cref="OnThePlane"/>) still drives itself.
    ///
    /// "Its own mesh", as the pairing and the carry: the aggregate places each mesh by the frame it
    /// was entered with, and a link across meshes could carry a stroke on one mesh to another drawn
    /// elsewhere (the double grab, page 21). "Opposite side or the plane": a mesh lying wholly on
    /// one side must never take weight from itself.
    ///
    /// EVERY FAR-SIDE VERTEX WITHOUT AN EXACT TWIN (2026-11-29). The pairs are exact mirrors only
    /// (SymmetryMap.PerfectTwinShare), so on a fitted or sloppily exported outfit most vertices are
    /// receivers here, not only the few the old half-edge pairing left over.
    ///
    /// NOTHING ACROSS THE PLANE: ITS OWN FRAME (the owner, 2026-11-29, "It follows"). An unpaired
    /// vertex with no vertex of its mesh within the reach of its mirror image (a strap on one side,
    /// an ID card, a thigh belt that is its own mesh) is linked to ITSELF: its image is placed
    /// through its own frame (<see cref="IsSelf"/>), so it moves when the brush is pressed where its
    /// mirror image lies. At the bind pose that is exactly its reflection; on a posed mesh it turns
    /// with its own bones, which can put it off where the other side is drawn (the pose is the
    /// user's to mirror). Until 2026-11-29 such a vertex took no mirror at all (2.0.25's rule).
    /// </summary>
    internal sealed class MirrorImages
    {
        /// <summary>The mirrored axis: 0 X, 1 Y, 2 Z.</summary>
        internal readonly int Axis;

        /// <summary>How far, in bind units, an image may lie from its anchor and still count.</summary>
        internal readonly float Reach;

        /// <summary>
        /// How far, in bind units, an image may lie from its anchor and still be ON the surface the
        /// anchor is on: the carry reach, two average edges. Connected Only follows only those:
        /// an image floating clear of the other side is not connected to anything there.
        /// </summary>
        internal readonly float SurfaceReach;

        /// <summary>The linked unpaired vertices, ascending.</summary>
        internal readonly int[] Receivers;

        /// <summary>Each receiver's anchor, aligned with <see cref="Receivers"/>.</summary>
        internal readonly int[] Anchors;

        /// <summary>Per welded vertex: its index in <see cref="Receivers"/>, or -1.</summary>
        internal readonly int[] LinkOf;

        /// <summary>
        /// Unpaired vertices, not on the plane, with no anchor within the reach. Since 2026-11-29 each is linked to
        /// itself (<see cref="IsSelf"/>), so this counts those self links; nothing is left without a mirror.
        /// </summary>
        internal readonly int Unlinked;

        /// <summary>Is link <paramref name="link"/> a vertex's link to itself (no vertex of its mesh near its mirror image)?</summary>
        internal bool IsSelf(int link) => Anchors[link] == Receivers[link];

        /// <summary>How many of <see cref="Receivers"/> are centre-band vertices off the plane (the rest are unpaired).</summary>
        internal readonly int CentreLinked;

        /// <summary>A centre vertex this close to the plane, in bind units, is on it: it drives itself.</summary>
        internal const float OnThePlane = 1e-6f;

        /// <summary>How long the build took, for the summary line.</summary>
        internal double BuildMilliseconds;

        /// <summary>Set by a press that found a link no longer within reach; the owner of these links builds them again before the next use.</summary>
        internal bool NeedsRebuild;

        int[] _anchorOffsets, _anchorReceivers;

        internal int Count => Receivers.Length;

        MirrorImages(int axis, float reach, float surfaceReach, int[] receivers, int[] anchors, int[] linkOf, int unlinked, int centreLinked)
        {
            CentreLinked = centreLinked;
            Axis = axis;
            Reach = reach;
            SurfaceReach = surfaceReach;
            Receivers = receivers;
            Anchors = anchors;
            LinkOf = linkOf;
            Unlinked = unlinked;
        }

        /// <summary>
        /// Find the anchors. <paramref name="pairs"/> is the pairing (-1 unpaired, itself on the
        /// plane), <paramref name="sides"/> its side labels, <paramref name="owners"/> the mesh of
        /// each vertex (null: one mesh). Lengths in bind units.
        /// </summary>
        internal static MirrorImages Build(Vector3[] bind, int count, int[] owners, VertexSide[] sides, int[] pairs,
            int axis, float reach, float surfaceReach)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var linkOf = new int[count];
            for (int w = 0; w < count; w++) linkOf[w] = -1;
            var receivers = new List<int>();
            var anchors = new List<int>();
            int unlinked = 0, centreLinked = 0;

            // One tree per mesh and anchor set, built only where a receiver needs it. An unpaired
            // positive receiver is anchored on the negative side or the plane, and the other way
            // round; a centre-band receiver off the plane strictly on the plane's other side (a
            // centre vertex past it counts), never on its own side.
            var trees = new Dictionary<long, KDTree>();
            KDTree TreeFor(int owner, bool forPositiveReceiver, bool strict)
            {
                long key = ((long)owner << 2) | (forPositiveReceiver ? 1L : 0L) | (strict ? 2L : 0L);
                if (trees.TryGetValue(key, out KDTree tree)) return tree;
                var members = new List<int>();
                VertexSide wanted = forPositiveReceiver ? VertexSide.Negative : VertexSide.Positive;
                for (int w = 0; w < count; w++)
                {
                    if (owners != null && owners[w] != owner) continue;
                    VertexSide s = sides[w];
                    if (s == wanted) members.Add(w);
                    else if (s == VertexSide.Center)
                    {
                        float c = bind[w][axis];
                        if (!strict || (forPositiveReceiver ? c < 0f : c > 0f)) members.Add(w);
                    }
                }
                tree = new KDTree();
                tree.Build(bind, members);
                trees.Add(key, tree);
                return tree;
            }

            // THE TREES UP FRONT, ON SEVERAL THREADS (Docs/34, S3, SpeedPaths.ParallelImageTrees).
            // The trees are most of this build: about 18 ms each for one side of an 80k mesh, 26 of
            // them (69 ms of 79) on the owner's 13-mesh outfit, and they land on the first read
            // after every map rebuild. Each tree is built from the same member list in the same
            // order as TreeFor builds it, by the same KDTree.Build, so it is the same tree, and the
            // queries below run in the same order on it: the same anchors, ties included.
            if (SpeedPaths.ParallelImageTrees)
                BuildTreesUpFront(bind, count, owners, sides, pairs, axis, trees);

            float reachSq = reach * reach;
            // The receivers and their trees, in ascending vertex (TreeFor builds any tree not built up front, here,
            // on this thread); then the queries, which only read the trees, on several threads when there are many
            // (exact mirrors leave most far-side vertices of a sloppy export unpaired); then the links, in order.
            var asking = new List<int>();
            var askingTree = new List<KDTree>();
            var askingCentre = new List<bool>();
            for (int w = 0; w < count; w++)
            {
                VertexSide side = sides[w];
                bool centre = false;
                bool positive;
                if (pairs[w] == w)
                {
                    // A centre vertex: linked only when it is off the plane (see the class doc).
                    float c = bind[w][axis];
                    if (Mathf.Abs(c) <= OnThePlane) continue;
                    centre = true;
                    positive = c > 0f;
                }
                else if (pairs[w] >= 0) continue;                // paired
                else if (side == VertexSide.Center) continue;   // unpaired yet labelled centre: nothing to mirror to
                else positive = side == VertexSide.Positive;
                asking.Add(w);
                askingTree.Add(TreeFor(owners != null ? owners[w] : 0, positive, centre));
                askingCentre.Add(centre);
            }
            var found = new int[asking.Count];
            void Query(int i)
            {
                Vector3 image = bind[asking[i]];
                image[axis] = -image[axis];
                found[i] = reach > 0f ? askingTree[i].FindNearest(image, reachSq, out _) : -1;
            }
            if (asking.Count >= ParallelTreeMembersFrom)
                System.Threading.Tasks.Parallel.For(0, asking.Count, Query);
            else
                for (int i = 0; i < asking.Count; i++) Query(i);
            for (int i = 0; i < asking.Count; i++)
            {
                int w = asking[i], anchor = found[i];
                bool centre = askingCentre[i];
                if (anchor < 0)
                {
                    if (centre) continue;   // a centre-band vertex with nothing across: it drives itself, as before
                    anchor = w;             // nothing of its mesh across the plane: its own frame (the owner, 2026-11-29)
                    unlinked++;
                }
                linkOf[w] = receivers.Count;
                receivers.Add(w);
                anchors.Add(anchor);
                if (centre) centreLinked++;
            }
            var images = new MirrorImages(axis, reach, surfaceReach, receivers.ToArray(), anchors.ToArray(), linkOf, unlinked, centreLinked);
            images.BuildMilliseconds = clock.Elapsed.TotalMilliseconds;
            return images;
        }

        /// <summary>
        /// From this many tree members in all the trees are built on several threads; below it one
        /// thread builds them faster than it can hand them out. A field so a test can force threads.
        /// </summary>
        internal static int ParallelTreeMembersFrom = 4096;

        /// <summary>
        /// Build, before the receiver loop, every tree <see cref="Build"/>'s TreeFor would build,
        /// and put each in <paramref name="trees"/> under TreeFor's key, so TreeFor finds it there.
        ///
        /// WHY THE TREES ARE THE SAME. TreeFor's members for a key are the vertices w, ascending,
        /// of that mesh (all of them with one mesh) with the wanted side, or on the centre band
        /// (strict: past the plane on the far side, the same float compared the same way). Here one
        /// pass over w appends each vertex to the lists of the keys it belongs to, in ascending w:
        /// the same lists. Each tree is then built by KDTree.Build from its own list, on its own
        /// arrays; no tree reads another's. Only the keys some receiver asks for are built, decided
        /// by the receiver loop's own tests, so no tree is built that TreeFor would not build.
        /// </summary>
        static void BuildTreesUpFront(Vector3[] bind, int count, int[] owners, VertexSide[] sides, int[] pairs,
            int axis, Dictionary<long, KDTree> trees)
        {
            // Which trees the receivers ask for: the receiver loop's tests, without the queries.
            int ownerCount = 1;
            if (owners != null)
                for (int w = 0; w < count; w++) if (owners[w] + 1 > ownerCount) ownerCount = owners[w] + 1;
            var lists = new List<int>[ownerCount * 4];   // index: owner * 4 + (strict ? 2 : 0) + (forPositiveReceiver ? 1 : 0), as TreeFor's key
            int needed = 0;
            for (int w = 0; w < count; w++)
            {
                bool centre = false, positive;
                if (pairs[w] == w)
                {
                    float c = bind[w][axis];
                    if (Mathf.Abs(c) <= OnThePlane) continue;
                    centre = true;
                    positive = c > 0f;
                }
                else if (pairs[w] >= 0) continue;
                else if (sides[w] == VertexSide.Center) continue;
                else positive = sides[w] == VertexSide.Positive;
                int owner = owners != null ? owners[w] : 0;
                if ((uint)owner >= (uint)ownerCount) return;   // an owner TreeFor would not index: leave every tree to it
                int slot = owner * 4 + (centre ? 2 : 0) + (positive ? 1 : 0);
                if (lists[slot] == null) { lists[slot] = new List<int>(); needed++; }
            }
            if (needed == 0) return;

            // The members, in ascending w, as TreeFor's scan collects them.
            for (int w = 0; w < count; w++)
            {
                int owner = owners != null ? owners[w] : 0;
                if ((uint)owner >= (uint)ownerCount) continue;
                VertexSide s = sides[w];
                int b = owner * 4;
                for (int k = 0; k < 4; k++)
                {
                    List<int> members = lists[b + k];
                    if (members == null) continue;
                    bool forPositiveReceiver = (k & 1) != 0, strict = (k & 2) != 0;
                    VertexSide wanted = forPositiveReceiver ? VertexSide.Negative : VertexSide.Positive;
                    if (s == wanted) members.Add(w);
                    else if (s == VertexSide.Center)
                    {
                        float c = bind[w][axis];
                        if (!strict || (forPositiveReceiver ? c < 0f : c > 0f)) members.Add(w);
                    }
                }
            }

            var slots = new int[needed];
            int total = 0, n = 0;
            for (int i = 0; i < lists.Length; i++)
                if (lists[i] != null) { slots[n++] = i; total += lists[i].Count; }
            var built = new KDTree[needed];
            MeshEditorCounters.ImageTreesBuiltUpFront++;
            if (total >= ParallelTreeMembersFrom && needed > 1)
            {
                System.Threading.Tasks.Parallel.For(0, needed, i =>
                {
                    var tree = new KDTree();
                    tree.Build(bind, lists[slots[i]]);
                    built[i] = tree;
                });
            }
            else
            {
                for (int i = 0; i < needed; i++)
                {
                    built[i] = new KDTree();
                    built[i].Build(bind, lists[slots[i]]);
                }
            }
            // TreeFor's key is owner << 2 | strict 2 | positive 1, which for an owner of 0 or more is
            // the slot itself.
            for (int i = 0; i < needed; i++)
                trees.Add(slots[i], built[i]);
        }

        /// <summary>The receivers anchored at <paramref name="anchor"/>, ascending (the mirror ring reads the first).</summary>
        internal void ReceiversOf(int anchor, List<int> into)
        {
            into.Clear();
            if (_anchorOffsets == null)
            {
                int n = LinkOf.Length;
                _anchorOffsets = new int[n + 1];
                foreach (int a in Anchors) if ((uint)a < (uint)n) _anchorOffsets[a + 1]++;
                for (int i = 0; i < n; i++) _anchorOffsets[i + 1] += _anchorOffsets[i];
                _anchorReceivers = new int[Anchors.Length];
                var fill = new int[n];
                Array.Copy(_anchorOffsets, fill, n);
                for (int i = 0; i < Anchors.Length; i++) _anchorReceivers[fill[Anchors[i]]++] = Receivers[i];
            }
            if ((uint)anchor >= (uint)(_anchorOffsets.Length - 1)) return;
            for (int k = _anchorOffsets[anchor]; k < _anchorOffsets[anchor + 1]; k++) into.Add(_anchorReceivers[k]);
        }

        /// <summary>One line for the build summary and the run log.</summary>
        internal string Describe()
            => $"  mirror images: linked={Count - CentreLinked - Unlinked} through their own frame={Unlinked} center-band twins linked={CentreLinked} reach={Reach:F5} surface={SurfaceReach:F5} time={BuildMilliseconds:F1}ms";
    }
}
