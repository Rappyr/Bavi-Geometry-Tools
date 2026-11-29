using BaviGeometry.Common;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>How a mirror pair was established.</summary>
    public enum MirrorMatchQuality : byte
    {
        /// Center-plane vertex mapped to itself.
        Center = 0,
        /// Matched by nearest mirrored position.
        Position = 2,
        /// No mirror found.
        Unmatched = 255
    }

    /// <summary>Side classification relative to a symmetry axis (positional).</summary>
    public enum VertexSide : byte
    {
        Center = 0,
        Negative = 1,
        Positive = 2
    }

    /// <summary>
    /// Builds vertex mirror pairs by strict 1:1 spatial matching on welded vertices.
    ///
    /// EXACT MIRRORS ONLY since 2026-11-29 (<see cref="PerfectTwinShare"/>; the owner: "Loose pairing isn't
    /// acceptable as that creates false positives"). The tolerance below is one millionth of each mesh's own size
        /// for every map the session builds, so a twin is a vertex the mirror lands on exactly, up to a file's rounding
    /// (the plane keeps its band of a quarter average edge; see Build).
    /// Every other far-side vertex is measured at its own mirror image (MirrorImages). Until then the tolerance was
    /// half an average edge.
    ///
    /// Algorithm (Blender mirror-style, strict-bijection variant):
    ///   1. Classify each welded vertex positionally (Negative / Positive / Center).
    ///   2. Center vertices (|axis| &lt;= centerTol) map to themselves.
    ///   3. For every non-center vertex v, mirror its position across the axis plane
    ///      and find the nearest vertex on the *opposite* side within `tolerance`.
    ///   4. Accept mutual-best pairs first, then greedy-by-distance (ordered tight→loose)
    ///      with each vertex consumed at most once. This preserves 1:1 semantics required
    ///      by sculpt / transform / weight-mirror tools.
    ///
    /// Welding asymmetry (the previous cause of unmatched strands on dense bevels) is
    /// handled upstream: <see cref="EditableMeshData.FromMesh(Mesh, Transform)"/> now
    /// auto-derives its weld epsilon from the minimum triangle edge length.
    ///
    /// WHAT IT COSTS. Since 2.0.23 a map is built on the keypress that switches an axis on, so
    /// this is a number a user waits for, and <see cref="Build"/> times itself
    /// (<see cref="BuildMilliseconds"/>) rather than being written about in estimates. On a
    /// 69,695-vertex fixture with 1.50% of its vertices unmatched — the owner's Trousers in the
    /// one dimension that governs the cost — one X map takes **about 33 ms** (32.9 and 34.1 in
    /// two runs of the finished tree), where the same build took **65.1 ms** before this release.
    /// Run-to-run spread is a few per cent; the halving is not in it. The saving is all in how the
    /// work is arranged:
    /// a flat <see cref="CellGrid"/> instead of a dictionary of lists (10.9 ms to 2.3), the
    /// candidate search reading it (51.4 to 28.9), an <c>int[]</c> instead of a
    /// <c>Dictionary&lt;int,int&gt;</c> for <see cref="MirrorPairs"/> (1.8 to 0.3).
    ///
    /// SINCE S3 (Docs/34, <see cref="SpeedPaths.ParallelPairingCandidates"/>) the candidate search
    /// runs on several threads, each vertex writing only its own slot: on the same fixture 27.2 to
    /// 2.3 ms of a 34.6 to 9.8 ms X build, and 115-135 to 35-39 ms on the owner's 218k outfit
    /// (release code, 16 cores; judge it higher on the target's fewer cores). The passes that
    /// depend on order stay on one thread, so the pairing is the same to the bit.
    ///
    /// WHAT IT DOES NOT CHANGE: the pairing. Same inputs, same pairs, same match qualities, same
    /// unmatched set, down to which of two equally distant candidates wins — see
    /// <c>SymmetryMapPairingTests</c>, which compares every vertex against a verbatim copy of the
    /// old algorithm on seven fixtures, and the 69,695-vertex benchmark, which does the same on
    /// all three axes; <c>SpeedPathIdentitySymmetryTests</c> compares the threaded pass with the
    /// sequential one, array for array. A faster map that pairs differently would be a new
    /// symmetry bug.
    /// </summary>
    public class SymmetryMap
    {
        /// <summary>
        /// Partner for each welded vertex: its mirror, itself for a centre vertex, and <b>-1 for a
        /// vertex with no mirror</b>. Indexed by welded vertex, one entry per welded vertex, always
        /// reciprocal — <c>MirrorPairs[MirrorPairs[w]] == w</c> wherever the entry is not -1.
        ///
        /// THIS USED TO BE A <c>Dictionary&lt;int,int&gt;</c>, and the change is worth a sentence
        /// because a reader may remember the old shape. The mapping is dense: on the owner's mesh
        /// 68,434 of 69,482 welded vertices have an entry, so the dictionary was paying a hash
        /// insert per pair to build and a hash lookup per <see cref="GetMirror"/> to read — and
        /// <see cref="GetMirror"/> is called once per affected vertex per frame during a mirrored
        /// drag. A plain array with -1 for unmatched holds the same information in a quarter of the
        /// memory and answers in one bounds check.
        ///
        /// WHAT CHANGED FOR CALLERS. "Is this vertex matched?" was <c>ContainsKey(w)</c> and is now
        /// <c>MirrorPairs[w] >= 0</c>; iterating the matched vertices was a <c>foreach</c> over
        /// pairs and is now a loop that skips -1. Nothing needed a dictionary for its own sake, so
        /// no dictionary-shaped accessor was kept. <see cref="GetMirror"/> is unchanged in
        /// behaviour, including returning -1 for an index this map does not cover.
        /// </summary>
        public int[] MirrorPairs { get; private set; } = Array.Empty<int>();

        public MirrorMatchQuality[] MatchQualities { get; private set; }
        public VertexSide[] SideLabels { get; private set; }
        public SymmetryAxis Axis { get; private set; }
        public bool IsBuilt { get; private set; }
        public int UnmatchedCount { get; private set; }

        /// <summary>
        /// What this build found, ready to print: the tolerances it used, the pair, centre and
        /// unmatched counts it produced, and what each phase cost. <see cref="Build"/> fills it and
        /// prints nothing itself, because since 2.0.23 most builds are automatic and a Console line
        /// per stroke is noise. Whoever asked for the build decides where this goes.
        /// </summary>
        public string BuildSummary { get; private set; }

        /// <summary>
        /// What <see cref="Build"/> cost, wall-clock, and where it went.
        ///
        /// WHY THIS EXISTS. Every millisecond figure written about this class until 2.0.23 was an
        /// estimate: the code comments said "50-85 ms an axis on the owner's mesh" and nothing in
        /// the package had ever timed it, while its sibling <see cref="SpatialSymmetryMap"/> had
        /// been timing itself since it was written. A build now times itself the same way, the
        /// numbers go into <see cref="BuildSummary"/>, and that summary already reaches the run
        /// log on every automatic rebuild — so the next person to ask what a map costs on a real
        /// avatar reads it out of the owner's own log instead of guessing.
        ///
        /// The phases sum to a little less than <see cref="BuildMilliseconds"/>; the remainder is
        /// the allocation of the output arrays and the stopwatch reads themselves.
        /// </summary>
        public double BuildMilliseconds { get; private set; }

        /// <summary>Side labels, centre self-mapping and match-quality init.</summary>
        public double LabelMilliseconds { get; private set; }

        /// <summary>Building the spatial index the candidate search reads.</summary>
        public double GridMilliseconds { get; private set; }

        /// <summary>Pass 1: every vertex's nearest opposite-side candidate. The dominant phase.</summary>
        public double CandidateMilliseconds { get; private set; }

        /// <summary>Passes 2 and 3: mutual-best pairs, then greedy-by-distance over the leftovers.</summary>
        public double PairingMilliseconds { get; private set; }

        /// <summary>The unmatched count and the worst pair distance.</summary>
        public double StatsMilliseconds { get; private set; }

        /// <summary>
        /// Welded vertices that share their exact position with another of their mesh: the two sides
        /// of a Split Faces rim. Zero on a mesh that was never split.
        /// </summary>
        public int CoincidentCount { get; private set; }

        /// <summary>
        /// The carry reach, in bind units: two average edges (<see cref="CarryReachTolerances"/> times half an average
        /// edge, the pairs' tolerance until 2026-11-29; not the exact twins' tolerance). The least reach a mirror image is given (MeshEditorSession.MirrorImagesFor),
        /// and how far a mirror image's anchor counts as on its surface (<see cref="MirrorImages.SurfaceReach"/>).
        /// Until 2.0.76 it was also how far Mirror Match Nearest looked for an unpaired vertex's
        /// nearest vertex; that choice is gone, its table with it.
        /// </summary>
        internal float CarryReach { get; private set; }

        /// <summary>The carry reach in pairing tolerances.</summary>
        internal const float CarryReachTolerances = 4f;

        /// <summary>
        /// THE EXACT-MIRROR RULE (the owner, 2026-11-28 and 2026-11-29: "Loose pairing isn't acceptable as that creates
        /// false positives"; Docs/52). A vertex has a twin only where its mirror image lands on a vertex of its mesh
        /// exactly: within this share of the mesh's own size (its largest coordinate as the map reads it), which allows
        /// for the rounding a file export leaves and nothing more. Measured on the base body, NEO Panda and three outfits
        /// (Docs/52, section 4): well-made files mirror bit-exactly or within rounding, then nothing for two orders of
        /// magnitude; this share sits in that empty band. A vertex with no twin is measured at its own mirror image by
        /// every tool that reaches across the plane (MirrorImages), so the far side follows the mirrored brush in space.
        /// Until 2026-11-29 a twin was anything within half an average edge (0.3 to 11 mm on real outfits), and the far
        /// side copied a weight measured somewhere else.
        /// </summary>
        internal const float PerfectTwinShare = 1e-6f;

        /// <summary>True when the pairs are exact mirrors only (every build the session makes); false for a test's fixed tolerance.</summary>
        public bool PerfectTwins { get; private set; }

        // Per mesh of the map (WeldedOwners; one entry with one mesh): the twin tolerance and the half width of the plane.
        float[] _twinTolerance = { 0f };
        float[] _centreTolerance = { 0f };
        int[] _owners;

        /// <summary>How far, in bind units, welded vertex <paramref name="w"/>'s twin may lie from its mirror image (the staleness check asks).</summary>
        internal float TwinToleranceOf(int w) => _twinTolerance[OwnerSlot(w)];

        /// <summary>How far, in bind units, welded vertex <paramref name="w"/> may lie from the plane and still be on it.</summary>
        internal float CentreToleranceOf(int w) => _centreTolerance[OwnerSlot(w)];

        int OwnerSlot(int w)
        {
            if (_owners == null || (uint)w >= (uint)_owners.Length) return 0;
            int o = _owners[w];
            return (uint)o < (uint)_twinTolerance.Length ? o : 0;
        }

        /// <summary>
        /// Half an average edge, in bind units: the tolerance the pairs had until 2026-11-29. Kept for one question only,
        /// Connected Only's "is this piece the mirror of that piece" (MirrorPieces): a piece's mirror images must land
        /// that close to the other piece. It moves no weight.
        /// </summary>
        internal float PieceMatchTolerance { get; private set; }

        /// <summary>
        /// The carry with the pairs alone: a paired vertex takes its partner's weight, a centre
        /// vertex its own, an unpaired vertex none (Docs/34). What <see cref="MirrorMatch.Exact"/>
        /// carries, and what <see cref="MirrorMatch.Spatial"/> carries before it adds the mirror
        /// images (<see cref="ImagesWithin"/>), which then give the unpaired vertices their weight.
        /// Built on first use from <see cref="MirrorPairs"/>, which a built map never changes.
        /// </summary>
        internal CarryMap PairCarry
            => _pairCarry ??= new CarryMap((int[])MirrorPairs.Clone(), (int)Axis, CarryReach);
        CarryMap _pairCarry;

        MirrorImages _images;
        CarryMap _spatialCarry;
        MirrorImages _spatialCarryImages;

        /// <summary>
        /// The carry under MirrorMatch.Spatial: the pairs, less the centre-band vertices that
        /// <paramref name="images"/> links (they take their image's weight as their mirror part, not
        /// their own). Kept for that set of links.
        /// </summary>
        internal CarryMap SpatialCarry(MirrorImages images)
        {
            if (images == null || images.CentreLinked == 0) return PairCarry;
            if (_spatialCarry != null && ReferenceEquals(_spatialCarryImages, images)) return _spatialCarry;
            var driverOf = (int[])MirrorPairs.Clone();
            foreach (int r in images.Receivers)
                if ((uint)r < (uint)driverOf.Length && driverOf[r] == r) driverOf[r] = -1;
            _spatialCarry = new CarryMap(driverOf, (int)Axis, CarryReach);
            _spatialCarryImages = images;
            return _spatialCarry;
        }

        /// <summary>
        /// The image links of the unpaired vertices, anchored within <paramref name="reach"/> bind
        /// units (Docs/34, <see cref="MirrorMatch.Spatial"/>), from <paramref name="data"/>'s bind
        /// positions now. Kept until the reach changes or a press finds a link out of reach
        /// (<see cref="MirrorImages.NeedsRebuild"/>); a rebuild of the map starts afresh.
        /// </summary>
        internal MirrorImages ImagesWithin(EditableMeshData data, float reach)
        {
            if (_images != null && _images.Reach == reach && !_images.NeedsRebuild) return _images;
            if (data == null || !IsBuilt) return null;
            int count = Mathf.Min(data.Weld.WeldedCount, MirrorPairs.Length);
            _images = MirrorImages.Build(data.WeldedPositions, count, data.WeldedOwners, SideLabels, MirrorPairs,
                (int)Axis, reach, CarryReach);
            return _images;
        }

        /// <summary>The image links as last built, or null; for the status line and the debug view, which must not build them.</summary>
        internal MirrorImages ImagesBuilt => _images;

        // The mesh this map was built from. Held so the mirror can read the EDIT FRAME
        // (data.LocalToWorld) as it is now, not as it was at Build: the session rewrites that
        // field every frame (MeshEditorSceneViewHandler.cs:268), so a copy taken here would go
        // stale the moment the avatar is moved in the scene. Only the frame is read.
        EditableMeshData _source;

        /// <summary>
        /// Bind-pose mesh space to world for the mesh this map was built from — the edit frame,
        /// which <c>MeshEditorSession.ComputeMeshToWorldMatrix</c> sets to the root bone's skin
        /// frame. Identity when the map was not built from a mesh, which is what the mirrors used
        /// to assume unconditionally.
        /// </summary>
        public Matrix4x4 EditFrame => _source != null ? _source.LocalToWorld : Matrix4x4.identity;

        /// <summary>
        /// Build a symmetry map for <paramref name="axis"/>.
        /// </summary>
        /// <param name="tolerance">
        /// Max distance between mirror(v) and its partner. Pass 0 (or &lt;=0), as every build the session makes does,
        /// for exact mirrors only (<see cref="PerfectTwinShare"/> of each mesh's size; the plane's half width is half
        /// that, so a vertex is on the plane only when its own mirror image lands on it). A positive value is a fixed
        /// tolerance for tests that pin the pairing passes; the centre half-width is derived from it as before. With exact
        /// twins the plane keeps its old half width (a quarter average edge): see the remark in the body.
        /// </param>
        public static SymmetryMap Build(EditableMeshData data, SymmetryAxis axis, float tolerance = 0f)
        {
            var total = System.Diagnostics.Stopwatch.StartNew();
            double mark = 0.0;
            // Wall clock since the last phase boundary. Five reads a build; the stopwatch itself
            // costs well under a microsecond a read, against phases measured in milliseconds.
            double Lap()
            {
                double now = total.Elapsed.TotalMilliseconds;
                double slice = now - mark;
                mark = now;
                return slice;
            }

            var map = new SymmetryMap { Axis = axis, _source = data };
            int axisIdx = (int)axis;
            int vertCount = data.Weld.WeldedCount;

            // -- Tolerances ---------------------------------------------------
            // Hoisted once. `positions[w][axisIdx]` used to run Vector3's indexer — a switch on
            // the axis — inside three per-vertex loops. The axis is fixed for the whole build, so
            // the switch belongs out here. Same three floats, same comparisons.
            Vector3[] positions = data.WeldedPositions;
            int[] owners = data.WeldedOwners;
            float avgEdge = data.AverageEdgeLength > 0f ? data.AverageEdgeLength : 0.001f;
            float looseTol = avgEdge * 0.5f;   // the pairs' tolerance until 2026-11-29; now only the carry reach and the piece test
            float tol, centerTol;
            float[] tolSqOf, centreOf;
            map.PerfectTwins = tolerance <= 0f;
            if (map.PerfectTwins)
            {
                // Per mesh: one millionth of its own size (its largest coordinate here), so a mesh's scale and its edge
                // lengths play no part.
                //
                // THE PLANE KEEPS ITS BAND (the cold review, 2026-11-29). A vertex within a quarter average edge of the
                // plane is still labelled on it, as before: Side Lock X lets it move with either side, Center Line Narrow
                // and Hard hold it on the plane, and the fills give it both bones, so a seam exported a little off the
                // plane does not tear or turn jagged. It pairs with no other vertex: it is its own partner, and unless it
                // lies on the plane itself its mirror part is measured at its own mirror image (MirrorImages' center-band
                // links, since 2.0.73). A first version shrank the band to half the twin tolerance and lost all of that.
                float band = Mathf.Max(avgEdge * 0.25f, looseTol * 0.5f, 1e-5f);
                int ownerSlots = 1;
                if (owners != null)
                    for (int w = 0; w < vertCount; w++) if (owners[w] + 1 > ownerSlots) ownerSlots = owners[w] + 1;
                var size = new float[ownerSlots];
                for (int w = 0; w < vertCount; w++)
                {
                    Vector3 p = positions[w];
                    int o = owners != null && owners[w] >= 0 ? owners[w] : 0;
                    float m = Mathf.Max(Mathf.Abs(p.x), Mathf.Max(Mathf.Abs(p.y), Mathf.Abs(p.z)));
                    if (m > size[o]) size[o] = m;
                }
                map._twinTolerance = new float[ownerSlots];
                map._centreTolerance = new float[ownerSlots];
                tolSqOf = new float[ownerSlots];
                centreOf = map._centreTolerance;
                tol = 0f;
                for (int o = 0; o < ownerSlots; o++)
                {
                    float t = Mathf.Max(PerfectTwinShare * size[o], 1e-12f);
                    map._twinTolerance[o] = t;
                    map._centreTolerance[o] = Mathf.Max(band, 0.5f * t);
                    tolSqOf[o] = t * t;
                    if (t > tol) tol = t;
                }
                centerTol = Mathf.Max(band, 0.5f * tol);
                map._owners = owners;
            }
            else
            {
                tol = tolerance;
                centerTol = Mathf.Max(avgEdge * 0.25f, tol * 0.5f, 1e-5f);
                map._twinTolerance = new[] { tol };
                map._centreTolerance = new[] { centerTol };
                tolSqOf = new[] { tol * tol };
                centreOf = map._centreTolerance;
            }
            int[] tolOwners = map.PerfectTwins ? owners : null;   // which entry of tolSqOf / centreOf a vertex reads
            var qualities = new MirrorMatchQuality[vertCount];
            var sides = new VertexSide[vertCount];
            var pairs = new int[vertCount];
            map.MatchQualities = qualities;
            map.SideLabels = sides;
            map.MirrorPairs = pairs;

            // -- Side labels (positional), match quality, centre self-map -----
            int centerCount = 0;
            for (int w = 0; w < vertCount; w++)
            {
                Vector3 p = positions[w];
                float c = axisIdx == 0 ? p.x : axisIdx == 1 ? p.y : p.z;
                float centreTolOfW = centreOf[SlotOf(tolOwners, w, centreOf.Length)];
                if (c < -centreTolOfW)
                {
                    sides[w] = VertexSide.Negative;
                    qualities[w] = MirrorMatchQuality.Unmatched;
                    pairs[w] = -1;
                }
                else if (c > centreTolOfW)
                {
                    sides[w] = VertexSide.Positive;
                    qualities[w] = MirrorMatchQuality.Unmatched;
                    pairs[w] = -1;
                }
                else
                {
                    sides[w] = VertexSide.Center;
                    qualities[w] = MirrorMatchQuality.Center;
                    pairs[w] = w;
                    centerCount++;
                }
            }

            map.LabelMilliseconds = Lap();

            // -- Spatial grid -------------------------------------------------
            // THE GRID DOES NOT DEPEND ON THE AXIS, and that is worth stating because it looks
            // like a saving and is not. The cell size is `tol`, which comes from
            // `data.AverageEdgeLength` (or the caller's explicit tolerance), and the keys come
            // from the welded positions — nothing here reads `axis`. So two axes built over the
            // same buffer could share one grid.
            //
            // It is deliberately NOT shared, on the measurement rather than on principle. Since
            // this grid was flattened the phase costs 2.3 ms of a 33 ms build, so sharing it
            // would take a two-axis rebuild from about 61 ms to 59 — and the lifetime rule
            // (MeshEditorSession.SymmetryAxisInUse) means the ordinary session has ONE axis in
            // use, where sharing saves exactly nothing. Against that, a grid that outlives one
            // call has to be invalidated when the welded positions move, and EnsureSymmetryMap is
            // allowed to run inside a live stroke, where they have moved and the commit stamp has
            // not. A stale grid there would pair vertices against positions they have left, which
            // is the class of bug this release exists to remove. Two milliseconds is not worth
            // buying it back.
            // Exact mirrors: the largest mesh's tolerance (each vertex is held to its own mesh's below), never so small a
            // cell that a coordinate's cell index leaves the int range.
            float maxCoordinate = 0f;
            if (map.PerfectTwins)
                for (int w = 0; w < vertCount; w++)
                {
                    Vector3 p = positions[w];
                    maxCoordinate = Mathf.Max(maxCoordinate, Mathf.Max(Mathf.Abs(p.x), Mathf.Max(Mathf.Abs(p.y), Mathf.Abs(p.z))));
                }
            float cellSize = Mathf.Max(tol, 1e-5f, maxCoordinate * 1e-8f);
            float invCell = 1f / cellSize;
            var cellKeys = new long[vertCount];
            for (int w = 0; w < vertCount; w++)
            {
                Vector3 p = positions[w];
                cellKeys[w] = HashCell(
                    Mathf.FloorToInt(p.x * invCell),
                    Mathf.FloorToInt(p.y * invCell),
                    Mathf.FloorToInt(p.z * invCell));
            }
            CellGrid grid = CellGrid.Build(cellKeys, vertCount);

            map.GridMilliseconds = Lap();

            // -- Pass 1: per-vertex nearest-opposite candidate ----------------
            int[] best = new int[vertCount];
            float[] bestSq = new float[vertCount];

            // ON SEVERAL THREADS (Docs/34, S3, SpeedPaths.ParallelPairingCandidates). Each vertex's
            // search reads the positions, the sides, the owners and the grid, none of which this
            // pass writes, and writes only its own two slots, best[w] and bestSq[w]. So a vertex
            // gets the same candidate whichever thread runs it and in whatever order: the search
            // itself is the sequential code, cell by cell and vertex by vertex, and its tie rule
            // (the first of two equidistant candidates wins) is inside one vertex's search, where
            // nothing changed. Passes 2 and 3, which DO depend on order (the greedy pass takes a
            // contested partner for whoever comes first), stay sequential below.
            if (SpeedPaths.ParallelPairingCandidates && vertCount >= ParallelCandidatesFrom)
            {
                int chunk = Math.Max(Math.Max(1, ParallelChunkAtLeast), vertCount / (Environment.ProcessorCount * 4));
                // A copy for the lambda to capture, so `grid` itself stays a plain local for the
                // other passes. The struct holds only array references: the same grid.
                CellGrid shared = grid;
                Parallel.ForEach(Partitioner.Create(0, vertCount, chunk), range =>
                {
                    for (int w = range.Item1; w < range.Item2; w++)
                        best[w] = CandidateOf(w, axisIdx, sides, positions, in shared, invCell, tolSqOf[SlotOf(tolOwners, w, tolSqOf.Length)], owners, out bestSq[w]);
                });
                MeshEditorCounters.ParallelPairingPasses++;
            }
            else
            {
                // The old path, verbatim.
                for (int w = 0; w < vertCount; w++)
                {
                    if (sides[w] == VertexSide.Center) { best[w] = -1; bestSq[w] = float.PositiveInfinity; continue; }

                    Vector3 mirrored = positions[w];
                    if (axisIdx == 0) mirrored.x = -mirrored.x;
                    else if (axisIdx == 1) mirrored.y = -mirrored.y;
                    else mirrored.z = -mirrored.z;

                    int cand = FindNearestOnOppositeSide(
                        mirrored, w, sides, positions,
                        in grid, invCell, tolSqOf[SlotOf(tolOwners, w, tolSqOf.Length)], out float candSq, owners);

                    best[w] = cand;
                    bestSq[w] = candSq;
                }
            }

            // -- Pass 1b: coincident candidates (Split Faces) ---------------
            // Two welded vertices of one mesh at exactly one point exist only where Split Faces
            // copied a rim vertex (the weld record keeps them apart across sessions too). The
            // search above cannot tell them apart: it takes whichever it met first, so a piece's
            // rim could pair with the other side's kept rim, and then with nothing at all once
            // that one was taken (Docs/24, "Split Faces", symmetry). Their neighbours tell them
            // apart: the kept copy's faces lie outside the cut, the piece's inside. Each such
            // candidate is replaced by the twin whose neighbourhood centre lies nearest to the
            // mirror of the vertex's own. A mesh with no coincident vertices is unchanged, pair
            // for pair.
            map.CoincidentCount = ResolveCoincidentCandidates(data, axisIdx, sides, positions, owners, in grid, best);

            map.CandidateMilliseconds = Lap();

            // -- Pass 2: mutual-best pairs ------------------------------------
            // `pairs[w] >= 0` is what `MirrorPairs.ContainsKey(w)` used to ask: an entry existed
            // exactly for the centre vertices and the ones already paired, which are exactly the
            // entries that are not -1.
            int posPairs = 0;
            for (int w = 0; w < vertCount; w++)
            {
                int cand = best[w];
                if (cand < 0 || cand == w) continue;
                if (pairs[w] >= 0 || pairs[cand] >= 0) continue;
                if (best[cand] != w) continue;

                pairs[w] = cand;
                pairs[cand] = w;
                qualities[w] = MirrorMatchQuality.Position;
                qualities[cand] = MirrorMatchQuality.Position;
                posPairs++;
            }

            // -- Pass 3: greedy by distance (tightest first) ------------------
            // The sort is left exactly as it was, comparison delegate and all. It runs over the
            // leftovers only — 1.8 ms of a 65 ms build on a 69,695-vertex fixture, passes 2 and 3
            // together — and List.Sort is not a stable sort, so ANY change to it can reorder tied
            // distances and hand a contested partner to the other claimant. That is a different
            // pairing for no measurable gain.
            var ordered = new List<int>(vertCount);
            for (int w = 0; w < vertCount; w++)
                if (pairs[w] < 0 && best[w] >= 0)
                    ordered.Add(w);
            ordered.Sort((a, b) => bestSq[a].CompareTo(bestSq[b]));

            for (int k = 0; k < ordered.Count; k++)
            {
                int w = ordered[k];
                int cand = best[w];
                if (pairs[w] >= 0 || pairs[cand] >= 0) continue;

                pairs[w] = cand;
                pairs[cand] = w;
                qualities[w] = MirrorMatchQuality.Position;
                qualities[cand] = MirrorMatchQuality.Position;
                posPairs++;
            }

            map.PairingMilliseconds = Lap();

            // -- The carry reach (Docs/21-two-spaces.md, Docs/34) -----------------
            // Who takes whose weight when a footprint is mirrored is the pairs (PairCarry), and under
            // Spatial the mirror images of the unpaired vertices (ImagesWithin). Before 2.0.76 an
            // unpaired vertex could also copy the nearest vertex at its mirror image within this
            // reach (Mirror Match Nearest); now the reach is only the images' floor and surface.
            // Two average edges with exact twins too: the reach is about the mesh's density, not about pairing.
            map.CarryReach = (map.PerfectTwins ? looseTol : tol) * CarryReachTolerances;
            map.PieceMatchTolerance = map.PerfectTwins ? looseTol : tol;

            // -- Stats --------------------------------------------------------
            int unmatched = 0;
            float maxMatchDist = 0f;
            for (int w = 0; w < vertCount; w++)
            {
                if (qualities[w] == MirrorMatchQuality.Unmatched) { unmatched++; continue; }
                if (qualities[w] == MirrorMatchQuality.Center) continue;

                int m = pairs[w];
                if (m > w)
                {
                    Vector3 mirrored = positions[w];
                    if (axisIdx == 0) mirrored.x = -mirrored.x;
                    else if (axisIdx == 1) mirrored.y = -mirrored.y;
                    else mirrored.z = -mirrored.z;
                    float d = (positions[m] - mirrored).magnitude;
                    if (d > maxMatchDist) maxMatchDist = d;
                }
            }
            map.UnmatchedCount = unmatched;

            map.StatsMilliseconds = Lap();
            total.Stop();
            map.BuildMilliseconds = total.Elapsed.TotalMilliseconds;

            // FINDING 3. This used to be an unconditional Debug.Log. That was fair while a map
            // was built twice in a session's life — once at entry, once if the user picked
            // Symmetry / Rebuild Map (an item until 2.0.85; Check Symmetry pairs again now) — and it stopped being fair in 2.0.23, when rebuilds became
            // automatic: the line then lands in the Console after strokes, and manual check 1's
            // guarantee is that a healthy avatar produces no lines at all. The numbers are worth
            // keeping (the owner's 1048-unmatched reading is one of these), so Build records them
            // and the caller decides where they go. MeshEditorSession writes them to the run log
            // on an automatic rebuild and to the Console when the user asked; the spatial
            // diagnostics overlay prints its own.
            map.BuildSummary =
                $"[SymmetryMap {axis}] avgEdge={avgEdge:F5} " +
                (map.PerfectTwins ? $"exact mirrors only: tol={tol:G3} (largest mesh) centerTol={centerTol:G3}\n" : $"tol={tol:F5} centerTol={centerTol:F5}\n") +
                $"  center={centerCount} position={posPairs * 2} unmatched={unmatched} maxDist={maxMatchDist:F5}\n" +
                $"  verts={vertCount} time={map.BuildMilliseconds:F1}ms" +
                $" (labels={map.LabelMilliseconds:F1} grid={map.GridMilliseconds:F1}" +
                $" candidates={map.CandidateMilliseconds:F1} pairing={map.PairingMilliseconds:F1}" +
                $" stats={map.StatsMilliseconds:F1})" +
                (map.CoincidentCount > 0 ? "\n" + $"  coincident (split rims) told apart by their neighbors={map.CoincidentCount}" : "");

            map.IsBuilt = true;
            return map;
        }

        // ─────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// From this many welded vertices pass 1 runs on several threads
        /// (<see cref="SpeedPaths.ParallelPairingCandidates"/>). One search is about 0.4 µs (27 ms
        /// over 69,695 vertices), so below a few thousand vertices the whole pass costs less than
        /// handing it out; the same bound as <see cref="FootprintMeasure.ParallelCandidates"/>.
        /// A field, not a constant, so a test can send a small fixture down the parallel path.
        /// </summary>
        internal static int ParallelCandidatesFrom = 4096;

        /// <summary>
        /// The smallest run of vertices one task takes. A test lowers it, with
        /// <see cref="ParallelCandidatesFrom"/>, so a small fixture is cut into many runs.
        /// </summary>
        internal static int ParallelChunkAtLeast = 512;

        /// <summary>Which per-mesh tolerance vertex <paramref name="w"/> reads: its mesh's, or the only one.</summary>
        static int SlotOf(int[] owners, int w, int slots)
        {
            if (owners == null) return 0;
            int o = owners[w];
            return (uint)o < (uint)slots ? o : 0;
        }

        /// <summary>
        /// Pass 1 for one vertex: the body of the sequential loop in <see cref="Build"/>, word for
        /// word, returning what it stores. Reads only; safe on any thread.
        /// </summary>
        static int CandidateOf(int w, int axisIdx, VertexSide[] sides, Vector3[] positions,
            in CellGrid grid, float invCell, float tolSq, int[] owners, out float candSq)
        {
            if (sides[w] == VertexSide.Center) { candSq = float.PositiveInfinity; return -1; }

            Vector3 mirrored = positions[w];
            if (axisIdx == 0) mirrored.x = -mirrored.x;
            else if (axisIdx == 1) mirrored.y = -mirrored.y;
            else mirrored.z = -mirrored.z;

            return FindNearestOnOppositeSide(
                mirrored, w, sides, positions,
                in grid, invCell, tolSq, out candSq, owners);
        }

        /// <summary>
        /// Pass 1b of <see cref="Build"/>: where a vertex's candidate shares its exact position with
        /// other welded vertices of its mesh (a Split Faces rim), the candidate becomes the one of
        /// them whose neighbourhood centre (the mean of its neighbours' positions) lies nearest to the
        /// mirror of the vertex's own; a tie keeps the lowest index. Returns how many welded vertices
        /// have a coincident twin. Exact equality only: a weld by distance never leaves two welded
        /// vertices at one point, so nothing else changes.
        /// </summary>
        static int ResolveCoincidentCandidates(EditableMeshData data, int axisIdx, VertexSide[] sides, Vector3[] positions,
            int[] owners, in CellGrid grid, int[] best)
        {
            // Rings of coincident vertices: next[w] is the next one at w's point, back round to w.
            int[] next = null;
            int coincident = 0;
            CellSlot[] slots = grid.Slots;
            int[] entries = grid.Entries;
            for (int s = 0; s < slots.Length; s++)
            {
                int count = slots[s].Count;
                if (count < 2) continue;
                int start = slots[s].Start, end = start + count;
                for (int i = start; i < end; i++)
                {
                    int a = entries[i];
                    if (next != null && next[a] >= 0) continue;   // already in a ring
                    int last = a;
                    for (int j = i + 1; j < end; j++)
                    {
                        int b = entries[j];
                        if (positions[b].x != positions[a].x || positions[b].y != positions[a].y || positions[b].z != positions[a].z) continue;
                        if (owners != null && owners[b] != owners[a]) continue;
                        if (next == null)
                        {
                            next = new int[positions.Length];
                            for (int k = 0; k < next.Length; k++) next[k] = -1;
                        }
                        if (next[b] >= 0) continue;
                        if (last == a) coincident++;
                        next[last] = b;
                        last = b;
                        coincident++;
                    }
                    if (last != a) next[last] = a;
                }
            }
            if (next == null) return 0;

            for (int w = 0; w < best.Length; w++)
            {
                int candidate = best[w];
                if (candidate < 0 || next[candidate] < 0) continue;
                Vector3 mine = NeighbourhoodCentre(data, positions, w);
                if (axisIdx == 0) mine.x = -mine.x;
                else if (axisIdx == 1) mine.y = -mine.y;
                else mine.z = -mine.z;
                int chosen = -1;
                float chosenSq = float.PositiveInfinity;
                int j = candidate;
                do
                {
                    if (j != w && (sides[w] == VertexSide.Center || sides[j] == VertexSide.Center || sides[j] != sides[w]))
                    {
                        float sq = (NeighbourhoodCentre(data, positions, j) - mine).sqrMagnitude;
                        if (sq < chosenSq || (sq == chosenSq && j < chosen))
                        {
                            chosenSq = sq;
                            chosen = j;
                        }
                    }
                    j = next[j];
                } while (j != candidate);
                if (chosen >= 0) best[w] = chosen;
            }
            return coincident;
        }

        /// <summary>The mean of welded vertex <paramref name="w"/>'s neighbours' positions; its own position when it has none.</summary>
        static Vector3 NeighbourhoodCentre(EditableMeshData data, Vector3[] positions, int w)
        {
            Vector3 sum = Vector3.zero;
            int n = 0;
            if (data.AdjOffsets != null && data.AdjNeighbors != null && w + 1 < data.AdjOffsets.Length)
            {
                for (int i = data.AdjOffsets[w]; i < data.AdjOffsets[w + 1]; i++) { sum += positions[data.AdjNeighbors[i]]; n++; }
            }
            else if (data.WeldedAdjacency != null && w < data.WeldedAdjacency.Length && data.WeldedAdjacency[w] != null)
            {
                foreach (int u in data.WeldedAdjacency[w]) { sum += positions[u]; n++; }
            }
            return n > 0 ? sum / n : positions[w];
        }

        /// <summary>
        /// Find the nearest vertex on the opposite side of <paramref name="self"/> to
        /// <paramref name="target"/> (which is typically the mirror of self). Center-
        /// labeled vertices are compatible with any side.
        /// </summary>
        /// <remarks>
        /// THE HOT LOOP OF THE WHOLE BUILD: 51.4 ms of a 65.1 ms build on a 69,695-vertex fixture,
        /// because it runs once per vertex and probes 27 cells each time. What it does is
        /// unchanged to the letter — same 27 cells, in the same order, same vertices within each,
        /// same strict <c>&lt;</c> so that a tie still goes to the first one examined. What changed
        /// is how it gets there:
        ///
        /// * the grid is <see cref="CellGrid"/>, four flat arrays, instead of a dictionary of
        ///   lists behind a boxed comparer;
        /// * the 27 cell keys are built from nine products rather than eighty-one, since
        ///   <see cref="HashCell"/> is three multiplies xored together and xor does not care in
        ///   which order it is applied;
        /// * the distance is written out in floats instead of allocating a temporary
        ///   <c>Vector3</c> difference — the same three subtractions, squares and sums, in the
        ///   same order, so the same float comes out;
        /// * the side test's first half and the owner lookup for <paramref name="self"/> are
        ///   hoisted out of the candidate loop, where they never varied.
        /// </remarks>
        static int FindNearestOnOppositeSide(
            Vector3 target, int self, VertexSide[] sides, Vector3[] positions,
            in CellGrid grid, float invCell, float maxSq, out float bestSq, int[] owners = null)
        {
            int best = -1;
            bestSq = maxSq;

            int cx = Mathf.FloorToInt(target.x * invCell);
            int cy = Mathf.FloorToInt(target.y * invCell);
            int cz = Mathf.FloorToInt(target.z * invCell);

            VertexSide mySide = sides[self];
            bool myNotCenter = mySide != VertexSide.Center;
            bool byOwner = owners != null;
            int myOwner = byOwner ? owners[self] : 0;

            float tx = target.x, ty = target.y, tz = target.z;

            ulong[] occupied = grid.Occupied;
            CellSlot[] slots = grid.Slots;
            int[] entries = grid.Entries;
            int mask = grid.Mask;
            int shift = grid.Shift;

            long xm, x0, xp, ym, y0, yp, zm, z0, zp;
            unchecked
            {
                xm = (long)(cx - 1) * 73856093L; x0 = (long)cx * 73856093L; xp = (long)(cx + 1) * 73856093L;
                ym = (long)(cy - 1) * 19349663L; y0 = (long)cy * 19349663L; yp = (long)(cy + 1) * 19349663L;
                zm = (long)(cz - 1) * 83492791L; z0 = (long)cz * 83492791L; zp = (long)(cz + 1) * 83492791L;
            }

            // dx, dy, dz each run -1, 0, +1, in that order — the order the dictionary version used,
            // which is what decides a tie.
            for (int ix = 0; ix < 3; ix++)
            {
                long kx = ix == 0 ? xm : ix == 1 ? x0 : xp;
                for (int iy = 0; iy < 3; iy++)
                {
                    long kxy = kx ^ (iy == 0 ? ym : iy == 1 ? y0 : yp);
                    for (int iz = 0; iz < 3; iz++)
                    {
                        long key = kxy ^ (iz == 0 ? zm : iz == 1 ? z0 : zp);

                        int slot = (int)(((ulong)key * CellGrid.Fibonacci) >> shift);
                        bool occupiedSlot = false;
                        while ((occupied[slot >> 6] & (1UL << slot)) != 0UL)
                        {
                            if (slots[slot].Key == key) { occupiedSlot = true; break; }
                            slot = (slot + 1) & mask;
                        }
                        if (!occupiedSlot) continue;               // nothing in this cell

                        int start = slots[slot].Start;
                        int end = start + slots[slot].Count;
                        for (int i = start; i < end; i++)
                        {
                            int j = entries[i];
                            if (j == self) continue;
                            if (byOwner && owners[j] != myOwner) continue;

                            VertexSide oSide = sides[j];
                            if (myNotCenter && oSide != VertexSide.Center && mySide == oSide)
                                continue;

                            Vector3 p = positions[j];
                            float dx = p.x - tx, dy = p.y - ty, dz = p.z - tz;
                            float sq = dx * dx + dy * dy + dz * dz;
                            if (sq < bestSq)
                            {
                                bestSq = sq;
                                best = j;
                            }
                        }
                    }
                }
            }

            return best;
        }

        /// <summary>
        /// The cell key. Three multiplies xored together, which means DIFFERENT CELLS CAN COLLIDE
        /// into one key — and that is deliberately kept, not repaired. A collision only ever adds
        /// candidates to a search, never removes one, and an added candidate can only win if it is
        /// within the tolerance of the target, which puts it inside the 27 cells being searched
        /// anyway. So the collisions are harmless; but changing them would reorder the candidates
        /// a search examines, and the first candidate at a tied distance is the one that wins.
        /// </summary>
        static long HashCell(int x, int y, int z)
        {
            unchecked
            {
                return (long)x * 73856093L ^ (long)y * 19349663L ^ (long)z * 83492791L;
            }
        }

        /// <summary>
        /// This vertex's mirror partner, or -1 when it has none — including when the index is
        /// outside the mesh this map was built from, which is what the dictionary lookup this
        /// replaces also answered.
        /// </summary>
        public int GetMirror(int weldedIndex)
        {
            int[] pairs = MirrorPairs;
            return (uint)weldedIndex < (uint)pairs.Length ? pairs[weldedIndex] : -1;
        }

        public MirrorMatchQuality GetMatchQuality(int weldedIndex)
        {
            if (MatchQualities == null || (uint)weldedIndex >= (uint)MatchQualities.Length)
                return MirrorMatchQuality.Unmatched;
            return MatchQualities[weldedIndex];
        }

        public Vector3 MirrorDelta(Vector3 delta)
        {
            int axisIdx = (int)Axis;
            delta[axisIdx] = -delta[axisIdx];
            return delta;
        }

        /// <summary>
        /// Mirror a WORLD-space rotation across this map's symmetry plane, using the edit frame of
        /// the mesh the map was built from.
        /// </summary>
        /// <remarks>
        /// The transform tools hand this a world rotation, but <see cref="Axis"/> is a MESH axis.
        /// The two only agree while the edit frame carries mesh axis k to world axis k. Turn an
        /// avatar 90 degrees about Y in the scene and mesh X points along world Z, so negating the
        /// world X components — which is what this did before — reflects about a plane the user
        /// never chose. That happens at the bind pose, on a healthy rig.
        /// </remarks>
        public Quaternion MirrorRotation(Quaternion rotation)
        {
            return MirrorRotation(rotation, EditFrame);
        }

        /// <summary>
        /// Mirror a WORLD-space rotation across this map's symmetry plane, carried into world by
        /// an explicit <paramref name="editToWorld"/>. Callers that hold a better frame than the
        /// mesh-wide one — a per-vertex skin frame, or the representative bone matrix the transform
        /// tools use while Skinned Display is on — pass it here.
        /// </summary>
        /// <remarks>
        /// A reflection reverses the angle of a rotation and reflects its axis, so in quaternion
        /// terms it reflects the vector part and leaves the scalar part alone:
        /// <c>(w, v) -> (w, 2(v.n)n - v)</c> for a unit plane normal n. Length is preserved, so the
        /// result stays a unit quaternion for Slerp, and mirroring twice returns the input.
        ///
        /// With an axis-aligned frame this is bit-identical to the per-component negation it
        /// replaces, which is why it is inert on an untouched avatar.
        /// </remarks>
        public Quaternion MirrorRotation(Quaternion rotation, Matrix4x4 editToWorld)
        {
            Vector3 n = MirrorPlaneNormal(editToWorld, Axis);
            var v = new Vector3(rotation.x, rotation.y, rotation.z);
            Vector3 mirrored = 2f * Vector3.Dot(v, n) * n - v;
            return new Quaternion(mirrored.x, mirrored.y, mirrored.z, rotation.w);
        }

        /// <summary>
        /// World normal of the symmetry plane: the mesh plane <c>axis = 0</c> put through
        /// <paramref name="editToWorld"/>. That plane is spanned by the images of the other two
        /// mesh axes, so its normal is row <c>axis</c> of the frame's inverse. It is the same plane
        /// <c>DragCache.MirrorWorldPivot</c> reflects a pivot about, which is what lets a mirrored
        /// rotation and the pivot it turns around agree.
        /// </summary>
        static Vector3 MirrorPlaneNormal(Matrix4x4 editToWorld, SymmetryAxis axis)
        {
            int k = (int)axis;
            Vector4 row = editToWorld.inverse.GetRow(k);
            var n = new Vector3(row.x, row.y, row.z);
            float length = n.magnitude;
            if (length > 1e-9f && !float.IsNaN(length))
                return n / length;

            // Degenerate or non-invertible frame. Fall back to reading the mesh axis as a world
            // axis, which is exactly what this code did before the frame was taken into account,
            // rather than returning a zero normal and silently killing the mirror.
            var fallback = Vector3.zero;
            fallback[k] = 1f;
            return fallback;
        }

        /// <summary>
        /// The three scale factors of a mirrored scale, which are the three factors unchanged —
        /// for every edit frame and every plane.
        /// </summary>
        /// <remarks>
        /// Deliberately frame-free, and that is not an oversight. The scale tool applies
        /// <c>S = G diag(s) G-inverse</c> for a gizmo rotation G. Mirroring that map about any plane
        /// gives <c>W S W</c>, which stretches the MIRRORED gizmo axes by the very same three
        /// numbers: a reflection moves the axes the factors are attached to and leaves the factors
        /// alone. So there is nothing here for an edit frame to correct. What is frame-dependent in
        /// a mirrored scale — the pivot and the gizmo rotation — belongs to the caller.
        /// Proved by <c>MirrorAxisTests.MirroringAScaleNeverChangesItsThreeFactors</c>.
        /// </remarks>
        public Vector3 MirrorScale(Vector3 scale)
        {
            return scale;
        }
    }

    public enum SymmetryAxis
    {
        X = 0,
        Y = 1,
        Z = 2
    }
}
