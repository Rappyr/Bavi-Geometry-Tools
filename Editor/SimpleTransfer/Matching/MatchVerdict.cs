namespace BaviGeometry.SimpleTransfer
{
    /// <summary>The one-line outcome of a <see cref="MatchCheck"/>.</summary>
    public enum MatchVerdict
    {
        /// <summary>Nothing to match.</summary>
        Empty,
        /// <summary>The vertex order is the same: exact.</summary>
        SameOrder,
        /// <summary>Vertex order was chosen, but the counts differ.</summary>
        VertexOrderImpossible,
        /// <summary>Vertex order was chosen, but too few indices agree.</summary>
        VertexOrderUnverified,
        /// <summary>UV matching decided (nearly) everything.</summary>
        UvMatch,
        /// <summary>UV matching worked, but some pieces should be looked at. No longer given since 2.1.0 (the owner: the flag was too ambiguous); kept so no number moves.</summary>
        UvNeedsLook,
        /// <summary>UV matching left a noticeable part unmatched.</summary>
        UvPartial,
        /// <summary>Most target vertices have no UV partner: a different mesh.</summary>
        NotSameMesh,
        /// <summary>Position matching reached most vertices.</summary>
        PositionMatch,
        /// <summary>Position matching reached few vertices.</summary>
        PositionPoor
    }
}
