namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// HOW A DRAG TOOL BLENDS A VERTEX'S OWN PART AND ITS MIRRORED PART NEAR A MIRROR PLANE (2.0.78).
    /// Near the plane a vertex gets both: its own weight, and its mirror image's weight with the drag
    /// flipped. Across the plane the two cancel; along it they add. The choices differ in how wide that
    /// blend is. Grab, Elastic Grab and proportional Move, Rotate and Scale read it; the tick brushes
    /// (Shape Smooth, Undo Brush, Shape Erase) move toward a target and have nothing to cancel.
    ///
    /// | Choice | Across the plane | Along it | On the plane |
    /// |---|---|---|---|
    /// | Soft | blended over the whole brush or proportional radius: a vertex near the plane barely moves toward or away from it | averaged by weight, never more than the stronger part (CentreBlendRule.SoftShare; since 2026-11-29 for the brushes too, which added both parts until then, up to 2× at the centre) | stays, nearly (and proportional's fixed fade) |
    /// | NarrowBand | free beyond 2 cm (as drawn at the bind pose, the same for every mesh); blended to 0 inside it | never more than the stronger part | held; nothing crosses |
    /// | ClipAtPlane | free up to the plane, as Blender's edit-mode mirror with Clipping | the stronger part | held; nothing crosses |
    ///
    /// Every choice keeps the saved shape an exact mirror. The values are stored in the editor
    /// preferences; keep them.
    /// </summary>
    public enum CentreBlend
    {
        Soft = 0,
        NarrowBand = 1,
        ClipAtPlane = 2,
    }
}
