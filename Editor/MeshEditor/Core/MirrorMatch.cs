namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// HOW A MIRRORED STROKE REACHES A VERTEX WITH NO EXACT PARTNER across the plane (Docs/34,
    /// stage S2). A paired vertex always takes its partner's weight and a centre vertex its own;
    /// the choices differ only for the unpaired ones: a one-sided detail, a part a little off its
    /// mirror, the other half triangulated differently.
    ///
    /// | Choice | An unpaired vertex | Like |
    /// |---|---|---|
    /// | Exact | never moves with the mirror | Blender's edit-mode mirror |
    /// | Spatial | takes the weight of its own mirror image, wherever that lies within the mirror reach of the other side | Blender's sculpt mirror, kept a shape mirror on a posed mesh |
    ///
    /// The values are stored in the editor preferences; keep them. 1 was Nearest (2.0.25 to 2.0.75,
    /// removed in 2.0.76): a stored 1 reads as Spatial.
    /// </summary>
    public enum MirrorMatch
    {
        Exact = 0,
        Spatial = 2,
    }
}
