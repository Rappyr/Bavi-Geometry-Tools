namespace BaviGeometry.SimpleTransfer
{
    /// <summary>How target vertices find their source vertex.</summary>
    public enum MatchMethod
    {
        /// <summary>Vertex order when it is really the same, otherwise UV, otherwise position.</summary>
        Auto,
        /// <summary>Same index. Only valid when the counts are equal.</summary>
        VertexOrder,
        /// <summary>UV, UV winding, alignment, neighbours and pieces.</summary>
        Uv,
        /// <summary>Closest point on the source surface after alignment.</summary>
        Position
    }
}
