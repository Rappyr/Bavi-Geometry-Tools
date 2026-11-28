namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// The two kinds of scene edit. It decides which view a tool belongs to: picking a tool of
    /// the other kind opens the matching tab. Whether a mesh takes edits is one box per mesh and
    /// does not depend on the kind (see <see cref="MeshEditOwner.Editable"/>).
    /// </summary>
    public enum EditFamily
    {
        /// <summary>Sculpt brushes and transforms: they move vertices. The Blendshapes view.</summary>
        Geometry,
        /// <summary>Weight brushes, fills and weight operations. The Bones and Masks views.</summary>
        Weights
    }
}
