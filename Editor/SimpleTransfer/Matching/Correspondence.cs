using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// The matcher's answer: for every target vertex, where its delta comes from and how that
    /// was decided. A target vertex takes either one source vertex (<see cref="SourceVertex"/>)
    /// or a point on a source triangle (<see cref="SourceTriangle"/> + <see cref="SourceBarycentric"/>).
    /// </summary>
    public sealed class Correspondence
    {
        public readonly int TargetVertexCount;
        public readonly int[] SourceVertex;
        public readonly int[] SourceTriangle;
        public readonly Vector3[] SourceBarycentric;
        public readonly MatchKind[] Kind;
        /// <summary>The vertex matched, but its piece's choice was close or clashed with another piece.</summary>
        public readonly bool[] Doubtful;
        /// <summary>Distance to the source point after alignment, in source units. 0 when unmatched.</summary>
        public readonly float[] Distance;

        /// <summary>Target piece → the source piece most of its vertices use, or -1.</summary>
        public readonly int[] PieceChoice;
        /// <summary>Per target piece: why it needs a look, or <see cref="PieceDoubt.None"/>.</summary>
        public readonly PieceDoubt[] PieceDoubts;

        public MatchMethod MethodUsed;
        public SimilarityTransform Alignment = SimilarityTransform.Identity;
        public AlignmentSource AlignmentSource;
        public int AlignmentPairCount;
        /// <summary>Median distance of the alignment pairs after fitting, as a share of the source size.</summary>
        public float AlignmentResidual;

        /// <summary>Share of indices with the same UV and winding, or -1 when the counts differ.</summary>
        public float SameOrderShare = -1f;
        /// <summary>Share of target vertices with at least one source vertex within the UV radius.</summary>
        public float UvPartnerShare;
        public long BuildMilliseconds;
        /// <summary>How <see cref="MatchKind.Filled"/> vertices get their values, or null.</summary>
        public NeighbourFill Fill;
        /// <summary>How <see cref="MatchKind.FilledNearby"/> vertices get their values, or null.</summary>
        public NearbyFill Nearby;

        public Correspondence(int targetVertexCount, int targetPieceCount)
        {
            TargetVertexCount = targetVertexCount;
            SourceVertex = new int[targetVertexCount];
            SourceTriangle = new int[targetVertexCount];
            SourceBarycentric = new Vector3[targetVertexCount];
            Kind = new MatchKind[targetVertexCount];
            Doubtful = new bool[targetVertexCount];
            Distance = new float[targetVertexCount];
            for (int t = 0; t < targetVertexCount; t++) { SourceVertex[t] = -1; SourceTriangle[t] = -1; }
            PieceChoice = new int[targetPieceCount];
            PieceDoubts = new PieceDoubt[targetPieceCount];
            for (int p = 0; p < targetPieceCount; p++) PieceChoice[p] = -1;
        }

        public bool IsPieceDoubtful(int piece) => PieceDoubts[piece] != PieceDoubt.None;

        /// <summary>The vertex has its own source (a vertex or a surface point).</summary>
        public bool IsMatched(int t) => SourceVertex[t] >= 0 || SourceTriangle[t] >= 0;

        /// <summary>The vertex moves with the shapes: matched, or filled in by one of the fills.</summary>
        public bool IsCovered(int t) => IsMatched(t) || IsFilled(t);

        /// <summary>The vertex has no source of its own; its value is inferred from other vertices.</summary>
        public static bool IsFilledKind(MatchKind kind) => kind == MatchKind.Filled || kind == MatchKind.FilledNearby;

        public bool IsFilled(int t) => IsFilledKind(Kind[t]);

        public void SetVertex(int t, int sourceVertex, MatchKind kind)
        {
            SourceVertex[t] = sourceVertex;
            SourceTriangle[t] = -1;
            Kind[t] = kind;
        }

        public void SetSurface(int t, int triangle, Vector3 barycentric, MatchKind kind)
        {
            SourceVertex[t] = -1;
            SourceTriangle[t] = triangle;
            SourceBarycentric[t] = barycentric;
            Kind[t] = kind;
        }

        public void Clear(int t, MatchKind kind)
        {
            SourceVertex[t] = -1;
            SourceTriangle[t] = -1;
            Kind[t] = kind;
            Doubtful[t] = false;
            Distance[t] = 0f;
        }

        /// <summary>The source position the target vertex takes its delta from (bind pose, source space).</summary>
        public Vector3 SourcePoint(MatchMesh source, int t)
        {
            if (SourceVertex[t] >= 0) return source.PositionsSplit[SourceVertex[t]];
            int tri = SourceTriangle[t];
            if (tri < 0) return Vector3.zero;
            Vector3 w = SourceBarycentric[t];
            return source.PositionsSplit[source.Triangles[tri * 3]] * w.x
                 + source.PositionsSplit[source.Triangles[tri * 3 + 1]] * w.y
                 + source.PositionsSplit[source.Triangles[tri * 3 + 2]] * w.z;
        }

        /// <summary>A source vertex that stands for the match: the vertex itself, or the heaviest triangle corner.</summary>
        public int RepresentativeSourceVertex(MatchMesh source, int t)
        {
            if (SourceVertex[t] >= 0) return SourceVertex[t];
            int tri = SourceTriangle[t];
            if (tri < 0) return -1;
            Vector3 w = SourceBarycentric[t];
            int corner = w.x >= w.y && w.x >= w.z ? 0 : w.y >= w.z ? 1 : 2;
            return source.Triangles[tri * 3 + corner];
        }
    }
}
