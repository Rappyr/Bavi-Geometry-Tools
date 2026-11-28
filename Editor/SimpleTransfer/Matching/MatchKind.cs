namespace BaviGeometry.SimpleTransfer
{
    /// <summary>How one target vertex got its source. The viewer colours vertices by it.</summary>
    public enum MatchKind : byte
    {
        /// <summary>No source; the vertex gets no delta.</summary>
        Unmatched = 0,
        /// <summary>Same index, vertex order checked.</summary>
        SameOrder,
        /// <summary>Only one source point has this UV.</summary>
        UniqueUv,
        /// <summary>Several source points have this UV; only one turns the same way.</summary>
        Winding,
        /// <summary>Decided by the matches of its mesh neighbours.</summary>
        Neighbours,
        /// <summary>Decided by the source piece its piece chose.</summary>
        PieceVote,
        /// <summary>Closest point on the source surface after alignment.</summary>
        Position,
        /// <summary>No source vertex at its UV, but inside a source UV triangle: blends its corners.</summary>
        UvInside,
        /// <summary>No source; its value is filled in from its matched mesh neighbours.</summary>
        Filled,
        /// <summary>Decided by the user (piece assignment or point pair).</summary>
        Manual,
        /// <summary>Left out by the user; gets no delta.</summary>
        Excluded,
        /// <summary>
        /// No source and no matched mesh neighbour; its value is blended from the matched vertices
        /// nearest it in space. Always last, so run logs from different versions still line up.
        /// </summary>
        FilledNearby
    }
}
