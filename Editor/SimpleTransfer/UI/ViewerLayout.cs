namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>What the viewer shows: the two meshes, one over the other, or their UV sheets.</summary>
    internal enum ViewerLayout
    {
        /// <summary>Source on the left, target on the right, one shared camera.</summary>
        SideBySide,
        /// <summary>The target drawn over the aligned source, in one view.</summary>
        Overlay,
        /// <summary>The chosen UV channel of each mesh, flat, side by side.</summary>
        UvMap
    }
}
