namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// How a target vertex got its offset in a Surface Projection run (2.1.0; the viewer's View ▸ Copied or filled in, as
    /// Weight Transfer's). Kept in a preview only (<see cref="TargetPreview.Origin"/>), never stored.
    /// </summary>
    public enum OffsetOrigin : byte
    {
        /// <summary>Within the anchor distance of the source: it copies the source's offset at its closest point.</summary>
        Copied = 0,
        /// <summary>Copied from another source triangle that weight-aware matching picked (its bones' weights fit better).</summary>
        CopiedWeightAware = 1,
        /// <summary>Filled in smoothly from the copied vertices round it: farther from the source than the anchor distance.</summary>
        FilledTooFar = 2,
        /// <summary>Filled in: visibility filtering found its closest point behind other source geometry.</summary>
        FilledHidden = 3,
        /// <summary>Filled in: weight-aware matching found no source triangle whose weights fit.</summary>
        FilledWeightAware = 4,
        /// <summary>A loose piece with no copied vertex at all: its offsets come from the nearest solved vertices.</summary>
        NoAnchor = 5,
        /// <summary>The mask keeps it where it is.</summary>
        KeptMask = 6,
    }
}
