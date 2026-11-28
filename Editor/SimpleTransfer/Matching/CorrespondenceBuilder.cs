using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// Matches every target vertex to the source, in stages (Docs/16-simple-shape-transfer-plan.md):
    /// same order → UV candidates → UV winding → alignment → user decisions → neighbours →
    /// piece vote → optional position fallback → exclusions.
    /// </summary>
    /// <remarks>
    /// One builder serves one pair of meshes. The UV candidates do not depend on the user's
    /// decisions, so they are computed once and reused by every <see cref="Build"/>.
    /// </remarks>
    public sealed class CorrespondenceBuilder
    {
        /// <summary>Share of matching indices from which the vertex order counts as the same.</summary>
        public const float SameOrderThreshold = 0.999f;
        /// <summary>A candidate piece needs this share of the leading piece's votes to be considered.</summary>
        const float PieceVoteShare = 0.3f;
        /// <summary>Weight of normal disagreement against aligned distance in the piece vote.</summary>
        const float NormalWeight = 2f;
        /// <summary>Pieces whose second-best choice costs less than this much more are marked doubtful.</summary>
        const float DoubtfulMargin = 0.15f;
        /// <summary>Inside a piece, a vertex whose second-closest point is this much further away is taken as clear.</summary>
        const float ClearRatio = 3f;
        /// <summary>Two source pieces closer than this share of the mesh size count as neighbouring copies.</summary>
        const float NearbyCopyDistance = 0.03f;
        const int MaxAlignmentPairs = 20000;
        /// <summary>Fewest one-partner vertices to fit the alignment on directly.</summary>
        const int MinUniquePairs = 12;
        /// <summary>From this many of the user's vertex pairs, they set the alignment themselves.</summary>
        public const int MinManualPairs = 3;

        public readonly MatchMesh Source;
        public readonly MatchMesh Target;

        /// <summary>Receives one line per piece that needs a look. For benchmarks; null normally.</summary>
        internal static Action<string> Trace;

        float _candidateRadius = -1f;
        int[][] _candidates;     // per target vertex: source vertices within the radius (winding-filtered when any passes)
        int[][] _options;        // per target vertex: one source vertex per source point at the closest UV
        bool[] _uniqueUv;        // only one source point at the closest UV, even without the winding filter
        float _uvPartnerShare;
        float _sameOrderShare = float.NaN;
        BVHTree _sourceBvh;
        int[] _pointMatch;       // per target point: the source point its decided vertices use, or -1

        public CorrespondenceBuilder(MatchMesh source, MatchMesh target)
        {
            Source = source ?? throw new ArgumentNullException(nameof(source));
            Target = target ?? throw new ArgumentNullException(nameof(target));
        }

        public bool CanUseUvs => Source.HasUvs && Target.HasUvs;

        public Correspondence Build(MatchSettings settings, MatchDecisions decisions)
        {
            settings = settings ?? new MatchSettings();
            decisions = decisions ?? new MatchDecisions();
            var clock = Stopwatch.StartNew();
            var c = new Correspondence(Target.VertexCount, Target.PieceCount);
            c.SameOrderShare = SameOrderShare();
            if (CanUseUvs) EnsureCandidates(Mathf.Max(settings.UvRadius, 1e-6f));
            c.UvPartnerShare = CanUseUvs ? _uvPartnerShare : 0f;

            MatchMethod method = settings.Method;
            if (method == MatchMethod.Auto)
                method = c.SameOrderShare >= SameOrderThreshold ? MatchMethod.VertexOrder
                    : CanUseUvs ? MatchMethod.Uv : MatchMethod.Position;
            if (method == MatchMethod.Uv && !CanUseUvs) method = MatchMethod.Position;
            c.MethodUsed = method;

            switch (method)
            {
                case MatchMethod.VertexOrder: BuildSameOrder(c); break;
                case MatchMethod.Uv: BuildUv(c, settings, decisions); break;
                default: BuildPosition(c, settings, decisions); break;
            }

            foreach (int piece in decisions.ExcludedPieces)
            {
                if (piece < 0 || piece >= Target.PieceCount) continue;
                foreach (int t in Target.PieceVertices[piece]) c.Clear(t, MatchKind.Excluded);
                c.PieceDoubts[piece] = PieceDoubt.None;
            }
            PlanFills(c, settings);
            FillPieceChoices(c);
            MeasureDistances(c);
            c.BuildMilliseconds = clock.ElapsedMilliseconds;
            return c;
        }

        // ── Stage 1: vertex order ──

        /// <summary>
        /// Share of indices that agree: same UV and winding when both meshes have UVs,
        /// otherwise the same triangles. -1 when the counts differ.
        /// </summary>
        public float SameOrderShare()
        {
            if (!float.IsNaN(_sameOrderShare)) return _sameOrderShare;
            int n = Source.VertexCount;
            if (n == 0 || n != Target.VertexCount) return _sameOrderShare = -1f;
            int same = 0;
            if (CanUseUvs)
            {
                for (int i = 0; i < n; i++)
                    if ((Source.Uvs[i] - Target.Uvs[i]).sqrMagnitude < 1e-10f && Source.Winding[i] == Target.Winding[i]) same++;
                return _sameOrderShare = same / (float)n;
            }
            if (Source.Triangles.Length != Target.Triangles.Length || Source.Triangles.Length == 0)
                return _sameOrderShare = 0f;
            for (int i = 0; i < Source.Triangles.Length; i++)
                if (Source.Triangles[i] == Target.Triangles[i]) same++;
            return _sameOrderShare = same / (float)Source.Triangles.Length;
        }

        void BuildSameOrder(Correspondence c)
        {
            int n = Target.VertexCount;
            if (n != Source.VertexCount) return; // everything stays unmatched; the check says why
            var from = new List<Vector3>();
            var to = new List<Vector3>();
            int stride = Mathf.Max(1, n / MaxAlignmentPairs);
            for (int t = 0; t < n; t++)
            {
                c.SetVertex(t, t, MatchKind.SameOrder);
                if (t % stride == 0) { from.Add(Target.PositionsSplit[t]); to.Add(Source.PositionsSplit[t]); }
            }
            SetAlignment(c, SimilarityFit.FitTrimmed(from, to), AlignmentSource.SameOrder, from, to);
        }

        // ── Stages 2–3: UV candidates and winding ──

        float TieBand => Mathf.Max(2e-5f, _candidateRadius * 0.02f);

        void EnsureCandidates(float radius)
        {
            if (_candidates != null && Mathf.Approximately(radius, _candidateRadius)) return;
            _candidateRadius = radius;
            int n = Target.VertexCount;
            _candidates = new int[n][];
            _options = new int[n][];
            _uniqueUv = new bool[n];
            var index = new UvCandidateIndex(Source.Uvs, radius);
            int withPartner = 0;
            var found = new List<int>();
            var kept = new List<int>();
            var points = new Dictionary<int, int>();
            float band = TieBand;
            for (int t = 0; t < n; t++)
            {
                index.Query(Target.Uvs[t], radius, found);
                if (found.Count == 0) { _candidates[t] = Array.Empty<int>(); _options[t] = Array.Empty<int>(); continue; }
                withPartner++;
                Vector2 uv = Target.Uvs[t];

                float bestAll = float.MaxValue;
                foreach (int s in found) bestAll = Mathf.Min(bestAll, (Source.Uvs[s] - uv).magnitude);
                int firstPoint = -1;
                bool unique = true;
                foreach (int s in found)
                {
                    if ((Source.Uvs[s] - uv).magnitude > bestAll + band) continue;
                    int p = Source.PointOf[s];
                    if (firstPoint < 0) firstPoint = p; else if (p != firstPoint) { unique = false; break; }
                }
                _uniqueUv[t] = unique;

                kept.Clear();
                foreach (int s in found) if (WindingAgrees(t, s)) kept.Add(s);
                if (kept.Count == 0) kept.AddRange(found);
                _candidates[t] = kept.ToArray();

                float best = float.MaxValue;
                foreach (int s in kept) best = Mathf.Min(best, (Source.Uvs[s] - uv).magnitude);
                points.Clear();
                foreach (int s in kept)
                {
                    float d = (Source.Uvs[s] - uv).magnitude;
                    if (d > best + band) continue;
                    int p = Source.PointOf[s];
                    if (!points.TryGetValue(p, out int held) || d < (Source.Uvs[held] - uv).magnitude) points[p] = s;
                }
                var options = new int[points.Count];
                points.Values.CopyTo(options, 0);
                Array.Sort(options);
                _options[t] = options;
            }
            _uvPartnerShare = n > 0 ? withPartner / (float)n : 0f;
        }

        bool WindingAgrees(int t, int s)
        {
            sbyte a = Target.Winding[t], b = Source.Winding[s];
            return a == 0 || b == 0 || a == b;
        }

        /// <summary>Closest UV among the candidates that pass the filter; ties go to the closest aligned position.</summary>
        int BestCandidate(int t, Vector3 alignedTarget, Func<int, bool> filter)
        {
            var list = _candidates[t];
            Vector2 uv = Target.Uvs[t];
            float best = float.MaxValue;
            foreach (int s in list) if (filter(s)) best = Mathf.Min(best, (Source.Uvs[s] - uv).magnitude);
            if (best == float.MaxValue) return -1;
            int pick = -1;
            float pickDistance = float.MaxValue;
            float band = TieBand;
            foreach (int s in list)
            {
                if (!filter(s) || (Source.Uvs[s] - uv).magnitude > best + band) continue;
                float d = (Source.PositionsSplit[s] - alignedTarget).sqrMagnitude;
                if (d < pickDistance) { pickDistance = d; pick = s; }
            }
            return pick;
        }

        // ── Stage 4: alignment ──

        void SetAlignment(Correspondence c, SimilarityTransform fit, AlignmentSource source, List<Vector3> from, List<Vector3> to)
        {
            c.Alignment = fit;
            c.AlignmentSource = source;
            c.AlignmentPairCount = from.Count;
            if (from.Count == 0) { c.AlignmentResidual = 0f; return; }
            var residuals = new float[from.Count];
            for (int i = 0; i < from.Count; i++) residuals[i] = (fit.Apply(from[i]) - to[i]).magnitude;
            Array.Sort(residuals);
            c.AlignmentResidual = residuals[residuals.Length / 2] / Source.Size;
        }

        SimilarityTransform BoundingBoxStart(Quaternion rotation)
        {
            float scale = Target.Size > 0f ? Source.Size / Target.Size : 1f;
            return new SimilarityTransform
            {
                Rotation = rotation, Scale = scale, Offset = Source.Centre - rotation * (Target.Centre * scale)
            };
        }

        /// <summary>
        /// Without trustworthy pairs: overlay the bounding boxes in each of the 24 right-angle
        /// orientations, pair every sampled vertex with its closest UV option, and keep the
        /// orientation whose pairs lie closest together.
        /// </summary>
        SimilarityTransform BestBoundingBoxStart(List<int> sample)
        {
            var best = BoundingBoxStart(Quaternion.identity);
            if (sample.Count == 0) return best;
            float bestScore = float.MaxValue;
            var distances = new float[sample.Count];
            foreach (var rotation in SimilarityTransform.RightAngles)
            {
                var start = BoundingBoxStart(rotation);
                for (int i = 0; i < sample.Count; i++)
                {
                    int t = sample[i];
                    Vector3 p = start.Apply(Target.PositionsSplit[t]);
                    float d = float.MaxValue;
                    foreach (int s in _options[t]) d = Mathf.Min(d, (Source.PositionsSplit[s] - p).sqrMagnitude);
                    distances[i] = d;
                }
                Array.Sort(distances);
                float score = distances[distances.Length / 2];
                if (score < bestScore) { bestScore = score; best = start; }
            }
            return best;
        }

        List<MatchPointPair> ValidPairs(MatchDecisions decisions)
        {
            var list = new List<MatchPointPair>();
            foreach (var pair in decisions.PointPairs)
                if (pair.TargetVertex >= 0 && pair.TargetVertex < Target.VertexCount
                    && pair.SourceVertex >= 0 && pair.SourceVertex < Source.VertexCount)
                    list.Add(pair);
            return list;
        }

        void AlignForUv(Correspondence c, List<MatchPointPair> manual)
        {
            var from = new List<Vector3>();
            var to = new List<Vector3>();
            if (manual.Count >= MinManualPairs)
            {
                foreach (var p in manual) { from.Add(Target.PositionsSplit[p.TargetVertex]); to.Add(Source.PositionsSplit[p.SourceVertex]); }
                SetAlignment(c, SimilarityFit.Fit(from, to), AlignmentSource.PointPairs, from, to);
                return;
            }

            int n = Target.VertexCount;
            int unique = CountUnique();
            int stride = Mathf.Max(1, unique / MaxAlignmentPairs);
            AlignmentSource source;
            if (unique >= MinUniquePairs)
            {
                int k = 0;
                for (int t = 0; t < n; t++)
                {
                    if (_options[t].Length != 1) continue;
                    if (k++ % stride != 0) continue;
                    from.Add(Target.PositionsSplit[t]);
                    to.Add(Source.PositionsSplit[_options[t][0]]);
                }
                source = AlignmentSource.UniqueUv;
            }
            else
            {
                int total = 0;
                for (int t = 0; t < n; t++) if (_options[t].Length > 0) total++;
                var sample = new List<int>();
                int sampleStep = Mathf.Max(1, total / 2000);
                int m = 0;
                for (int t = 0; t < n; t++)
                    if (_options[t].Length > 0 && m++ % sampleStep == 0) sample.Add(t);
                var start = BestBoundingBoxStart(sample);
                int step = Mathf.Max(1, total / MaxAlignmentPairs);
                int k = 0;
                for (int t = 0; t < n; t++)
                {
                    var options = _options[t];
                    if (options.Length == 0 || k++ % step != 0) continue;
                    Vector3 p = start.Apply(Target.PositionsSplit[t]);
                    int best = options[0];
                    float bestD = float.MaxValue;
                    foreach (int s in options)
                    {
                        float d = (Source.PositionsSplit[s] - p).sqrMagnitude;
                        if (d < bestD) { bestD = d; best = s; }
                    }
                    from.Add(Target.PositionsSplit[t]);
                    to.Add(Source.PositionsSplit[best]);
                }
                source = AlignmentSource.BoundingBox;
                if (from.Count < 3)
                {
                    SetAlignment(c, start, from.Count == 0 ? AlignmentSource.None : source, from, to);
                    return;
                }
            }
            // One or two user pairs still count, strongly.
            int weight = Mathf.Max(1, from.Count / 50);
            foreach (var p in manual)
                for (int w = 0; w < weight; w++) { from.Add(Target.PositionsSplit[p.TargetVertex]); to.Add(Source.PositionsSplit[p.SourceVertex]); }
            SetAlignment(c, SimilarityFit.FitTrimmed(from, to), source, from, to);
        }

        // ── Stages 5–7: decisions, neighbours, pieces ──

        void BuildUv(Correspondence c, MatchSettings settings, MatchDecisions decisions)
        {
            int n = Target.VertexCount;
            var manual = ValidPairs(decisions);
            AlignForUv(c, manual);
            var aligned = new Vector3[n];
            var alignedNormal = new Vector3[n];
            for (int t = 0; t < n; t++)
            {
                aligned[t] = c.Alignment.Apply(Target.PositionsSplit[t]);
                alignedNormal[t] = c.Alignment.Rotate(Target.NormalsSplit[t]);
            }
            var decided = new bool[n];
            _pointMatch = new int[Target.PointCount];
            for (int i = 0; i < _pointMatch.Length; i++) _pointMatch[i] = -1;

            // User point pairs: every split vertex of the target point takes the source point.
            foreach (var pair in manual)
            {
                var sourceVertices = Source.PointVertices[Source.PointOf[pair.SourceVertex]];
                foreach (int t in Target.PointVertices[Target.PointOf[pair.TargetVertex]])
                {
                    int pick = pair.SourceVertex;
                    float bestUv = float.MaxValue;
                    foreach (int s in sourceVertices)
                    {
                        float d = (Source.Uvs[s] - Target.Uvs[t]).sqrMagnitude;
                        if (d < bestUv) { bestUv = d; pick = s; }
                    }
                    Decide(c, decided, t, pick, MatchKind.Manual);
                }
            }

            // User piece assignments.
            foreach (var assignment in decisions.PieceAssignments)
            {
                int tp = assignment.Key, sp = assignment.Value;
                if (tp < 0 || tp >= Target.PieceCount || sp < 0 || sp >= Source.PieceCount) continue;
                c.PieceChoice[tp] = sp;
                foreach (int t in Target.PieceVertices[tp])
                {
                    if (decided[t]) continue;
                    int pick = BestCandidate(t, aligned[t], s => Source.PieceOf[s] == sp);
                    if (pick < 0) pick = NearestInPiece(sp, aligned[t]);
                    if (pick < 0) continue;
                    Decide(c, decided, t, pick, MatchKind.Manual);
                }
            }

            // One possible source point.
            for (int t = 0; t < n; t++)
            {
                if (decided[t] || _options[t].Length != 1) continue;
                Decide(c, decided, t, _options[t][0], _uniqueUv[t] ? MatchKind.UniqueUv : MatchKind.Winding);
            }

            var open = new List<int>();
            for (int t = 0; t < n; t++) if (!decided[t] && _options[t].Length > 1) open.Add(t);
            Grow(c, decided, open, t => _options[t], MatchKind.Neighbours);
            VotePieces(c, decisions, decided, aligned, alignedNormal);

            MatchInsideUvTriangles(c, decided, aligned);

            if (settings.PositionFallback)
            {
                var unmatched = new List<int>();
                for (int t = 0; t < n; t++) if (!decided[t] && !c.IsMatched(t)) unmatched.Add(t);
                MatchToSurface(c, unmatched, aligned, settings.MaxPositionDistance * Source.Size);
            }
        }

        readonly Dictionary<int, PointGrid> _pieceGrids = new Dictionary<int, PointGrid>();

        UvTriangleIndex _uvTriangles;

        /// <summary>
        /// Vertices with no source vertex at their UV that still lie inside a source UV triangle
        /// (an added edge or face point, a UV moved a little) blend that triangle's corners. With
        /// stacked UVs, the triangle must turn the same way, and the piece's chosen source piece
        /// or else the closest aligned position decides.
        /// </summary>
        void MatchInsideUvTriangles(Correspondence c, bool[] decided, Vector3[] aligned)
        {
            var hits = new List<(int triangle, Vector3 weights)>();
            for (int t = 0; t < Target.VertexCount; t++)
            {
                if (decided[t] || c.IsMatched(t) || _candidates[t].Length > 0) continue;
                _uvTriangles ??= new UvTriangleIndex(Source);
                _uvTriangles.Query(Target.Uvs[t], _candidateRadius, hits);
                if (hits.Count == 0) continue;
                int choice = c.PieceChoice[Target.PieceOf[t]];
                sbyte winding = Target.Winding[t];
                int best = -1;
                Vector3 bestWeights = default;
                float bestScore = float.MaxValue;
                foreach (var (triangle, weights) in hits)
                {
                    int ta = Source.Triangles[triangle * 3], tb = Source.Triangles[triangle * 3 + 1], tc = Source.Triangles[triangle * 3 + 2];
                    sbyte turn = MatchMesh.UvTurn(Source.Uvs[ta], Source.Uvs[tb], Source.Uvs[tc]);
                    if (winding != 0 && turn != 0 && turn != winding) continue;
                    Vector3 point = Source.PositionsSplit[ta] * weights.x + Source.PositionsSplit[tb] * weights.y + Source.PositionsSplit[tc] * weights.z;
                    float score = (point - aligned[t]).sqrMagnitude;
                    if (choice >= 0 && Source.TrianglePiece[triangle] != choice) score += Source.Size * Source.Size;
                    if (score < bestScore) { bestScore = score; best = triangle; bestWeights = weights; }
                }
                if (best < 0) continue;
                c.SetSurface(t, best, bestWeights, MatchKind.UvInside);
                decided[t] = true;
            }
        }

        /// <summary>
        /// The last steps of the chain, in order: what the matcher left takes a value from its
        /// matched mesh neighbours, then what that could not reach (a piece joined to nothing
        /// matched) takes one from the matched vertices nearest it in space. Both read matched
        /// vertices only, so turning one off never changes what the other produces. Excluded
        /// vertices are never filled and never pass a value on.
        /// </summary>
        void PlanFills(Correspondence c, MatchSettings settings)
        {
            int n = Target.VertexCount;
            var known = new bool[n];
            var blocked = new bool[n];
            bool any = false;
            for (int t = 0; t < n; t++)
            {
                known[t] = c.IsMatched(t);
                blocked[t] = c.Kind[t] == MatchKind.Excluded;
                if (!known[t] && !blocked[t]) any = true;
            }
            if (!any) return;

            if (settings.FillFromNeighbours)
            {
                var fill = new NeighbourFill(Target, known, blocked);
                bool used = false;
                for (int t = 0; t < n; t++)
                {
                    if (c.Kind[t] != MatchKind.Unmatched || !fill.Fills(t)) continue;
                    c.Kind[t] = MatchKind.Filled;
                    used = true;
                }
                if (used) c.Fill = fill;
            }

            if (!settings.FillFromNearby) return;
            var open = new bool[n];
            bool anyOpen = false;
            for (int t = 0; t < n; t++)
            {
                open[t] = c.Kind[t] == MatchKind.Unmatched && !blocked[t];
                if (open[t]) anyOpen = true;
            }
            if (!anyOpen) return;
            var nearby = new NearbyFill(Target, known, open, Mathf.Max(settings.NearbyReach, 0f) * Target.Size);
            bool tookAny = false;
            for (int t = 0; t < n; t++)
            {
                if (!open[t] || !nearby.Fills(t)) continue;
                c.Kind[t] = MatchKind.FilledNearby;
                tookAny = true;
            }
            if (tookAny) c.Nearby = nearby;
        }

        int NearestInPiece(int sourcePiece, Vector3 alignedTarget)
        {
            if (!_pieceGrids.TryGetValue(sourcePiece, out var grid))
                _pieceGrids[sourcePiece] = grid = new PointGrid(Source.PositionsSplit, Source.PieceVertices[sourcePiece]);
            return grid.Nearest(alignedTarget);
        }

        void Decide(Correspondence c, bool[] decided, int t, int s, MatchKind kind)
        {
            c.SetVertex(t, s, kind);
            decided[t] = true;
            int point = Target.PointOf[t];
            if (_pointMatch[point] < 0) _pointMatch[point] = Source.PointOf[s];
        }

        /// <summary>
        /// Open vertices take the option whose source neighbours are their neighbours' matches,
        /// round after round, until nothing changes. Topology survives any refit, so this needs no
        /// positions. Decided vertices are removed from <paramref name="open"/>.
        /// </summary>
        void Grow(Correspondence c, bool[] decided, List<int> open, Func<int, int[]> optionsOf, MatchKind kind)
        {
            var score = new int[8];
            bool changed = true;
            int rounds = 0;
            while (changed && open.Count > 0 && rounds++ < 500)
            {
                changed = false;
                for (int i = open.Count - 1; i >= 0; i--)
                {
                    int t = open[i];
                    var options = optionsOf(t);
                    if (options.Length < 2) continue;
                    if (score.Length < options.Length) score = new int[options.Length];
                    Array.Clear(score, 0, options.Length);
                    foreach (int neighbour in Target.PointNeighbours[Target.PointOf[t]])
                    {
                        int m = _pointMatch[neighbour];
                        if (m < 0) continue;
                        for (int k = 0; k < options.Length; k++)
                            if (Array.IndexOf(Source.PointNeighbours[Source.PointOf[options[k]]], m) >= 0) score[k]++;
                    }
                    int best = -1, bestScore = 0, second = 0;
                    for (int k = 0; k < options.Length; k++)
                    {
                        if (score[k] > bestScore) { second = bestScore; bestScore = score[k]; best = k; }
                        else if (score[k] > second) second = score[k];
                    }
                    if (best < 0 || second == bestScore) continue;
                    Decide(c, decided, t, options[best], kind);
                    open.RemoveAt(i);
                    changed = true;
                }
            }
        }

        sealed class PieceVote
        {
            public int Votes;
            public readonly List<float> Distances = new List<float>();
            public double NormalSum;
        }

        /// <summary>
        /// Each target piece with open vertices picks one source piece: the one whose points lie
        /// closest after alignment and whose normals agree. Its open vertices match inside it.
        /// </summary>
        sealed class Ballot
        {
            public int Piece;
            /// <summary>Candidate source pieces, cheapest first.</summary>
            public readonly List<(int source, float cost)> Ranked = new List<(int, float)>();
            public int Choice = -1;
            public bool Shared;
        }

        void VotePieces(Correspondence c, MatchDecisions decisions, bool[] decided, Vector3[] aligned, Vector3[] alignedNormal)
        {
            float scaleRef = Mathf.Max(c.AlignmentResidual, 1e-3f) * Source.Size;
            var ballots = new List<Ballot>();
            var votes = new Dictionary<int, PieceVote>();
            var seen = new HashSet<int>();
            for (int tp = 0; tp < Target.PieceCount; tp++)
            {
                if (decisions.PieceAssignments.ContainsKey(tp) || decisions.IsExcluded(tp)) continue;
                var vertices = Target.PieceVertices[tp];
                bool anyOpen = false;
                foreach (int t in vertices) if (!decided[t] && _candidates[t].Length > 0) { anyOpen = true; break; }
                if (!anyOpen) continue;

                votes.Clear();
                foreach (int t in vertices)
                {
                    if (decided[t])
                    {
                        int s = c.SourceVertex[t];
                        if (s >= 0) AddVote(votes, Source.PieceOf[s], s, t, aligned, alignedNormal);
                        continue;
                    }
                    seen.Clear();
                    foreach (int s in _candidates[t])
                    {
                        int sp = Source.PieceOf[s];
                        if (!seen.Add(sp)) continue;
                        int best = BestCandidate(t, aligned[t], x => Source.PieceOf[x] == sp);
                        if (best >= 0) AddVote(votes, sp, best, t, aligned, alignedNormal);
                    }
                }
                if (votes.Count == 0) continue;

                int maxVotes = 0;
                foreach (var v in votes.Values) maxVotes = Math.Max(maxVotes, v.Votes);
                var ballot = new Ballot { Piece = tp };
                foreach (var kv in votes)
                {
                    if (kv.Value.Votes < PieceVoteShare * maxVotes) continue;
                    var d = kv.Value.Distances;
                    d.Sort();
                    float cost = d[d.Count / 2] / scaleRef + NormalWeight * (1f - (float)(kv.Value.NormalSum / kv.Value.Votes));
                    ballot.Ranked.Add((kv.Key, cost));
                }
                ballot.Ranked.Sort((a, b) => a.cost.CompareTo(b.cost));
                ballots.Add(ballot);
            }

            // Hand out source pieces one to one. A piece with a single candidate keeps it. Pieces
            // that compete for the same sources form groups, and each group gets the assignment
            // with the lowest total cost, so repeated copies (pleats, loops, a pair of shoes) each
            // find their own copy.
            var owner = new Dictionary<int, int>();
            foreach (var b in ballots)
                if (b.Ranked.Count == 1) { b.Choice = b.Ranked[0].source; owner[b.Choice] = b.Piece; }
            AssignGroups(ballots, owner);
            foreach (var b in ballots)
                if (b.Choice < 0) { b.Choice = b.Ranked[0].source; b.Shared = true; }

            foreach (var b in ballots)
            {
                int tp = b.Piece;
                float chosenCost = b.Ranked.Find(r => r.source == b.Choice).cost;
                // The best alternative nobody else took. Only a far-away one makes the choice risky:
                // a neighbouring copy moves almost the same way.
                int runner = -1;
                float runnerCost = float.MaxValue;
                foreach (var (source, cost) in b.Ranked)
                {
                    if (source == b.Choice) continue;
                    if (owner.TryGetValue(source, out int taker) && taker != tp) continue;
                    runner = source; runnerCost = cost;
                    break;
                }
                bool close = runner >= 0
                    && runnerCost - chosenCost < DoubtfulMargin * Mathf.Max(chosenCost, 1f)
                    && (Source.PieceCentres[runner] - Source.PieceCentres[b.Choice]).magnitude > NearbyCopyDistance * Source.Size;
                c.PieceChoice[tp] = b.Choice;
                var doubt = SettleInsidePiece(c, decided, Target.PieceVertices[tp], b.Choice, aligned, scaleRef, close || b.Shared, out string detail);
                if (close) doubt |= PieceDoubt.CloseChoice;
                if (b.Shared) doubt |= PieceDoubt.SharedSource;
                c.PieceDoubts[tp] = doubt;
                if (Trace != null && doubt != PieceDoubt.None)
                    Trace($"piece {tp} -> {b.Choice}: {doubt}; candidates {b.Ranked.Count}, cost {chosenCost:0.###}, runner {runner} {runnerCost:0.###}; {detail}");
            }
        }

        const double NotACandidate = 1e6;

        /// <summary>
        /// Splits the contested ballots into groups that share candidate sources and solves each
        /// group with <see cref="OptimalAssignment"/>. Sources already owned by a single-candidate
        /// piece are left out. Pieces that get nothing keep Choice = -1.
        /// </summary>
        static void AssignGroups(List<Ballot> ballots, Dictionary<int, int> owner)
        {
            var contested = new List<Ballot>();
            foreach (var b in ballots) if (b.Ranked.Count > 1) contested.Add(b);
            if (contested.Count == 0) return;

            // Union ballots through the sources they can take.
            var parent = new int[contested.Count];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
            var firstBallot = new Dictionary<int, int>();
            for (int i = 0; i < contested.Count; i++)
                foreach (var (source, _) in contested[i].Ranked)
                {
                    if (owner.ContainsKey(source)) continue;
                    if (firstBallot.TryGetValue(source, out int other))
                    {
                        int a = Find(i), b = Find(other);
                        if (a != b) parent[a] = b;
                    }
                    else firstBallot[source] = i;
                }

            var groups = new Dictionary<int, List<Ballot>>();
            for (int i = 0; i < contested.Count; i++)
            {
                int root = Find(i);
                if (!groups.TryGetValue(root, out var list)) groups[root] = list = new List<Ballot>();
                list.Add(contested[i]);
            }

            foreach (var group in groups.Values)
            {
                var columns = new Dictionary<int, int>();
                var sources = new List<int>();
                foreach (var b in group)
                    foreach (var (source, _) in b.Ranked)
                        if (!owner.ContainsKey(source) && !columns.ContainsKey(source))
                        {
                            columns[source] = sources.Count;
                            sources.Add(source);
                        }
                if (sources.Count == 0) continue;
                var cost = new double[group.Count, sources.Count];
                for (int r = 0; r < group.Count; r++)
                {
                    for (int col = 0; col < sources.Count; col++) cost[r, col] = NotACandidate;
                    foreach (var (source, value) in group[r].Ranked)
                        if (columns.TryGetValue(source, out int col)) cost[r, col] = value;
                }
                int[] pick = OptimalAssignment.Solve(cost);
                for (int r = 0; r < group.Count; r++)
                {
                    if (pick[r] < 0 || cost[r, pick[r]] >= NotACandidate) continue;
                    group[r].Choice = sources[pick[r]];
                    owner[group[r].Choice] = group[r].Piece;
                }
            }
        }

        /// <summary>
        /// Matches a piece's open vertices inside the source piece it chose: clear cases first,
        /// then neighbours, then the closest aligned point. Returns what makes the piece doubtful.
        /// </summary>
        PieceDoubt SettleInsidePiece(Correspondence c, bool[] decided, int[] vertices, int choice,
            Vector3[] aligned, float scaleRef, bool closeChoice, out string detail)
        {
            var doubt = PieceDoubt.None;
            var inside = new Dictionary<int, int[]>();
            var open = new List<int>();
            var points = new Dictionary<int, int>();
            float band = TieBand;
            foreach (int t in vertices)
            {
                if (decided[t] || _candidates[t].Length == 0) continue;
                Vector2 uv = Target.Uvs[t];
                float best = float.MaxValue;
                foreach (int s in _candidates[t])
                    if (Source.PieceOf[s] == choice) best = Mathf.Min(best, (Source.Uvs[s] - uv).magnitude);
                if (best == float.MaxValue)
                {
                    // No candidate in the chosen piece: take the best overall and say so.
                    int fallback = BestCandidate(t, aligned[t], _ => true);
                    if (fallback < 0) continue;
                    Decide(c, decided, t, fallback, MatchKind.PieceVote);
                    c.Doubtful[t] = true;
                    doubt |= PieceDoubt.OutsideChoice;
                    continue;
                }
                points.Clear();
                foreach (int s in _candidates[t])
                {
                    if (Source.PieceOf[s] != choice) continue;
                    float d = (Source.Uvs[s] - uv).magnitude;
                    if (d > best + band) continue;
                    int p = Source.PointOf[s];
                    if (!points.TryGetValue(p, out int held) || d < (Source.Uvs[held] - uv).magnitude) points[p] = s;
                }
                var options = new int[points.Count];
                points.Values.CopyTo(options, 0);
                Array.Sort(options);
                if (options.Length == 1)
                {
                    Decide(c, decided, t, options[0], MatchKind.PieceVote);
                    c.Doubtful[t] = closeChoice;
                    continue;
                }
                inside[t] = options;
                open.Add(t);
            }

            // Clear cases: the closest point is much closer than the next one.
            for (int i = open.Count - 1; i >= 0; i--)
            {
                int t = open[i];
                Nearest(inside[t], aligned[t], out int pick, out float d1, out float d2);
                if (d2 < ClearRatio * d1 || d2 - d1 < 0.25f * scaleRef) continue;
                Decide(c, decided, t, pick, MatchKind.PieceVote);
                c.Doubtful[t] = closeChoice;
                open.RemoveAt(i);
            }

            int openBefore = open.Count;
            Grow(c, decided, open, t => inside[t], MatchKind.Neighbours);

            var ratios = Trace != null ? new List<float>() : null;
            foreach (int t in open)
            {
                Nearest(inside[t], aligned[t], out int pick, out float d1, out float d2);
                Decide(c, decided, t, pick, MatchKind.PieceVote);
                c.Doubtful[t] = true;
                doubt |= PieceDoubt.PositionTies;
                ratios?.Add(d1 > 0f ? d2 / d1 : 99f);
            }
            detail = "";
            if (ratios != null)
            {
                ratios.Sort();
                detail = $"open {inside.Count}, after clear cases {openBefore}, left to position {open.Count}" +
                         (ratios.Count > 0 ? $", ratio min {ratios[0]:0.##} median {ratios[ratios.Count / 2]:0.##}" : "");
            }
            return doubt;
        }

        void Nearest(int[] options, Vector3 alignedTarget, out int pick, out float first, out float second)
        {
            pick = -1;
            first = second = float.MaxValue;
            foreach (int s in options)
            {
                float d = (Source.PositionsSplit[s] - alignedTarget).magnitude;
                if (d < first) { second = first; first = d; pick = s; }
                else if (d < second) second = d;
            }
        }

        void AddVote(Dictionary<int, PieceVote> votes, int sourcePiece, int s, int t, Vector3[] aligned, Vector3[] alignedNormal)
        {
            if (!votes.TryGetValue(sourcePiece, out var vote)) votes[sourcePiece] = vote = new PieceVote();
            vote.Votes++;
            vote.Distances.Add((Source.PositionsSplit[s] - aligned[t]).magnitude);
            vote.NormalSum += Vector3.Dot(alignedNormal[t], Source.NormalsSplit[s]);
        }

        // ── Stage 8: position ──

        void BuildPosition(Correspondence c, MatchSettings settings, MatchDecisions decisions)
        {
            int n = Target.VertexCount;
            var manual = ValidPairs(decisions);
            var from = new List<Vector3>();
            var to = new List<Vector3>();
            if (manual.Count >= MinManualPairs)
            {
                foreach (var p in manual) { from.Add(Target.PositionsSplit[p.TargetVertex]); to.Add(Source.PositionsSplit[p.SourceVertex]); }
                SetAlignment(c, SimilarityFit.Fit(from, to), AlignmentSource.PointPairs, from, to);
            }
            else if (CanUseUvs && CountUnique() >= MinUniquePairs)
            {
                AlignForUv(c, manual);
            }
            else if (Source.TriangleCount > 0 && n > 0)
            {
                // Bounding boxes, then two rounds of closest-surface refitting.
                var fit = BoundingBoxStart(Quaternion.identity);
                var bvh = SourceBvh();
                int stride = Mathf.Max(1, n / 4000);
                for (int round = 0; round < 2; round++)
                {
                    from.Clear(); to.Clear();
                    for (int t = 0; t < n; t += stride)
                    {
                        var hit = bvh.FindClosest(fit.Apply(Target.PositionsSplit[t]));
                        if (!hit.Valid) continue;
                        from.Add(Target.PositionsSplit[t]);
                        to.Add(hit.ClosestPoint);
                    }
                    if (from.Count < 3) break;
                    fit = SimilarityFit.FitTrimmed(from, to);
                }
                SetAlignment(c, fit, AlignmentSource.BoundingBox, from, to);
            }

            var aligned = new Vector3[n];
            for (int t = 0; t < n; t++) aligned[t] = c.Alignment.Apply(Target.PositionsSplit[t]);
            var decided = new bool[n];
            foreach (var pair in manual)
            {
                c.SetVertex(pair.TargetVertex, pair.SourceVertex, MatchKind.Manual);
                decided[pair.TargetVertex] = true;
            }
            var open = new List<int>();
            for (int t = 0; t < n; t++) if (!decided[t]) open.Add(t);
            MatchToSurface(c, open, aligned, settings.MaxPositionDistance * Source.Size);
        }

        /// <summary>Target vertices with exactly one possible source point (after the winding filter).</summary>
        int CountUnique()
        {
            int unique = 0;
            for (int t = 0; t < Target.VertexCount; t++) if (_options[t].Length == 1) unique++;
            return unique;
        }

        BVHTree SourceBvh() => _sourceBvh ??= new BVHTree(Source.PositionsSplit, Source.Triangles);

        void MatchToSurface(Correspondence c, List<int> targets, Vector3[] aligned, float maxDistance)
        {
            if (targets.Count == 0 || Source.TriangleCount == 0) return;
            var bvh = SourceBvh();
            var hits = new BVHHit[targets.Count];
            Parallel.For(0, targets.Count, i => hits[i] = bvh.FindClosest(aligned[targets[i]]));
            for (int i = 0; i < targets.Count; i++)
            {
                var hit = hits[i];
                if (!hit.Valid || hit.Distance > maxDistance) continue;
                c.SetSurface(targets[i], hit.TriangleIndex, hit.Barycentric, MatchKind.Position);
            }
        }

        // ── Summary data ──

        void FillPieceChoices(Correspondence c)
        {
            var count = new Dictionary<int, int>();
            for (int tp = 0; tp < Target.PieceCount; tp++)
            {
                if (c.PieceChoice[tp] >= 0) continue;
                count.Clear();
                foreach (int t in Target.PieceVertices[tp])
                {
                    int s = c.RepresentativeSourceVertex(Source, t);
                    if (s < 0) continue;
                    int sp = Source.PieceOf[s];
                    count[sp] = count.TryGetValue(sp, out int k) ? k + 1 : 1;
                }
                int best = -1, bestCount = 0;
                foreach (var kv in count) if (kv.Value > bestCount) { bestCount = kv.Value; best = kv.Key; }
                c.PieceChoice[tp] = best;
            }
        }

        void MeasureDistances(Correspondence c)
        {
            for (int t = 0; t < c.TargetVertexCount; t++)
                c.Distance[t] = c.IsMatched(t)
                    ? (c.Alignment.Apply(Target.PositionsSplit[t]) - c.SourcePoint(Source, t)).magnitude
                    : 0f;
        }
    }
}
