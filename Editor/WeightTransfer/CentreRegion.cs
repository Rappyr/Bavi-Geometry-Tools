namespace BaviGeometry.WeightTransfer
{
    /// <summary>Which vertices Mirror smoothing ▸ Centre pass smooths across the centre (2.1.0, fifteenth round).</summary>
    public enum CentreRegion
    {
        /// <summary>Where bones whose names hold one of the given words have weight (the breast bones by default), and round them by the radius.</summary>
        Bones,
        /// <summary>A vertex group painted in the Mesh Editor (as the Mask row's), by its painted amount.</summary>
        VertexGroup,
    }
}
