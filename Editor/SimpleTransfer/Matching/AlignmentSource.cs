namespace BaviGeometry.SimpleTransfer
{
    /// <summary>What the alignment between the two meshes was fitted on.</summary>
    public enum AlignmentSource
    {
        /// <summary>Nothing to fit on; the meshes are compared as they are.</summary>
        None,
        /// <summary>Every index, because the vertex order is the same.</summary>
        SameOrder,
        /// <summary>Vertices with exactly one possible partner by UV and winding.</summary>
        UniqueUv,
        /// <summary>Bounding boxes first, then the closest UV partners.</summary>
        BoundingBox,
        /// <summary>The user's point pairs.</summary>
        PointPairs
    }
}
