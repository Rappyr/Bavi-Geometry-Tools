namespace BaviGeometry.SimpleTransfer
{
    /// <summary>A target vertex and the source vertex the user says is the same point.</summary>
    public readonly struct MatchPointPair
    {
        public readonly int TargetVertex;
        public readonly int SourceVertex;

        public MatchPointPair(int targetVertex, int sourceVertex)
        {
            TargetVertex = targetVertex;
            SourceVertex = sourceVertex;
        }
    }
}
