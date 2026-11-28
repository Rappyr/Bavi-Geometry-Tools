namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>What a left click in the viewer does.</summary>
    internal enum ViewerTool
    {
        /// <summary>Drag to turn the view; click to inspect a piece.</summary>
        Orbit,
        /// <summary>Click a target piece, then the source piece it belongs to.</summary>
        AssignPiece,
        /// <summary>Click a target point, then the same point on the source.</summary>
        PairPoints,
        /// <summary>Click target pieces to leave them out (click again to take them back).</summary>
        Exclude
    }
}
