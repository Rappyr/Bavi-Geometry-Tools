using System;
using System.Collections.Generic;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// The numbers the window shows before a transfer, and the verdict that sums them up.
    /// Computed from a finished <see cref="Correspondence"/>; changes nothing.
    /// </summary>
    public sealed class MatchCheck
    {
        /// <summary>Below this share of UV partners, the meshes are not the same model.</summary>
        public const float SameMeshUvShare = 0.5f;
        /// <summary>Below this matched share, a UV match is called partial.</summary>
        public const float CompleteShare = 0.98f;

        public int SourceVertexCount, TargetVertexCount;
        public bool SourceHasUvs, TargetHasUvs;
        public float SameOrderShare;
        public float UvPartnerShare;
        public MatchMethod MethodUsed;
        public readonly int[] KindCounts = new int[Enum.GetValues(typeof(MatchKind)).Length];
        public int MatchedVertices, DoubtfulVertices, DoubtfulPieces, UnmatchedPieces;
        /// <summary>Pieces with no match of their own that still move, on a filled-in value.</summary>
        public int InferredPieces;
        public float MatchedShare, AutomaticShare;
        /// <summary>Distances after alignment, as a share of the source size.</summary>
        public float MedianDistance, P90Distance;
        public SimilarityTransform Alignment;
        public AlignmentSource AlignmentSource;
        public int AlignmentPairCount;
        public float AlignmentResidual;
        public long Milliseconds;
        public MatchVerdict Verdict;
        public string Headline;

        public int Count(MatchKind kind) => KindCounts[(int)kind];
        public int UnmatchedVertices => Count(MatchKind.Unmatched);
        public int FilledVertices => Count(MatchKind.Filled);
        public int NearbyVertices => Count(MatchKind.FilledNearby);
        /// <summary>Vertices with no source of their own whose value was filled in.</summary>
        public int InferredVertices => FilledVertices + NearbyVertices;
        /// <summary>Share of target vertices that move with the shapes (matched or filled in).</summary>
        public float CoveredShare => TargetVertexCount > 0 ? (MatchedVertices + InferredVertices) / (float)TargetVertexCount : 0f;
        public int ExcludedVertices => Count(MatchKind.Excluded);

        /// <summary>0 = fine, 1 = look at it, 2 = this will not work as intended.</summary>
        public int Severity
        {
            get
            {
                switch (Verdict)
                {
                    case MatchVerdict.SameOrder:
                    case MatchVerdict.UvMatch:
                    case MatchVerdict.PositionMatch: return 0;
                    case MatchVerdict.UvNeedsLook:
                    case MatchVerdict.UvPartial:
                    case MatchVerdict.VertexOrderUnverified: return 1;
                    default: return 2;
                }
            }
        }

        public static MatchCheck From(MatchMesh source, MatchMesh target, Correspondence c)
        {
            var check = new MatchCheck
            {
                SourceVertexCount = source.VertexCount,
                TargetVertexCount = target.VertexCount,
                SourceHasUvs = source.HasUvs,
                TargetHasUvs = target.HasUvs,
                SameOrderShare = c.SameOrderShare,
                UvPartnerShare = c.UvPartnerShare,
                MethodUsed = c.MethodUsed,
                Alignment = c.Alignment,
                AlignmentSource = c.AlignmentSource,
                AlignmentPairCount = c.AlignmentPairCount,
                AlignmentResidual = c.AlignmentResidual,
                Milliseconds = c.BuildMilliseconds
            };
            int n = c.TargetVertexCount;
            var distances = new List<float>(n);
            var pieceHasMatch = new bool[target.PieceCount];
            var pieceHasOpen = new bool[target.PieceCount];
            var pieceHasFill = new bool[target.PieceCount];
            for (int t = 0; t < n; t++)
            {
                check.KindCounts[(int)c.Kind[t]]++;
                if (c.IsMatched(t))
                {
                    check.MatchedVertices++;
                    distances.Add(c.Distance[t] / source.Size);
                    pieceHasMatch[target.PieceOf[t]] = true;
                    if (c.Doubtful[t]) check.DoubtfulVertices++;
                }
                else if (c.IsFilled(t)) pieceHasFill[target.PieceOf[t]] = true;
                else if (c.Kind[t] == MatchKind.Unmatched) pieceHasOpen[target.PieceOf[t]] = true;
            }
            for (int p = 0; p < target.PieceCount; p++)
            {
                if (c.IsPieceDoubtful(p)) check.DoubtfulPieces++;
                if (target.PieceVertices[p].Length == 0 || pieceHasMatch[p]) continue;
                // Nothing of its own: it either does not move at all, or moves on a filled-in guess.
                if (pieceHasFill[p]) check.InferredPieces++;
                else if (pieceHasOpen[p]) check.UnmatchedPieces++;
            }
            if (distances.Count > 0)
            {
                distances.Sort();
                check.MedianDistance = distances[distances.Count / 2];
                check.P90Distance = distances[Math.Min(distances.Count - 1, (int)(distances.Count * 0.9f))];
            }
            check.MatchedShare = n > 0 ? check.MatchedVertices / (float)n : 0f;
            check.AutomaticShare = n > 0 ? (check.MatchedVertices - check.Count(MatchKind.Manual)) / (float)n : 0f;
            check.Decide();
            return check;
        }

        void Decide()
        {
            if (TargetVertexCount == 0 || SourceVertexCount == 0)
            {
                Verdict = MatchVerdict.Empty;
                Headline = "Nothing to match: a mesh has no vertices.";
                return;
            }
            switch (MethodUsed)
            {
                case MatchMethod.VertexOrder:
                    if (SameOrderShare < 0f)
                    {
                        Verdict = MatchVerdict.VertexOrderImpossible;
                        Headline = $"The vertex order cannot be used: {SourceVertexCount:N0} vs {TargetVertexCount:N0} vertices.";
                    }
                    else if (SameOrderShare >= CorrespondenceBuilder.SameOrderThreshold)
                    {
                        Verdict = MatchVerdict.SameOrder;
                        Headline = "Same vertex order: an exact copy.";
                    }
                    else
                    {
                        Verdict = MatchVerdict.VertexOrderUnverified;
                        Headline = $"Vertex order forced, but only {Percent(SameOrderShare)} of the vertices line up.";
                    }
                    break;
                case MatchMethod.Uv:
                    if (UvPartnerShare < SameMeshUvShare)
                    {
                        Verdict = MatchVerdict.NotSameMesh;
                        Headline = $"Not the same mesh: {Percent(1f - UvPartnerShare)} of the target has no UV partner. Use Advanced Shape Transfer.";
                    }
                    else if (MatchedShare < CompleteShare)
                    {
                        Verdict = MatchVerdict.UvPartial;
                        Headline = $"Matched by UV: {Percent(MatchedShare)} matched"
                                   + (InferredVertices > 0 ? $", {InferredVertices:N0} vertices filled in" : "")
                                   + (UnmatchedVertices > 0 ? $"; {UnmatchedVertices:N0} vertices will not move." : ".");
                    }
                    else
                    {
                        Verdict = MatchVerdict.UvMatch;
                        Headline = "Matched by UV"
                                   + (InferredVertices > 0 ? $", {InferredVertices:N0} vertices filled in." : ".");
                    }
                    break;
                default:
                    string why = SourceHasUvs && TargetHasUvs ? "" : " (a mesh has no UVs)";
                    if (MatchedShare < SameMeshUvShare)
                    {
                        Verdict = MatchVerdict.PositionPoor;
                        Headline = $"Matched by position{why}: only {Percent(MatchedShare)} within reach. Advanced Shape Transfer handles different meshes better.";
                    }
                    else
                    {
                        Verdict = MatchVerdict.PositionMatch;
                        Headline = $"Matched by position{why}: {Percent(MatchedShare)} within reach of the source surface.";
                    }
                    break;
            }
        }

        public static string Percent(float share)
        {
            float p = share * 100f;
            if (p >= 99.95f && share < 1f) return "99.9%";
            return p >= 10f ? $"{p:0.#}%" : $"{p:0.##}%";
        }

        /// <summary>Lines for the Summary block of the run log: stable, no timings.</summary>
        public IEnumerable<string[]> SummaryRows()
        {
            yield return new[] { "verdict", Verdict.ToString() };
            yield return new[] { "method", MethodUsed.ToString() };
            yield return new[] { "sameOrderShare", SameOrderShare < 0f ? "counts differ" : SameOrderShare.ToString("0.0000") };
            yield return new[] { "uvPartnerShare", UvPartnerShare.ToString("0.0000") };
            foreach (MatchKind kind in Enum.GetValues(typeof(MatchKind)))
                yield return new[] { "vertices." + kind, Count(kind).ToString() };
            yield return new[] { "doubtfulPieces", DoubtfulPieces.ToString() };
            yield return new[] { "doubtfulVertices", DoubtfulVertices.ToString() };
            yield return new[] { "unmatchedPieces", UnmatchedPieces.ToString() };
            yield return new[] { "inferredPieces", InferredPieces.ToString() };
            yield return new[] { "alignment", AlignmentSource + ": " + Alignment };
            yield return new[] { "medianDistance", MedianDistance.ToString("0.00000") };
            yield return new[] { "p90Distance", P90Distance.ToString("0.00000") };
        }
    }
}
