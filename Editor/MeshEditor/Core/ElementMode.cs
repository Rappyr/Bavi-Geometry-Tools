namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// The select mode (Docs/23): which element a click, a box and a circle select. Not to be
    /// confused with <see cref="SelectionMode"/>, which says whether they replace, add or subtract.
    /// </summary>
    public enum ElementMode
    {
        Vertex,
        Edge,
        /// <summary>A face is a polygon of the source file where the mesh's polygons are known, otherwise a triangle (Docs/25).</summary>
        Face,
    }
}
