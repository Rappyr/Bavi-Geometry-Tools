namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// How the painted group's weights are drawn over the mesh (the toolbar's Group Weights, 2026-11-25). A session
    /// setting, never stored.
    ///
    /// | Value | Drawn |
    /// |---|---|
    /// | Faces | The faces shaded in the weight colors, and a dot on each weighted vertex |
    /// | Dots | Only the dots: the mesh's own material stays visible between them |
    /// | Off | Nothing: the mesh's own material |
    /// </summary>
    public enum GroupWeightsView
    {
        Faces = 0,
        Dots = 1,
        Off = 2,
    }
}
