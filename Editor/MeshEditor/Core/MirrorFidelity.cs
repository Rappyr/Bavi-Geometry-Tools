using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// How faithfully a mirrored edit renders on the rig that is loaded right now.
    ///
    /// The editor writes the SHAPE MIRROR: the partner vertex gets <c>R d</c>, where <c>R</c> is the
    /// mirror in bind-pose space (diag(-1,1,1) for X, what <see cref="SymmetryMap.MirrorDelta"/>
    /// does). That is the only mirror a blendshape can carry, because a blendshape is a bind-space
    /// delta replayed under whatever pose is live later. See Docs/20-editing-a-posed-mesh.md.
    ///
    /// What the user SEES is that delta pushed through the partner's skin frame. Linear blend
    /// skinning is affine per vertex — <c>x_v = A_v p_v + c_v</c> with
    /// <c>A_v = SUM_i w_i (bones[i].localToWorldMatrix * bindposes[i])</c> — so for a world drag
    /// <c>D</c> on vertex v the partner's displayed movement is exactly
    ///
    ///     A_v' * R * A_v^-1 * D
    ///
    /// while a mirrored drag would have put it at <c>W D</c>, with <c>W = E R E^-1</c> the same
    /// mirror carried into world by the EDIT FRAME <c>E</c> (<see cref="EditableMeshData.LocalToWorld"/>,
    /// the root bone's skin frame). The difference of those two is the whole of the fault, and
    /// <c>||D||</c> factors out of it, so the governing number for ONE PAIR is
    ///
    ///     pairError(v) = || A_v' * R * A_v^-1  -  W ||        (operator norm, dimensionless)
    ///
    /// It is a FRACTION OF THE DRAG, not a length. That is why it can be judged when symmetry is
    /// switched on without guessing how far anyone is about to pull — the objection that rules out
    /// a threshold on a bind-pose difference or on a mirror residual (Docs/20, "What I would not
    /// do").
    ///
    /// WHAT THE NUMBER IS MADE OF, said exactly, because the warning's wording depends on it.
    /// Only the 3x3 parts enter, so a bone that has merely been MOVED contributes exactly zero.
    /// What does contribute is (a) the two sides' bone ROTATIONS and SCALES failing to be mirrors
    /// of each other, and (b) the two vertices' BONE WEIGHTS failing to be mirrors of each other —
    /// which only shows up once the rig is posed, since at bind every bone carries the same
    /// matrix and any weights blend to it. Both are real; neither is "distance from bind pose".
    ///
    /// Three properties follow from the algebra, and each is pinned in MirrorFidelityTests:
    ///   - 0 at the bind pose, where every A_i is the same matrix and A_v = A_v' = E.
    ///   - 0 for any mirror-symmetric pose or symmetric scale WITH MIRRORED WEIGHTS, however far
    ///     from bind, because that is precisely the condition A_v' = W A_v R, which makes the
    ///     expression collapse to W (R*R = I). Legitimate posing therefore cannot raise an alarm
    ///     on its own. Real avatars are weighted by hand and their weights are NOT exactly
    ///     mirrored, which is what <see cref="Report.IsSignificant"/> exists to survive.
    ///   - exactly 2*sin(phi/2) when the partner bone is rotated by phi away from its
    ///     mirror-correct placement; exactly 2.00 for a half-turn bone, which is the fault found
    ///     on the owner's Trousers prefab.
    /// </summary>
    public static class MirrorFidelity
    {
        /// <summary>
        /// Below this fraction of the drag a miss cannot be seen at all. It is NOT the alarm
        /// threshold — see <see cref="MissError"/> for that — it is the floor below which the
        /// number stops meaning anything.
        ///
        /// Why 1%: the number is "how far the partner lands from the mirrored position, per unit
        /// of drag". A large sculpt stroke on an avatar is around 10 cm, so 1% of it is 1 mm.
        /// One millimetre is under half an average edge on a normal avatar mesh, which is also
        /// the tolerance the editor's own mirror pairing works at (AverageEdgeLength * 0.5,
        /// SymmetryMap.Build) — below the resolution at which the mesh itself distinguishes two
        /// positions. Read the other way, 1% is a partner bone sitting 2*asin(0.005) = 0.57
        /// degrees off its mirror placement.
        /// </summary>
        public const float NegligibleError = 0.01f;

        /// <summary>
        /// How far one pair has to miss before it counts as MISSING. A quarter of the drag.
        ///
        /// WHY THIS IS NOT 1%, and it is the whole argument for the feature. Hand-weighted
        /// avatars do not have exactly mirrored weights, and on a POSED rig unmirrored weights
        /// produce a real, non-zero pair error. Its size is bounded by the weight discrepancy
        /// times how far apart the bones being blended are:
        ///
        ///     pairError  ~=  SUM_j |w'_j - w_j|  *  || (A_j - A_ref) A_ref^-1 ||
        ///
        /// The second factor is 2*sin(phi/2) for two bones phi apart, so it is 1.41 at a joint
        /// bent 90 degrees and 1.73 at 120 degrees — past anything a person poses. A few percent
        /// of weight noise across such a joint therefore lands around 0.03-0.05, three to five
        /// times the 1% invisibility floor. Gate at 1% and a perfectly healthy hand-weighted
        /// avatar lights up wherever it is bent, which is exactly the false positive that would
        /// train the reader to ignore the line.
        ///
        /// A quarter of the drag needs a weight discrepancy of 0.25/1.41 = 18% of a vertex's
        /// weight at a 90-degree joint, or 12% at the theoretical maximum spread of 2. That is
        /// not noise; that is a vertex bound to the wrong bone. Meanwhile a genuine rig fault
        /// sails over it: the owner's half-turn bone reads 2.00, eight times this bar, and even
        /// a bone only 14.4 degrees off its mirror placement reads 0.25.
        ///
        /// WHAT THIS DELIBERATELY MISSES: a whole region off by less than 0.25 — a bone under
        /// about 14 degrees from its mirror placement. That miss is real but it is the same size
        /// as hand-weighting noise, so no threshold on this quantity can tell the two apart. The
        /// honest choice is silence rather than a line the reader learns to skip.
        /// </summary>
        public const float MissError = 0.25f;

        /// <summary>
        /// The share of <see cref="Report.SampledVertices"/> that has to miss before the warning is
        /// worth saying. One sampled vertex in a hundred.
        ///
        /// WHY A SHARE AND NOT THE WORST. A genuine rig fault is REGIONAL: one bone is off its
        /// mirror placement, and every vertex that bone drives misses together — a whole run of
        /// them, because the vertices sharing a bone's influence form contiguous runs in mesh
        /// order. Weight asymmetry is SCATTERED: individual vertices whose hand-painted weights
        /// differ from their partner's, unrelated to each other. The single worst sample cannot
        /// tell those apart — one bad individual and one bad limb both raise the maximum — but
        /// the share can, because only one of them brings its neighbours.
        ///
        /// Why one in a hundred: it is the smallest run that a person names as a thing. The
        /// report that started this work said "some metal pieces on the bottom of the right leg"
        /// — a trim piece on a garment mesh, order of a percent of its vertices. Below that we
        /// are looking at a scatter of individuals, which is a weighting question and not the
        /// rig question this line asks the reader to go and check.
        ///
        /// WHAT THIS BAR COSTS, ON THE OWNER'S OWN MESH, AND WHY IT STILL DOES NOT MOVE.
        /// Their Trousers is 69482 welded vertices, so the stride is ceil(69482/4096) = 17 and
        /// 4008 samples measure. One percent of that is 41 samples, and 41 samples at stride 17
        /// is about 697 welded vertices — roughly 349 on each side of the plane. So a faulty
        /// region smaller than about 350 vertices per side is SILENT to this gate on that mesh,
        /// by design and by arithmetic.
        ///
        /// The obvious repair is to lower the bar, and it is the wrong one. At 0.1% the share
        /// stops binding on a 69k mesh and <see cref="MinimumMissingSamples"/> takes over, which
        /// is 4 samples — 34 welded vertices per side. That is below the size of ordinary
        /// hand-weighting damage, and it is precisely the case
        /// MirrorFidelityTests.AScatterOfMisweightedVerticesStaysSilentThoughEachIsWorseThanTheBar
        /// refuses: twelve scattered samples of 1640, 0.73%, every one of them over
        /// <see cref="MissError"/> and none of them a rig fault. Moving the bar brings back the
        /// false positive the gate was built to remove.
        ///
        /// That arithmetic is not left in this comment where nobody meets it.
        /// <see cref="VerticesNeededToFire"/> is the same formula as code, and
        /// <see cref="DescribeOnDemand"/> prints its answer FOR THE MESH IN HAND every time the
        /// gate does not fire — so "why is there no warning?" is answered with the size of the
        /// fault that would have produced one, rather than with silence.
        ///
        /// The small region is found a different way instead: <see cref="Report.WorstRegion"/>
        /// reports the longest RUN of neighbouring samples over the bar, which separates a piece
        /// of the mesh from a scatter of individuals — down to the SAMPLE STRIDE, below which it
        /// resolves nothing; see <see cref="Region"/> for what that costs on a real mesh. The gate
        /// decides whether to interrupt; the run decides where to look once someone is already
        /// looking.
        /// </summary>
        public const float MissShare = 0.01f;

        /// <summary>
        /// However small the sample, this many missing samples at least — four sampled VERTICES
        /// over <see cref="MissError"/>. Without it a 200-vertex mesh would reach the 1% share on
        /// one stray vertex, which is the alarm this gate exists to refuse.
        ///
        /// WHAT FOUR SAMPLES IS, EXACTLY, because the old reasoning here was wrong. It said each
        /// pair is sampled from both sides, so four samples is two pairs. That holds only while
        /// the stride is 1, which is to say only on a mesh smaller than
        /// <see cref="DefaultSampleLimit"/>; every real avatar is larger, and striding lands on
        /// one side of most pairs and not the other. So four samples is between two and four
        /// distinct pairs depending on the mesh's size. Either way it is more than one vertex,
        /// which is the whole job of this number, and the value is unchanged.
        /// </summary>
        public const int MinimumMissingSamples = 4;

        /// <summary>
        /// How many welded vertices to sample — not pairs; see <see cref="Report.SampledVertices"/>.
        /// See <see cref="Measure"/> for why sampling is sound.
        /// </summary>
        public const int DefaultSampleLimit = 4096;

        /// <summary>
        /// The percentile reported beside the maximum, so one stray vertex reads differently from
        /// a whole limb. 99th because it sits just above <see cref="MissShare"/>: when the warning
        /// fires at exactly the share threshold this is the mildest pair in the region that fired,
        /// and when it does not fire it says how quiet the mesh is away from its worst vertex.
        /// </summary>
        public const float HighPercentile = 0.99f;

        /// <summary>
        /// One welded vertex in this many is measured. <c>ceil(weldedCount / sampleLimit)</c>, so
        /// it is 1 on anything smaller than <see cref="DefaultSampleLimit"/> and 17 on the owner's
        /// 69482-vertex Trousers.
        ///
        /// It is public because it is the unit nearly every other number here is quoted in. A test
        /// fixture runs at stride 1 and a real avatar does not, and a statistic that is not
        /// converted through this is a different statistic on the two.
        /// </summary>
        public static int StrideFor(int weldedCount, int sampleLimit = DefaultSampleLimit)
            => Mathf.Max(1, Mathf.CeilToInt(weldedCount / (float)Mathf.Max(1, sampleLimit)));

        /// <summary>
        /// How many sampled vertices have to be over <see cref="MissError"/> before
        /// <see cref="Report.IsSignificant"/> turns true: <c>max(4, ceil(1% of the sample))</c>.
        /// Exactly the two conditions the gate tests, written once so the line that explains the
        /// gate cannot drift away from the gate.
        /// </summary>
        public static int MissingSamplesNeeded(int sampledVertices)
            => Mathf.Max(MinimumMissingSamples,
                         Mathf.CeilToInt(MissShare * Mathf.Max(0, sampledVertices)));

        /// <summary>
        /// The same threshold in WELDED VERTICES — the units the reader owns, rather than the
        /// units the sampler happens to work in.
        ///
        ///     needed samples  m = max(MinimumMissingSamples, ceil(MissShare * sampledVertices))
        ///     welded vertices V = m * stride
        ///     per side          V / 2
        ///
        /// The stride factor is exact in aggregate, whatever it does to any individual run: one
        /// sample in <c>stride</c> welded vertices is measured, so <c>m</c> samples over the bar
        /// is <c>m * stride</c> welded vertices over it, give or take the sampling phase. The
        /// halving is because a mirror fault has two sides and the stride lands on both in
        /// proportion, so the region a person would point at is half the total.
        ///
        /// ON THE OWNER'S OWN MESH, which is where this number matters: 69482 welded vertices,
        /// stride 17, about 4008 sampled after the unmatched and centre vertices drop out. 1% of
        /// 4008 is 41 samples, and 41 * 17 = 697 welded vertices — roughly 349 a side. A fault
        /// smaller than that cannot raise the automatic warning on that mesh. That is the honest
        /// limit of the share gate, it is not moved by this fix, and
        /// <see cref="DescribeOnDemand"/> now states it in the line itself.
        /// </summary>
        public static int VerticesNeededToFire(int sampledVertices, int stride)
            => MissingSamplesNeeded(sampledVertices) * Mathf.Max(1, stride);

        /// <summary>
        /// Why a report could not be measured. Every one of these used to be the same silence, and
        /// <see cref="Describe"/>'s not-measured sentence — "no skinning, or no mirror pairs to
        /// sample" — could not be reached at all, because the only production caller returned one
        /// line earlier on <c>!Measured</c>. A reader who asks and gets nothing cannot tell a
        /// healthy mesh from a renderer whose bone table does not line up with its mesh, and those
        /// want opposite responses. <see cref="DescribeOnDemand"/> says which one it was.
        /// </summary>
        public enum NotMeasuredReason
        {
            /// <summary>It was measured.</summary>
            None = 0,
            /// <summary>No session, or the session has no edit data.</summary>
            NoSession,
            /// <summary>The edit buffer, the weld map or the positions are missing or empty.</summary>
            NoMeshData,
            /// <summary>There is no built symmetry map for this axis.</summary>
            NoSymmetryMap,
            /// <summary>The edit frame's 3x3 cannot be inverted — a bone scaled to zero at or above the root.</summary>
            EditFrameSingular,
            /// <summary>
            /// Nothing in the session is skinned, or a skinned renderer's bones, bindposes and
            /// weights do not line up with its mesh, so no skin frame could be built.
            /// </summary>
            NoSkinning,
            /// <summary>
            /// Sampling found no pair it could measure: every sampled vertex was unmatched, its
            /// own partner, or carried a skin frame that cannot be inverted.
            /// </summary>
            NoUsablePairs,
            /// <summary>
            /// Side Lock X is on, so the editor deliberately does not apply the X mirror at all.
            /// The SIDE LOCK item of the 2.0.23 review, and the same class of defect as page 19's
            /// finding 7: a reader that ignores Side Lock X while the edit honours it. Not a failure:
            /// there is no mirrored write across this plane, so
            /// how faithfully one would render is not a question about this session.
            /// </summary>
            MirrorNotApplied,
        }

        /// <summary>
        /// The longest RUN of neighbouring sampled vertices over <see cref="MissError"/>.
        ///
        /// WHY A RUN, AND WHY IT IS NOT A SECOND GATE. <see cref="MissShare"/> rests on one
        /// observation: a rig fault is regional and weight noise is scattered, and the vertices
        /// sharing one bone's influence form contiguous runs in mesh order because that is how
        /// modelling packages emit them. The share measures that observation by aggregating it
        /// over the whole mesh, which is the right thing to decide whether to INTERRUPT someone —
        /// and which necessarily goes quiet below a share of the mesh (see <see cref="MissShare"/>
        /// for the arithmetic on the owner's own Trousers: about 350 vertices a side).
        ///
        /// The same observation measured LOCALLY does not go quiet: five neighbouring vertices
        /// over the bar is a run of five however large the mesh is, and six scattered bad weights
        /// are six runs of one however small it is. So the run finds the small region the share
        /// deliberately refuses, without lowering the bar and without firing on a scatter.
        ///
        /// It changes no verdict. <see cref="Report.IsSignificant"/> does not read it. It is
        /// printed by <see cref="DescribeOnDemand"/>, when a user has asked, to say where to look.
        ///
        /// IT IS QUOTED IN WELDED VERTICES, NOT IN SAMPLES. That is THE STRIDE DEFECT of the 2.0.23
        /// review, and it is not the "finding 4" the partner guard below refers to.
        /// As first shipped this carried <see cref="Samples"/> alone. The sample stride depends on
        /// the mesh's size — 1 on every fixture in MirrorFidelityTests, 17 on the owner's 69482
        /// welded Trousers — so one physical region reported "a run of 40" in a test and "a run of
        /// 1" in production. The same words meant two different sizes, which is worse than saying
        /// nothing, because the number looks comparable and is not.
        ///
        /// WHY THE OBVIOUS CONVERSION IS REFUSED. Multiplying the sample count by the stride
        /// asserts that the <c>stride - 1</c> unmeasured vertices between each pair of samples are
        /// over the bar too. Nothing measured them. Worse, it inflates the case that matters most:
        /// one sample would be reported as a run of 17 vertices, which is a claim about 16
        /// vertices nobody looked at.
        ///
        /// WHAT IS REPORTED INSTEAD — a RANGE, and both ends of it are arithmetic on measured
        /// facts rather than an estimate. A run is <c>k</c> samples at welded indices
        /// <c>w, w+s, ..., w+(k-1)s</c>, every one of them over the bar, with the samples on
        /// either side of it measured and UNDER the bar:
        ///
        ///     <see cref="MinVertices"/> = (k-1)*s + 1     first to last sample inclusive
        ///     <see cref="MaxVertices"/> = (k+1)*s - 1     up to s-1 unseen vertices at each end
        ///
        /// The floor is the span actually walked: its two ends were measured over the bar and no
        /// sample between them was under it. The ceiling is where the two bounding CLEAN samples
        /// put the far edges. At stride 1 the two collapse onto <c>k</c> and the range prints as a
        /// single number, so nothing changes on a small mesh and the fixtures still read as they
        /// always did. At stride 17 a 40-vertex region reads "18 to 50" or "35 to 67" depending on
        /// where the samples fell — coarse, but in vertices, and honest about being coarse.
        ///
        /// WHAT THIS DELIBERATELY CANNOT DO, said plainly because the line used to imply the
        /// opposite. At stride <c>s</c> a region shorter than <c>s</c> welded vertices reaches at
        /// most ONE sample, and a single stray vertex also reaches one sample. They are the same
        /// observation. So on the owner's mesh the run resolves nothing below 17 vertices, and a
        /// one-sample run there is NOT evidence of an isolated vertex. The first version of this
        /// called a one-sample run "isolated ... hand-weighting noise rather than a rig fault",
        /// which is true at stride 1 and false at stride 17; that sentence is now printed only
        /// where it is true, and the stride's resolution floor is printed where it is not.
        /// </summary>
        public readonly struct Region
        {
            /// <summary>Consecutive measured samples over <see cref="MissError"/>. 0 when none.</summary>
            public readonly int Samples;
            /// <summary>
            /// One welded vertex in this many was measured. See <see cref="StrideFor"/>. Stored on
            /// the run because the run is meaningless without it.
            /// </summary>
            public readonly int Stride;
            /// <summary>The worst pair error inside the run.</summary>
            public readonly float MaxError;
            /// <summary>The welded index of the worst sample inside the run, or -1.</summary>
            public readonly int WeldedIndex;
            /// <summary>Where that vertex is in the Scene right now.</summary>
            public readonly Vector3 WorldPosition;
            /// <summary>
            /// True when this run is bounded, at one end or both, by a sample that could NOT be
            /// measured — an unmatched vertex, a centre vertex, a skin frame carrying nothing —
            /// rather than by a measured sample under the bar. <see cref="MaxVertices"/> is
            /// derived from the bounding samples being clean, so when this is true the affected
            /// stretch may reach past it. Worth saying on the owner's mesh, where 1048 welded
            /// vertices are unmatched on X alone and any run may end against one.
            /// </summary>
            public readonly bool Open;

            /// <summary>
            /// The run in welded vertices, at least: first sampled vertex to last, inclusive. Every
            /// sample inside this span was measured over the bar. Equals <see cref="Samples"/> at
            /// stride 1.
            /// </summary>
            public int MinVertices => Samples <= 0 ? 0 : (Samples - 1) * Mathf.Max(1, Stride) + 1;

            /// <summary>
            /// The run in welded vertices, at most: the span plus the <c>stride - 1</c> unmeasured
            /// vertices at each end, which the bounding clean samples rule out going further.
            /// Equals <see cref="Samples"/> at stride 1. See <see cref="Open"/> for the one case
            /// where it can be exceeded.
            /// </summary>
            public int MaxVertices => Samples <= 0 ? 0 : (Samples + 1) * Mathf.Max(1, Stride) - 1;

            public Region(int samples, int stride, float maxError, int weldedIndex,
                          Vector3 worldPosition, bool open = false)
            {
                Samples = samples;
                Stride = Mathf.Max(1, stride);
                MaxError = maxError;
                WeldedIndex = weldedIndex;
                WorldPosition = worldPosition;
                Open = open;
            }

            public static Region None => new Region(0, 1, 0f, -1, Vector3.zero);
        }

        /// <summary>What one axis of one session measured.</summary>
        public readonly struct Report
        {
            /// <summary>False when there was nothing to measure: no skinning, no map, no usable pair.</summary>
            public readonly bool Measured;
            /// <summary>Which silence this is, when <see cref="Measured"/> is false.</summary>
            public readonly NotMeasuredReason Reason;
            public readonly SymmetryAxis Axis;
            /// <summary>
            /// Welded VERTICES sampled and measured against their mirror — one sample each, not
            /// one per pair. Whether a pair is sampled from one side or both depends on the
            /// stride: below <see cref="DefaultSampleLimit"/> welded vertices the stride is 1 and
            /// both sides are visited, above it most pairs are seen from one side only. So this
            /// is somewhere between one and two times the number of pairs involved, and it is
            /// never the number of pairs. The Console line prints it and calls it vertices.
            /// </summary>
            public readonly int SampledVertices;
            /// <summary>
            /// One welded vertex in this many was visited. <see cref="StrideFor"/>. Every count in
            /// this report is a count of SAMPLES; multiply by this to talk about the mesh. It is
            /// 1 on every test fixture and 17 on the owner's Trousers, which is why it has to be
            /// carried rather than assumed. 1 on an unmeasured report.
            /// </summary>
            public readonly int Stride;
            /// <summary>
            /// SAMPLED vertices whose partner the map does not know — not mesh vertices. At
            /// stride 17 on the owner's Trousers this reads about 62 where the mesh has 1048.
            /// <see cref="MeshUnmatchedCount"/> is the whole-mesh figure.
            /// </summary>
            public readonly int UnmatchedSkipped;
            /// <summary>SAMPLED vertices where either side's skin frame cannot be inverted.</summary>
            public readonly int SingularSkipped;
            /// <summary>
            /// The map's own <c>UnmatchedCount</c>: an EXACT whole-mesh count of welded vertices
            /// with no partner on this axis, counted at build time over every vertex, not
            /// sampled. 1048 on the owner's Trousers on X, which is the number their run log
            /// quotes and the number the checklist asks them to expect.
            ///
            /// THE SAMPLE-COUNT CLASS, closed rather than patched. Three times now a count of
            /// samples has been presented as a count of vertices: the region run (fixed in the
            /// review of 2.0.23), the skipped counts on the asked-for line, and manual check 5,
            /// which told the owner to expect "about 1048 with no mirror partner" from a field
            /// that would read about 62. Every count in this struct is a count of samples EXCEPT
            /// this one, each is documented as such, and the line that prints them now says
            /// "sampled" in the sentence rather than leaving it to a reader to remember.
            /// </summary>
            public readonly int MeshUnmatchedCount;
            /// <summary>The worst pair error, as a fraction of the drag.</summary>
            public readonly float MaxError;
            /// <summary>The <see cref="HighPercentile"/> pair error, as a fraction of the drag.</summary>
            public readonly float HighPercentileError;
            /// <summary>Sampled vertices over <see cref="MissError"/>.</summary>
            public readonly int MissingSamples;
            /// <summary>Share of <see cref="SampledVertices"/> over <see cref="MissError"/>, 0..1.</summary>
            public readonly float MissingShare;
            /// <summary>Welded index of the worst pair's driven vertex, or -1.</summary>
            public readonly int WorstWeldedIndex;
            /// <summary>Where that vertex is in the Scene right now, so the reader can go and look.</summary>
            public readonly Vector3 WorstWorldPosition;
            /// <summary>Welded index of the worst pair's mirror vertex, or -1.</summary>
            public readonly int WorstPartnerWeldedIndex;
            /// <summary>Where the mirror vertex is in the Scene right now.</summary>
            public readonly Vector3 WorstPartnerWorldPosition;
            /// <summary>The longest run of neighbouring samples over the bar. See <see cref="Region"/>.</summary>
            public readonly Region WorstRegion;

            public Report(bool measured, SymmetryAxis axis, int sampledVertices, int stride,
                          int unmatchedSkipped,
                          int singularSkipped, float maxError, float highPercentileError,
                          int missingSamples, float missingShare,
                          int worstWeldedIndex, Vector3 worstWorldPosition,
                          int worstPartnerWeldedIndex, Vector3 worstPartnerWorldPosition,
                          Region worstRegion = default, NotMeasuredReason reason = NotMeasuredReason.None,
                          int meshUnmatchedCount = 0)
            {
                MeshUnmatchedCount = meshUnmatchedCount;
                Measured = measured;
                Reason = reason;
                WorstRegion = worstRegion;
                Axis = axis;
                SampledVertices = sampledVertices;
                Stride = Mathf.Max(1, stride);
                UnmatchedSkipped = unmatchedSkipped;
                SingularSkipped = singularSkipped;
                MaxError = maxError;
                HighPercentileError = highPercentileError;
                MissingSamples = missingSamples;
                MissingShare = missingShare;
                WorstWeldedIndex = worstWeldedIndex;
                WorstWorldPosition = worstWorldPosition;
                WorstPartnerWeldedIndex = worstPartnerWeldedIndex;
                WorstPartnerWorldPosition = worstPartnerWorldPosition;
            }

            public static Report NotMeasured(SymmetryAxis axis,
                                            NotMeasuredReason reason = NotMeasuredReason.NoUsablePairs)
                => new Report(false, axis, 0, 1, 0, 0, 0f, 0f, 0, 0f, -1, Vector3.zero, -1, Vector3.zero,
                              Region.None, reason);

            /// <summary>
            /// True when a REGION of this mesh will visibly miss its mirror. Silence is the normal
            /// case, and staying silent on a healthy hand-weighted avatar is the condition the
            /// warning was authorised on: see <see cref="MissError"/> and <see cref="MissShare"/>
            /// for why the gate is a share and not the single worst sample.
            /// </summary>
            public bool IsSignificant
                => Measured && MissingSamples >= MinimumMissingSamples && MissingShare >= MissShare;
        }

        /// <summary>
        /// Measure one axis.
        ///
        /// <paramref name="weldedSkinFrame"/> returns a welded vertex's skin frame: the matrix that
        /// carries a delta in the space <paramref name="data"/> holds positions in (bind-pose local
        /// for one mesh, edit space for an aggregate) into world. Only its 3x3 part is read for the
        /// error; the translation is used twice, to place the worst pair's two vertices.
        ///
        /// WHY SAMPLING IS SOUND. The error is a function of the two vertices' bone weights, and
        /// bone weights are piecewise smooth: a mesh has a few dozen to a few hundred bones, and
        /// the vertices sharing one bone's influence form contiguous runs in mesh order, because
        /// that is how modelling packages emit them. Striding evenly over the welded index range
        /// therefore lands samples in every run in proportion to its size — which is exactly what
        /// the share gate needs, since it is measuring how much of the mesh misses. A run too
        /// small to catch a single sample at stride ceil(N/4096) is under 1/4096 of the mesh, far
        /// below the share this reports on anyway.
        /// </summary>
        public static Report Measure(EditableMeshData data, SymmetryMap map, Matrix4x4 editFrame,
                                     Func<int, Matrix4x4> weldedSkinFrame,
                                     int sampleLimit = DefaultSampleLimit)
        {
            SymmetryAxis axis = map != null ? map.Axis : SymmetryAxis.X;
            if (data == null || weldedSkinFrame == null)
                return Report.NotMeasured(axis, NotMeasuredReason.NoSession);
            if (map == null || !map.IsBuilt)
                return Report.NotMeasured(axis, NotMeasuredReason.NoSymmetryMap);
            if (data.Weld == null || data.WeldedPositions == null)
                return Report.NotMeasured(axis, NotMeasuredReason.NoMeshData);

            int weldedCount = Mathf.Min(data.Weld.WeldedCount, data.WeldedPositions.Length);
            if (weldedCount <= 0)
                return Report.NotMeasured(axis, NotMeasuredReason.NoMeshData);

            // W = E R E^-1: the bind-space mirror carried into world by the edit frame.
            M3 edit = M3.Linear(editFrame);
            if (!edit.TryInverse(out M3 editInverse))
                return Report.NotMeasured(axis, NotMeasuredReason.EditFrameSingular);
            M3 mirror = M3.Mirror((int)axis);
            M3 viewMirror = M3.Multiply(M3.Multiply(edit, mirror), editInverse);

            int stride = StrideFor(weldedCount, sampleLimit);
            var errors = new List<float>(Mathf.Min(weldedCount, sampleLimit) + 1);
            // Exact twins only since 2026-11-29: on a sloppily exported outfit few vertices have one, and the pose note
            // found nothing to sample. A vertex without a twin is sampled against its mirror image's anchor across the
            // plane instead (the links the tools last built; none are built here, so a repaint never rebuilds them): a
            // vertex near its mirror image, whose skin frame is the other side's. The note judges the bones, so that is
            // close enough (the owner: "It's fine if it isn't perfect").
            MirrorImages anchors = map.PerfectTwins ? map.ImagesBuilt : null;
            int unmatched = 0;
            int singular = 0;
            int missing = 0;
            float worst = 0f;
            int worstWelded = -1;
            int worstPartner = -1;

            // The longest run of neighbouring samples over the bar, tracked in SAMPLE order
            // because that is mesh order. See Region for why a run is the statistic that finds a
            // region too small for the share gate without moving the share gate — and for why it
            // is reported in WELDED VERTICES, which is the stride away from what is counted here.
            //
            // A sample that could not be measured ENDS a run, and marks it OPEN. The run is meant
            // to name a piece of the mesh a reader can go and look at, and a vertex whose partner
            // the map does not know, or whose skin frame carries nothing, is not part of a piece
            // that can be spoken about — but neither does it prove the piece stops there, which is
            // the difference Region.Open carries.
            int runSamples = 0;
            float runWorst = 0f;
            int runWorstWelded = -1;
            bool runOpenStart = false;
            int bestRun = 0;
            float bestRunWorst = 0f;
            int bestRunWelded = -1;
            bool bestRunOpen = false;
            // Before the first sample there is no mesh, so a run that starts at the first sample
            // is bounded there exactly as tightly as Region.MaxVertices assumes. Same at the end
            // of the loop: the stretch cannot reach past the last welded vertex.
            bool previousSampleWasUnderTheBar = true;

            // Closing a run is the only place a candidate is judged, because whether it is OPEN is
            // not known until it ends.
            void EndRun(bool closedByAMeasuredCleanSample)
            {
                if (runSamples > 0)
                {
                    bool open = runOpenStart || !closedByAMeasuredCleanSample;
                    if (runSamples > bestRun || (runSamples == bestRun && runWorst > bestRunWorst))
                    {
                        bestRun = runSamples;
                        bestRunWorst = runWorst;
                        bestRunWelded = runWorstWelded;
                        bestRunOpen = open;
                    }
                }
                runSamples = 0; runWorst = 0f; runWorstWelded = -1; runOpenStart = false;
            }

            for (int w = 0; w < weldedCount; w += stride)
            {
                int partner = map.GetMirror(w);
                if (partner < 0 && anchors != null && w < anchors.LinkOf.Length && anchors.LinkOf[w] >= 0 && !anchors.IsSelf(anchors.LinkOf[w]))
                {
                    // Only an anchor within half an average edge of the image (the old pairs' distance): one farther off may
                    // follow other bones and raise a false "Pose not mirrored" (the review, 2026-11-29).
                    int a = anchors.Anchors[anchors.LinkOf[w]];
                    Vector3 image = data.WeldedPositions[w];
                    image[(int)axis] = -image[(int)axis];
                    float near = map.PieceMatchTolerance;
                    if ((uint)a < (uint)data.WeldedPositions.Length && (image - data.WeldedPositions[a]).sqrMagnitude <= near * near)
                        partner = a;
                }
                if (partner < 0)
                {
                    unmatched++;
                    EndRun(false);
                    previousSampleWasUnderTheBar = false;
                    continue;
                }
                // A centre vertex is its own partner: the mirror writes nothing new there.
                if (partner == w || partner >= weldedCount)
                {
                    EndRun(false);
                    previousSampleWasUnderTheBar = false;
                    continue;
                }

                M3 driven = M3.Linear(weldedSkinFrame(w));
                if (!driven.TryInverse(out M3 drivenInverse))
                {
                    // A vertex with no weight at all blends to a zero matrix; Unity's inverse of
                    // that is zero rather than an exception, so it has to be caught here.
                    singular++;
                    EndRun(false);
                    previousSampleWasUnderTheBar = false;
                    continue;
                }
                M3 partnerFrame = M3.Linear(weldedSkinFrame(partner));
                // Finding 4. The partner needs the same guard as the driven vertex. Its frame is
                // never inverted here, so nothing blows up without this check — it silently reads
                // ||0 - W|| = ||W||, about 1.00, and one partner with no bone weight at all would
                // then be reported as a mirror fault. It is a dead vertex, not an asymmetric rig.
                if (!partnerFrame.TryInverse(out _))
                {
                    singular++;
                    EndRun(false);
                    previousSampleWasUnderTheBar = false;
                    continue;
                }

                M3 shown = M3.Multiply(M3.Multiply(partnerFrame, mirror), drivenInverse);
                float error = (float)M3.Subtract(shown, viewMirror).SpectralNorm();
                if (float.IsNaN(error) || float.IsInfinity(error))
                {
                    singular++;
                    EndRun(false);
                    previousSampleWasUnderTheBar = false;
                    continue;
                }

                errors.Add(error);
                if (error > MissError)
                {
                    missing++;
                    if (runSamples == 0) runOpenStart = !previousSampleWasUnderTheBar;
                    runSamples++;
                    if (error > runWorst) { runWorst = error; runWorstWelded = w; }
                    previousSampleWasUnderTheBar = false;
                }
                else
                {
                    EndRun(true);
                    previousSampleWasUnderTheBar = true;
                }
                // Ties keep the first, so the lowest welded index wins. That used to decide which
                // single vertex the line named; it no longer matters much, because the line names
                // BOTH sides of this pair (finding 3) and the gate is the share, not this one.
                if (error > worst)
                {
                    worst = error;
                    worstWelded = w;
                    worstPartner = partner;
                }
            }
            EndRun(true);

            if (errors.Count == 0)
                return Report.NotMeasured(axis, NotMeasuredReason.NoUsablePairs);

            errors.Sort();
            int percentileIndex = Mathf.Clamp(Mathf.CeilToInt(HighPercentile * errors.Count) - 1, 0, errors.Count - 1);
            float percentile = errors[percentileIndex];

            Vector3 worstWorld = WorldOf(data, weldedSkinFrame, editFrame, worstWelded);
            Vector3 partnerWorld = WorldOf(data, weldedSkinFrame, editFrame, worstPartner);

            var region = bestRun > 0
                ? new Region(bestRun, stride, bestRunWorst, bestRunWelded,
                             WorldOf(data, weldedSkinFrame, editFrame, bestRunWelded), bestRunOpen)
                : Region.None;

            return new Report(true, axis, errors.Count, stride, unmatched, singular, worst, percentile,
                              missing, missing / (float)errors.Count,
                              worstWelded, worstWorld, worstPartner, partnerWorld, region,
                              NotMeasuredReason.None, map.UnmatchedCount);
        }

        static Vector3 WorldOf(EditableMeshData data, Func<int, Matrix4x4> weldedSkinFrame,
                               Matrix4x4 editFrame, int welded)
        {
            if (welded < 0 || welded >= data.WeldedPositions.Length) return Vector3.zero;
            Vector3 bind = data.WeldedPositions[welded];
            Vector3 world = weldedSkinFrame(welded).MultiplyPoint3x4(bind);
            return IsFinite(world) ? world : editFrame.MultiplyPoint3x4(bind);
        }

        /// <summary>
        /// Measure one axis of a live session, taking the skin frames from the renderers.
        /// Returns an unmeasured report when nothing is skinned, when the map is missing, or when
        /// the bone tables do not line up with the mesh.
        ///
        /// THE SIDE LOCK ITEM of the 2.0.23 review. With <c>SideLockX</c> on, every tool drops the X mirror
        /// — <c>DragCache</c>, both grab brushes, the erase and smooth brushes, the fills, the
        /// weight brushes and the vertex renderer all test it — so no mirrored write is made
        /// across the X plane at all. Reporting how faithfully that write would render is noise at
        /// best and a contradiction at worst, since the warning's own advice is about an edit the
        /// editor is not making. The axis is declared not measured, with its own reason, which
        /// keeps the automatic warning silent (it returns on <c>!Measured</c>) and gives the
        /// asked-for line one sentence saying why rather than a number nobody can act on.
        /// </summary>
        public static Report Measure(MeshEditorSession session, SymmetryAxis axis,
                                     int sampleLimit = DefaultSampleLimit)
        {
            if (session == null || session.EditData == null)
                return Report.NotMeasured(axis, NotMeasuredReason.NoSession);

            if (axis == SymmetryAxis.X && session.SideLockX)
                return Report.NotMeasured(axis, NotMeasuredReason.MirrorNotApplied);

            SymmetryMap map = MapFor(session, axis);
            if (map == null || !map.IsBuilt)
                return Report.NotMeasured(axis, NotMeasuredReason.NoSymmetryMap);

            // Both halves of the comparison have to be read at the same moment: the skin frames
            // below come live from the bones, so the edit frame does too. See LiveEditFrame.
            Matrix4x4 editFrame = LiveEditFrame(session.EditSet, session.EditData.LocalToWorld);

            Func<int, Matrix4x4> frames = BuildSkinFrameSource(session, editFrame);
            if (frames == null)
                return Report.NotMeasured(axis, NotMeasuredReason.NoSkinning);

            return Measure(session.EditData, map, editFrame, frames, sampleLimit);
        }

        /// <summary>
        /// The edit frame as it stands RIGHT NOW, re-derived from the live bones instead of read
        /// from <see cref="EditableMeshData.LocalToWorld"/>.
        ///
        /// WHY THIS EXISTS. The skin frames this check compares are read live — every one of them
        /// is <c>bones[i].localToWorldMatrix * bindposes[i]</c>, fetched at the moment of
        /// measuring. The frame they were compared AGAINST was fixed at Gather: the aggregate
        /// <c>Data.LocalToWorld</c> is the edit frame the active renderer had at entry, and
        /// nothing refreshes it in a multi-mesh session. So moving or rotating the avatar in the
        /// Hierarchy mid-session changed one side of the comparison and not the other.
        ///
        /// What that cost: a rigid move of the whole avatar by <c>Q</c> carries every bone, so
        /// every skin frame becomes <c>Q A</c> while the frozen frame stays <c>E</c>, and a
        /// healthy rig then reads <c>|| Q W Q^-1 - W ||</c> instead of zero — 2.00, the maximum,
        /// for the 90-degree turn about Y that the owner's manual check 2 asks for. A rigid move
        /// of the whole avatar is the one change that provably cannot bend a drag (Docs/20,
        /// Part 1), so it is the one change that must read exactly zero here.
        ///
        /// HOW. Owner 0's renderer defines the edit space: <see cref="MeshEditSet.Gather"/> is
        /// called with its frame, so every owner's <c>EditToLocal</c> carries edit space into that
        /// owner's local space relative to it. <c>F_i * EditToLocal_i</c> is therefore the edit
        /// frame as owner i now sees it, and at entry it equals <c>E</c> for every owner by
        /// construction. Owner 0's is the one to take, because it is the space the session was
        /// defined in — and it is exactly what a single-mesh session's Scene view handler already
        /// refreshes <c>EditData.LocalToWorld</c> to on every repaint.
        ///
        /// This is page 19's finding 32 — <c>LocalToEdit</c> computed once and never refreshed —
        /// fixed where the value is READ, which is what makes this answer right whether or not
        /// that finding is ever closed at its source. <see cref="SourceFrame.SessionIsAtBindPose"/>
        /// took the same route for the same reason.
        ///
        /// Cost: one matrix product per measurement, which happens once per symmetry toggle.
        /// </summary>
        /// <param name="fallback">
        /// What to return when there is no owner to read, or when the frame that comes back cannot
        /// be inverted — a bone scaled to zero under the root. An uninvertible edit frame makes
        /// the whole report unmeasurable, so the frozen frame is the better answer there.
        /// </param>
        internal static Matrix4x4 LiveEditFrame(MeshEditSet set, Matrix4x4 fallback)
        {
            if (set == null || set.Owners == null || set.Owners.Count == 0) return fallback;
            MeshEditOwner owner = set.Owners[0];
            if (owner == null || owner.Renderer == null) return fallback;

            Mesh mesh = owner.WorkingMesh != null ? owner.WorkingMesh : owner.SourceMesh;
            if (mesh == null) return fallback;

            Matrix4x4 frame = MeshEditorSession.ComputeMeshToWorldMatrix(owner.Renderer, mesh) * owner.EditToLocal;
            return M3.Linear(frame).TryInverse(out _) ? frame : fallback;
        }

        /// <summary>
        /// The one line the owner reads when a region of the mesh misses its mirror.
        ///
        /// FINDING 2: it used to name bone displacement alone and send the reader to the FBX. Two
        /// of the three things this number is made of are not that — a bone that has only been
        /// MOVED contributes exactly zero, and unmirrored bone WEIGHTS on a posed rig contribute a
        /// great deal — so the line now says what was measured, what it costs the reader's edits,
        /// and sends them to the FBX only where the shape of the evidence supports it.
        ///
        /// FINDING C, and it reopened finding 2. The advice named two causes, a bone off its
        /// mirror placement and the weights in that patch, and BOTH send the reader to the rig as
        /// something to repair. The likeliest cause in daily use is neither: the user posed ONE
        /// limb. An asymmetric pose is an ordinary thing to do and it is not a fault, but it makes
        /// the skinning across the plane genuinely unsymmetric, so this line fires — correctly —
        /// and then told the reader to go and compare a healthy FBX. Worse, the sentence "a posed
        /// rig is fine" is true of a rig posed the SAME on both sides and false of the pose that
        /// just fired. Both branches now name the pose first, because it is the one candidate the
        /// reader can confirm or eliminate in five seconds without leaving the Scene.
        /// </summary>
        public static string Describe(in Report report) => Describe(report, snapshot: true);

        /// <summary>
        /// The same line; without <paramref name="snapshot"/> it leaves out the closing "snapshot,
        /// toggle to measure again", for the asymmetry pill's tooltip, which is measured again
        /// whenever the pose changes (MeshEditorSession.PoseNotMirrored, 2.0.80).
        /// </summary>
        public static string Describe(in Report report, bool snapshot)
        {
            if (!report.Measured)
                return $"[Mesh Editor] Symmetry {report.Axis}: mirror fidelity not measured — {WhyNotMeasured(report.Reason)}";

            Vector3 a = report.WorstWorldPosition;
            Vector3 b = report.WorstPartnerWorldPosition;

            string advice = Advice(report);

            return $"[Mesh Editor] Symmetry {report.Axis}: the skinning across this plane is not mirror-symmetric, "
                 + $"so an edit that is symmetric on the mesh will not look symmetric in the Scene. "
                 + $"{report.MissingShare * 100f:0.#}% of {report.SampledVertices} sampled mirror vertices land more than "
                 + $"{MissError * 100f:0}% of the drag length from where their mirror would put them "
                 + $"({HighPercentile * 100f:0}th percentile {report.HighPercentileError:0.00}x, worst {report.MaxError:0.00}x). "
                 + $"It is a fraction of however far you pull, so it grows with the stroke. "
                 + $"Worst pair: vertex {report.WorstWeldedIndex} at world ({a.x:0.000}, {a.y:0.000}, {a.z:0.000}) "
                 + $"and its mirror {report.WorstPartnerWeldedIndex} at world ({b.x:0.000}, {b.y:0.000}, {b.z:0.000}); "
                 + $"either side may be the faulty one. "
                 + $"Measured: the two sides' bone rotations and scales, and the two vertices' bone weights, together. "
                 + $"Not measured: distance from the bind pose — a rig posed the SAME on both sides reads zero however far from bind, "
                 + $"and a bone that has only been moved cannot contribute. "
                 + $"The mesh and the mirror pairing are sound. {advice}"
                 + (snapshot ? $" Snapshot, taken when symmetry {report.Axis} was switched on; toggle it off and on to measure again." : "");
        }

        /// <summary>
        /// Where the evidence points, and in what order to spend the reader's time. Shared by the
        /// automatic warning and by <see cref="DescribeOnDemand"/>, because a reader who ASKS and
        /// is told the gate is tripped must not get less help than one who was interrupted.
        ///
        /// A fault reaching a large share of the samples is whole bones: no plausible amount of
        /// hand-weighting noise reaches this magnitude across a quarter of a mesh. It is still
        /// most cheaply explained by the avatar being posed unevenly overall, so that comes first,
        /// and the rig comes second.
        ///
        /// A small share is one region. One region is explained equally well by one limb posed
        /// away from its mirror, by one bone off its mirror placement in the rig, or by the
        /// weights in that patch — and only the first can be settled without opening the FBX. The
        /// line names all three, in that order, and does not pretend to know which.
        /// </summary>
        static string Advice(in Report report)
        {
            // The exact words matter: MirrorFidelityTests.TheAdviceFollowsTheEvidence pins them,
            // because the reader has to be told how to re-run the check after changing the pose.
            const string retest = "then toggle symmetry off and on to measure again";
            return report.MissingShare >= 0.25f
                ? "That reaches a large part of the mesh. The cheap explanation is that the avatar is posed unevenly across the plane — put the two sides into the same pose, or return them to bind, and " + retest + ". If it survives that, it fits bones across the plane being turned or scaled away from each other: compare the bones driving those two points against the FBX."
                : "That is confined to one part of the mesh. The commonest cause is the plainest: ONE limb is posed away from its mirror, which is not a fault and is not what you want to measure through — mirror that limb's pose or return it to bind, and " + retest + ". If it survives that, it fits either one bone off its mirror placement or the bone weights in that patch not matching their mirror. Look at the bones driving those two points and at their weights; the FBX comparison is worth making only if a bone is involved.";
        }

        /// <summary>
        /// The line that follows an earlier warning once the same axis measures clean — a rig can
        /// be repaired mid-session, and finding 5 was that the first look latched for good.
        ///
        /// FINDING E: a report that could NOT be measured has <c>MaxError</c> 0 and no samples, so
        /// this sentence used to read "now measures mirror-symmetric (worst 0.00x over 0 sampled
        /// pairs)" — the most reassuring line in the editor, printed over nothing. The caller no
        /// longer reaches this with an unmeasured report; the guard is here as well so that the
        /// string cannot make the claim whoever asks for it.
        /// </summary>
        public static string DescribeRepaired(in Report report)
            => !report.Measured
             ? Describe(report)
             : $"[Mesh Editor] Symmetry {report.Axis}: the skinning across this plane now measures mirror-symmetric "
             + $"(worst {report.MaxError:0.00}x the drag length over {report.SampledVertices} sampled mirror vertices). "
             + $"A symmetric edit will render symmetrically.";

        /// <summary>
        /// The line the user gets when they ASK — Symmetry ▸ Diagnostics ▸ Check Symmetry (Symmetry /
        /// Check Mirror Fidelity, an item of its own until 2.0.84). It always
        /// carries the numbers, whatever they are.
        ///
        /// WHY THIS EXISTS AT ALL, which is FAULT B. The automatic line is a one-shot Console
        /// message on the rising edge of a symmetry toggle, and it says nothing in three ordinary
        /// situations: a first look that measures CLEAN prints neither branch (see
        /// MeshEditorSession.ReportMirrorFidelity), a repeat of the same verdict is suppressed on
        /// purpose by finding 5, and a look that could not measure is silent by finding E. All
        /// three are correct as interruptions and all three are indistinguishable, from the
        /// reader's chair, from a feature that never ran. The owner reported exactly that: "the
        /// newest warning I don't see and I don't see a warning in console either" — while four of
        /// their fifteen run logs that morning carried the warning in full.
        ///
        /// A measurement nobody can request is a measurement nobody can trust. So this line is
        /// unconditional: share, percentile, worst, both world positions, what was skipped, why
        /// the gate did or did not fire, and where the worst RUN of neighbouring bad samples is.
        /// "I asked and it says 0.02" is the answer to "why is there no warning", and it is an
        /// answer the automatic path structurally cannot give.
        ///
        /// When the gate IS tripped this carries <see cref="Advice"/> as well, so that asking
        /// never returns less than being interrupted would have.
        /// </summary>
        public static string DescribeOnDemand(in Report report)
        {
            // The side lock item. Not a failure and not a silence: the user switched the X mirror off
            // at the tool, so there is no mirrored write whose fidelity could matter.
            if (report.Reason == NotMeasuredReason.MirrorNotApplied)
                return $"[Mesh Editor] Symmetry {report.Axis}: asked — not measured, because Side Lock X is on and the "
                     + $"editor is therefore not applying the {report.Axis} mirror at all. Nothing is written across this "
                     + $"plane, so how faithfully it would render is not a number about this session. Turn Side Lock X "
                     + $"off and ask again.";

            if (!report.Measured)
                return $"[Mesh Editor] Symmetry {report.Axis}: asked — mirror fidelity could not be measured. "
                     + $"{WhyNotMeasured(report.Reason)} "
                     + $"This says nothing about whether the mesh or the mirror pairing is sound; it says the "
                     + $"quantity this check reports on does not exist here, which is why nothing was ever printed.";

            Vector3 a = report.WorstWorldPosition;
            Vector3 b = report.WorstPartnerWorldPosition;

            // Why the gate did or did not fire, said with the numbers that decided it, because
            // "there is no warning" is the question this line exists to answer.
            string verdict;
            if (report.IsSignificant)
            {
                verdict = "That is over the bar, so the warning fires: it needs "
                        + $"{MissShare * 100f:0.#}% of the sampled vertices and at least {MinimumMissingSamples} of them. "
                        + Advice(report);
            }
            else if (report.MissingSamples == 0)
            {
                verdict = $"Nothing reached {MissError * 100f:0}% of the drag, so there is no warning to give. "
                        + WhatItWouldHaveTaken(report);
            }
            else if (report.MissingSamples < MinimumMissingSamples)
            {
                verdict = $"The warning does NOT fire: it needs at least {MinimumMissingSamples} sampled vertices "
                        + $"over the bar and this is {report.MissingSamples}. "
                        + WhatItWouldHaveTaken(report);
            }
            else
            {
                verdict = $"The warning does NOT fire: it needs {MissShare * 100f:0.#}% of the sampled vertices "
                        + $"and this is {report.MissingSamples} of {report.SampledVertices}. "
                        + $"That bar is deliberate — a scatter of hand-weighting mistakes reaches it too, and a "
                        + $"warning that fires on healthy work is worse than none. Read the worst region above "
                        + $"instead: a RUN of neighboring vertices is a piece of the mesh, isolated ones are not. "
                        + WhatItWouldHaveTaken(report);
            }

            string region = DescribeRegion(report);

            return $"[Mesh Editor] Symmetry {report.Axis}: asked — "
                 + $"{report.MissingShare * 100f:0.###}% of {report.SampledVertices} sampled mirror vertices "
                 + $"({SampleDensity(report)}) land more than "
                 + $"{MissError * 100f:0}% of the drag length from where their mirror would put them "
                 + $"({HighPercentile * 100f:0}th percentile {report.HighPercentileError:0.00}x, worst {report.MaxError:0.00}x). "
                 + $"Worst pair: vertex {report.WorstWeldedIndex} at world ({a.x:0.000}, {a.y:0.000}, {a.z:0.000}) "
                 + $"and its mirror {report.WorstPartnerWeldedIndex} at world ({b.x:0.000}, {b.y:0.000}, {b.z:0.000}). "
                 + $"{region} "
                 + $"Skipped, out of those samples: {report.UnmatchedSkipped} sampled vertices with no mirror "
                 + $"partner ({SkippedAcrossTheMesh(report)}), "
                 + $"{report.SingularSkipped} sampled vertices whose skin frame carries no vertex. "
                 + $"{verdict} "
                 + $"Measured now, on the pose and the rig that are loaded at this moment.";
        }

        /// <summary>
        /// The unmatched count for the WHOLE mesh beside the sampled one, because the sampled one
        /// is the number a reader will otherwise carry away.
        ///
        /// This is not the sampled figure scaled by the stride — scaling claims the vertices
        /// between samples, which is exactly what the region sentence refuses to do. It is the
        /// map's own count, taken over every welded vertex when the map was built, and at stride
        /// 17 it is about seventeen times the sampled one for that reason and not by arithmetic.
        /// </summary>
        static string SkippedAcrossTheMesh(in Report report)
            => report.Stride <= 1
             ? $"{report.MeshUnmatchedCount} in the whole mesh, which at stride 1 is the same vertices"
             : $"the map counts {report.MeshUnmatchedCount} across the whole mesh, sampled here at one in {report.Stride}";

        /// <summary>
        /// How much of the mesh was looked at. Printed on every asked-for line, because every
        /// other count in it is a count of SAMPLES and a reader cannot convert without this.
        /// </summary>
        static string SampleDensity(in Report report)
            => report.Stride <= 1
             ? "stride 1, so every welded vertex was measured"
             : $"stride {report.Stride}, so one welded vertex in {report.Stride} was measured";

        /// <summary>
        /// THE WORST REGION, IN WELDED VERTICES. THE STRIDE DEFECT: as first shipped this sentence counted
        /// SAMPLES and called them vertices, and the sample stride is 1 on every test fixture and
        /// 17 on the owner's mesh — so the same trim piece read "a run of 40" under test and "a run
        /// of 1" in the field, and a run of 1 was then described as hand-weighting noise.
        ///
        /// <see cref="Region"/> carries the reasoning. Three things are said here that were not:
        /// the extent is quoted in welded vertices and as a RANGE, because the vertices between
        /// two samples were not measured and will not be claimed; a run bounded by a vertex that
        /// could not be measured says it may reach further; and at any stride above 1 the sentence
        /// states the resolution floor instead of pronouncing a one-sample run isolated, which is
        /// a judgement the sampling at that density cannot support.
        /// </summary>
        static string DescribeRegion(in Report report)
        {
            Region run = report.WorstRegion;
            if (run.Samples <= 0)
                return "Worst region: none — no sampled vertex is over the bar.";

            Vector3 p = run.WorldPosition;
            string where = $"worst {run.MaxError:0.00}x at vertex {run.WeldedIndex}, "
                         + $"world ({p.x:0.000}, {p.y:0.000}, {p.z:0.000})";
            string open = run.Open
                ? " One end of that run stops at a vertex that could not be measured rather than at a clean one, "
                + "so the affected stretch may reach past the upper figure."
                : string.Empty;

            // Stride 1: a run of samples IS a run of vertices, the range collapses to one number,
            // and "isolated" is a claim the measurement actually supports.
            if (run.Stride <= 1)
            {
                if (run.Samples == 1)
                    return $"Worst region: none — the {report.MissingSamples} welded vertices over the bar are "
                         + $"isolated, with no two neighbors among them, which reads as hand-weighting noise "
                         + $"rather than a rig fault. Every welded vertex was measured, so that is a fact about "
                         + $"the mesh and not about the sampling. The worst single one is vertex {run.WeldedIndex} "
                         + $"at world ({p.x:0.000}, {p.y:0.000}, {p.z:0.000}).";

                return $"Worst region: {run.Samples} welded vertices in a row are over the bar — every welded vertex "
                     + $"was measured, so the run is exact — {where}. A run that size is one piece of the mesh, "
                     + $"not scattered noise — go and look there, and at the bones driving it.{open}";
            }

            // Above stride 1 the run is a range, and a single sample resolves nothing.
            if (run.Samples == 1)
                return $"Worst region: 1 to {run.MaxVertices} welded vertices over the bar — one sampled vertex at "
                     + $"stride {run.Stride}, {where}. At this sample density a stretch shorter than {run.Stride} "
                     + $"welded vertices reaches at most one sample, and so does a single stray vertex, so the two "
                     + $"CANNOT be told apart here: the run resolves nothing below {run.Stride} vertices on this "
                     + $"mesh. Go and look at that position before deciding which it is.{open}";

            return $"Worst region: {run.MinVertices} to {run.MaxVertices} welded vertices in a row are over the bar, "
                 + $"{where} — {run.Samples} samples at stride {run.Stride}, so the first and last of that stretch "
                 + $"were measured over the bar and the {run.Stride - 1} vertices between each pair were not measured "
                 + $"at all, which is why it is a range and not a count. A run that size is one piece of the mesh, "
                 + $"not scattered noise — go and look there, and at the bones driving it.{open}";
        }

        /// <summary>
        /// What a fault would have to be, ON THIS MESH, to raise the automatic warning — printed
        /// whenever the gate did NOT fire, which is the only time anyone asks.
        ///
        /// THE GATE'S BLIND SPOT, from the 2.0.23 review. The share gate cannot find a small region,
        /// and that limit was recorded in a
        /// doc comment nobody reading the Console will open. On the owner's 69482-vertex Trousers
        /// it takes about 697 welded vertices — 349 a side — and their own fault cleared it easily
        /// only because a half-turn bone drives most of the garment (87.3% of sampled pairs over
        /// the bar). A genuinely localised fault would not. The gate is deliberately NOT lowered;
        /// see <see cref="MissShare"/> for the healthy avatar that measured 0.0932 and the false
        /// positive the share exists to refuse. So the limit is stated instead of hidden, in the
        /// one place a reader meets it, with <see cref="Report.WorstRegion"/> named as the thing
        /// that does find a smaller one.
        /// </summary>
        static string WhatItWouldHaveTaken(in Report report)
        {
            int needed = MissingSamplesNeeded(report.SampledVertices);
            int vertices = VerticesNeededToFire(report.SampledVertices, report.Stride);
            int aSide = (vertices + 1) / 2;   // a fault has two sides; round up so the figure is not optimistic
            string perSide = report.Stride <= 1
                ? $"about {aSide} on each side of the plane, since each pair is sampled from both sides"
                : $"roughly {aSide} on each side of the plane, since the stride lands on both sides in proportion";

            return $"What it would take on this mesh: {needed} sampled vertices over the bar — "
                 + $"max({MinimumMissingSamples}, {MissShare * 100f:0.#}% of {report.SampledVertices}) — which at stride "
                 + $"{report.Stride} is about {vertices} welded vertices, {perSide}. A fault smaller than that is "
                 + $"silent to this gate by arithmetic, not by judgment, and lowering the gate would fire on "
                 + $"healthy hand-painted weights instead. The worst region above is what finds a smaller one.";
        }

        /// <summary>
        /// One sentence per way the measurement can come back empty. Each of these used to be the
        /// same silence — see <see cref="NotMeasuredReason"/>.
        /// </summary>
        static string WhyNotMeasured(NotMeasuredReason reason)
        {
            switch (reason)
            {
                case NotMeasuredReason.NoSession:
                    return "There is no editing session to measure.";
                case NotMeasuredReason.NoMeshData:
                    return "The session has no welded positions to sample.";
                case NotMeasuredReason.NoSymmetryMap:
                    return "There is no built symmetry map for this axis, so there are no mirror pairs to compare.";
                case NotMeasuredReason.EditFrameSingular:
                    return "The edit frame cannot be inverted — a bone at or above the root bone is scaled to zero, "
                         + "which collapses the whole space this check works in. Restore that scale and ask again.";
                case NotMeasuredReason.NoSkinning:
                    return "Nothing in this session is skinned, or a skinned renderer's bones, bindposes and vertex "
                         + "weights do not line up with its mesh, so no skin frame could be built. Mirror fidelity is "
                         + "a statement about SKINNING, so an unskinned mesh has none to measure.";
                case NotMeasuredReason.MirrorNotApplied:
                    return "Side Lock X is on, so the editor is not applying this mirror at all and there is no "
                         + "mirrored write whose fidelity could matter. Turn Side Lock X off to measure it.";
                default:
                    return "No mirror pair could be measured: every sampled vertex was unmatched, on the center "
                         + "plane, or carried a skin frame that holds no vertex.";
            }
        }

        /// <summary>
        /// The pairing for one axis, built if this session does not have it.
        ///
        /// THIS IS ONE OF THE FOUR PLACES A MAP IS CREATED ON PURPOSE, and it is the one that is
        /// a question rather than a state: measuring mirror fidelity compares each vertex's skin
        /// frame with its PARTNER'S, so there is no measurement without a pairing. Asking about
        /// an axis nobody is mirroring with is a legitimate thing to do — <c>Symmetry / Check
        /// Mirror Fidelity</c> with every axis off answers all three, which is how the owner is
        /// meant to interrogate a quiet mesh — and the map that answers is handed back afterwards
        /// by <c>MeshEditorSession.CheckMirrorFidelity</c>, so a session that asked once does not
        /// go on paying to keep three pairings current.
        /// </summary>
        static SymmetryMap MapFor(MeshEditorSession session, SymmetryAxis axis)
            => session.EnsureSymmetryMap(axis);

        static bool IsFinite(Vector3 v)
            => !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z)
            && !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);

        /// <summary>
        /// Build the welded-index to skin-frame lookup for a session. One table per owner, so an
        /// aggregate session measures every mesh against the aggregate edit space, exactly as
        /// <see cref="MeshEditSet.ComputeVertexEditToWorld"/> does.
        /// </summary>
        /// <param name="editFrame">
        /// The live edit frame from <see cref="LiveEditFrame"/>, used for a welded index the
        /// tables cannot place. It has to be the same frame <see cref="Measure"/> is comparing
        /// against, or such a vertex would read an error made of nothing but the two frames
        /// disagreeing.
        /// </param>
        static Func<int, Matrix4x4> BuildSkinFrameSource(MeshEditorSession session, Matrix4x4 editFrame)
        {
            var set = session.EditSet;
            EditableMeshData data = session.EditData;
            if (set == null || set.Owners == null || set.Owners.Count == 0 || data == null)
                return null;

            var skins = new OwnerSkin[set.Owners.Count];
            bool anySkinned = false;
            for (int i = 0; i < set.Owners.Count; i++)
            {
                var owner = set.Owners[i];
                var mesh = owner.WorkingMesh != null ? owner.WorkingMesh : owner.SourceMesh;
                // Finding 6. The neutral has to be THIS OWNER's own edit frame, read the same way
                // SkinnedDisplayProvider.ComputeBoneMatrices reads it, because Frame() multiplies
                // by EditToLocal afterwards exactly as MeshEditSet.ComputeVertexEditToWorld does.
                // Passing the aggregate frame here put EditToLocal into the answer twice, so a
                // prefab with a lost bone read a large error that no edit path reproduces.
                Matrix4x4 ownerFrame = MeshEditorSession.ComputeMeshToWorldMatrix(owner.Renderer, mesh);
                skins[i] = OwnerSkin.Build(owner.Renderer as SkinnedMeshRenderer, mesh,
                                           owner.EditToLocal, ownerFrame);
                if (skins[i].IsSkinned) anySkinned = true;
            }
            if (!anySkinned) return null;

            int[] firstSplit = data.WeldedFirstSplit;
            int[] weldedOwners = data.WeldedOwners;
            int[] splitOffsets = data.OwnerSplitOffsets;
            // MeshEditSet always aggregates, even over one renderer, so there is one path here.
            if (firstSplit == null || weldedOwners == null || splitOffsets == null) return null;

            return welded =>
            {
                if ((uint)welded >= (uint)firstSplit.Length || (uint)welded >= (uint)weldedOwners.Length)
                    return editFrame;
                int ownerId = weldedOwners[welded];
                if ((uint)ownerId >= (uint)skins.Length || (uint)ownerId >= (uint)splitOffsets.Length)
                    return editFrame;
                return skins[ownerId].Frame(firstSplit[welded] - splitOffsets[ownerId]);
            };
        }

        /// <summary>
        /// One renderer's bone matrices and weights, pre-resolved.
        ///
        /// FINDING 8, and the rule it follows. Building the blend column by column gives
        /// [[A, t], [0 0 0, s]] with s = SUM w, because each bone matrix contributes its own
        /// homogeneous 1 through the translation column. The affine map it is supposed to stand
        /// for is [[A, t], [0 0 0, 1]]. So the HOMOGENEOUS ROW is what is wrong, and the
        /// homogeneous row is what gets corrected. Dividing all four columns by s instead — which
        /// is what this used to do — yields [[A/s, t/s], [0 0 0, 1]]: the 3x3 part the pair error
        /// reads becomes A/s, and the translation that places the worst vertex becomes t/s, so
        /// the frame stops agreeing with what the Scene shows.
        ///
        /// The invariant, and it is a test: Frame(v).MultiplyPoint3x4(p) equals the position
        /// linear blend skinning puts vertex v at — SUM_i w_i (M_i p) — whatever the weights sum
        /// to. That is what SkinnedDisplayProvider.ApplySkinning computes and therefore what the
        /// user is looking at.
        ///
        /// A consequence worth stating: a pair whose weight SUMS differ now reads a real error,
        /// because the vertex whose weights sum to 0.5 really is drawn at half the displacement
        /// of its partner. Normalising hid that. Unity normalises bone weights on import, so on a
        /// real avatar the sums are 1 and this changes nothing; where they are not, the number is
        /// telling the truth, and MissError keeps anything under a quarter of the drag quiet.
        /// </summary>
        sealed class OwnerSkin
        {
            Matrix4x4[] _boneToWorld;
            BoneWeight[] _weights;
            Matrix4x4 _editToLocal;
            /// <summary>This owner's own edit frame: the neutral for a bone the renderer has lost.</summary>
            Matrix4x4 _boneNeutral;
            /// <summary>The same neutral carried to edit space, for a vertex with no usable skin at all.</summary>
            Matrix4x4 _neutralEditToWorld;

            public bool IsSkinned => _boneToWorld != null && _weights != null;

            public static OwnerSkin Build(SkinnedMeshRenderer renderer, Mesh mesh,
                                          Matrix4x4 editToLocal, Matrix4x4 ownerFrame)
            {
                var skin = new OwnerSkin
                {
                    _editToLocal = editToLocal,
                    _boneNeutral = ownerFrame,
                    _neutralEditToWorld = ownerFrame * editToLocal,
                };
                if (renderer == null || mesh == null) return skin;

                var bones = renderer.bones;
                var bindposes = mesh.bindposes;
                var weights = mesh.boneWeights;
                if (bones == null || bindposes == null || weights == null) return skin;
                if (bones.Length == 0 || bindposes.Length < bones.Length) return skin;
                if (weights.Length != mesh.vertexCount) return skin;

                var matrices = new Matrix4x4[bones.Length];
                for (int i = 0; i < bones.Length; i++)
                {
                    // A null bone is not neutral: identity would drag those vertices toward the
                    // world origin. Use this owner's own frame, which is what the display
                    // provider substitutes, so the measurement matches the edit path exactly.
                    matrices[i] = bones[i] != null
                        ? bones[i].localToWorldMatrix * bindposes[i]
                        : ownerFrame;
                }

                skin._boneToWorld = matrices;
                skin._weights = weights;
                return skin;
            }

            public Matrix4x4 Frame(int splitIndex)
            {
                if (!IsSkinned || (uint)splitIndex >= (uint)_weights.Length)
                    return _neutralEditToWorld;

                var bw = _weights[splitIndex];
                float total = bw.weight0 + bw.weight1 + bw.weight2 + bw.weight3;
                // No weight at all blends to nothing. Return the zero matrix so Measure's guard
                // counts the vertex out instead of reading a frame that carries no vertex.
                if (total <= 0f) return Matrix4x4.zero;

                Matrix4x4 blended = default;
                for (int col = 0; col < 4; col++)
                {
                    Vector4 c = Column(bw.boneIndex0, col) * bw.weight0;
                    if (bw.weight1 > 0f) c += Column(bw.boneIndex1, col) * bw.weight1;
                    if (bw.weight2 > 0f) c += Column(bw.boneIndex2, col) * bw.weight2;
                    if (bw.weight3 > 0f) c += Column(bw.boneIndex3, col) * bw.weight3;
                    blended.SetColumn(col, c);
                }
                // The homogeneous row, and only the homogeneous row. See the class comment.
                blended.SetRow(3, new Vector4(0f, 0f, 0f, 1f));
                return blended * _editToLocal;
            }

            Vector4 Column(int boneIndex, int col)
                => (uint)boneIndex < (uint)_boneToWorld.Length
                    ? _boneToWorld[boneIndex].GetColumn(col)
                    : _boneNeutral.GetColumn(col);
        }

        /// <summary>
        /// A 3x3 matrix in double precision: the linear part of a skin frame. Doubles because the
        /// error is a difference of two products of inverses, and the half-turn case the owner hit
        /// lands on a repeated eigenvalue where the closed-form eigen solver loses half its digits.
        /// </summary>
        readonly struct M3
        {
            public readonly double M00, M01, M02, M10, M11, M12, M20, M21, M22;

            public M3(double m00, double m01, double m02,
                      double m10, double m11, double m12,
                      double m20, double m21, double m22)
            {
                M00 = m00; M01 = m01; M02 = m02;
                M10 = m10; M11 = m11; M12 = m12;
                M20 = m20; M21 = m21; M22 = m22;
            }

            /// <summary>The 3x3 linear part. The translation is dropped: it cancels in a delta.</summary>
            public static M3 Linear(Matrix4x4 m)
                => new M3(m.m00, m.m01, m.m02,
                          m.m10, m.m11, m.m12,
                          m.m20, m.m21, m.m22);

            /// <summary>diag(1,1,1) with -1 on <paramref name="axis"/>: what SymmetryMap.MirrorDelta does.</summary>
            public static M3 Mirror(int axis)
                => new M3(axis == 0 ? -1 : 1, 0, 0,
                          0, axis == 1 ? -1 : 1, 0,
                          0, 0, axis == 2 ? -1 : 1);

            public static M3 Multiply(in M3 a, in M3 b)
                => new M3(a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20,
                          a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21,
                          a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22,
                          a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20,
                          a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21,
                          a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22,
                          a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20,
                          a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21,
                          a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22);

            public static M3 Subtract(in M3 a, in M3 b)
                => new M3(a.M00 - b.M00, a.M01 - b.M01, a.M02 - b.M02,
                          a.M10 - b.M10, a.M11 - b.M11, a.M12 - b.M12,
                          a.M20 - b.M20, a.M21 - b.M21, a.M22 - b.M22);

            public double Determinant
                => M00 * (M11 * M22 - M12 * M21)
                 - M01 * (M10 * M22 - M12 * M20)
                 + M02 * (M10 * M21 - M11 * M20);

            /// <summary>
            /// Invert, refusing anything close enough to singular that the inverse would be noise.
            /// The test is relative to the matrix's own size, so it means the same on a rig
            /// measured in metres and one measured in centimetres.
            /// </summary>
            public bool TryInverse(out M3 inverse)
            {
                inverse = default;
                double scale = Math.Sqrt(M00 * M00 + M01 * M01 + M02 * M02
                                       + M10 * M10 + M11 * M11 + M12 * M12
                                       + M20 * M20 + M21 * M21 + M22 * M22);
                if (scale <= 1e-20) return false;
                double det = Determinant;
                if (Math.Abs(det) < 1e-9 * scale * scale * scale) return false;

                double invDet = 1.0 / det;
                inverse = new M3(
                    (M11 * M22 - M12 * M21) * invDet,
                    (M02 * M21 - M01 * M22) * invDet,
                    (M01 * M12 - M02 * M11) * invDet,
                    (M12 * M20 - M10 * M22) * invDet,
                    (M00 * M22 - M02 * M20) * invDet,
                    (M02 * M10 - M00 * M12) * invDet,
                    (M10 * M21 - M11 * M20) * invDet,
                    (M01 * M20 - M00 * M21) * invDet,
                    (M00 * M11 - M01 * M10) * invDet);
                return true;
            }

            /// <summary>
            /// The operator (spectral) norm: the largest factor by which this matrix can stretch a
            /// vector, which is exactly "the worst any drag direction can be displaced". It is the
            /// square root of the largest eigenvalue of M^T M, taken in closed form (Smith's
            /// trigonometric solution for a symmetric 3x3).
            /// </summary>
            public double SpectralNorm()
            {
                double s00 = M00 * M00 + M10 * M10 + M20 * M20;
                double s11 = M01 * M01 + M11 * M11 + M21 * M21;
                double s22 = M02 * M02 + M12 * M12 + M22 * M22;
                double s01 = M00 * M01 + M10 * M11 + M20 * M21;
                double s02 = M00 * M02 + M10 * M12 + M20 * M22;
                double s12 = M01 * M02 + M11 * M12 + M21 * M22;

                double p1 = s01 * s01 + s02 * s02 + s12 * s12;
                double q = (s00 + s11 + s22) / 3.0;
                if (p1 <= 0.0)
                    return Math.Sqrt(Math.Max(0.0, Math.Max(s00, Math.Max(s11, s22))));

                double d0 = s00 - q, d1 = s11 - q, d2 = s22 - q;
                double p2 = d0 * d0 + d1 * d1 + d2 * d2 + 2.0 * p1;
                if (p2 <= 0.0) return Math.Sqrt(Math.Max(0.0, q));
                double p = Math.Sqrt(p2 / 6.0);
                if (p <= 0.0) return Math.Sqrt(Math.Max(0.0, q));

                double inv = 1.0 / p;
                double b00 = d0 * inv, b11 = d1 * inv, b22 = d2 * inv;
                double b01 = s01 * inv, b02 = s02 * inv, b12 = s12 * inv;
                double detB = b00 * (b11 * b22 - b12 * b12)
                            - b01 * (b01 * b22 - b12 * b02)
                            + b02 * (b01 * b12 - b11 * b02);

                double r = detB / 2.0;
                if (r < -1.0) r = -1.0; else if (r > 1.0) r = 1.0;
                double phi = Math.Acos(r) / 3.0;
                double largest = q + 2.0 * p * Math.Cos(phi);
                return Math.Sqrt(Math.Max(0.0, largest));
            }
        }
    }
}
