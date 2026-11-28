namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// What the viewer's colours show. 2.1.0: Distance and Shape movement were removed (the owner: too many colours, of
    /// little use here). Only the open window keeps this, never a file, so the numbers may move.
    /// </summary>
    internal enum ViewerColourMode
    {
        /// <summary>Matched, filled in, unmatched or excluded, on the target.</summary>
        HowMatched,
        /// <summary>Paired pieces share a colour on both meshes.</summary>
        Pieces,
        /// <summary>Plain meshes, so only the blendshape preview shows.</summary>
        Off
    }
}
