namespace BaviGeometry.Common
{
    /// <summary>
    /// How a lineage began (Docs/24, lineage schema 2).
    ///
    /// | Value | The lineage's first version was |
    /// |---|---|
    /// | <see cref="Source"/> | A version of an existing mesh: an imported model's mesh, a mesh asset, or a version of another lineage saved into another folder or under a name of its own |
    /// | <see cref="Separated"/> | A piece separated from another mesh (phase 4) |
    /// | <see cref="Joined"/> | The result of joining several meshes (phase 5) |
    /// | <see cref="Branched"/> | A version of an existing mesh whose faces the save changed (Delete, Split Faces, the rest of a Separate; G-5, 2.0.94): one lineage holds one set of faces. It keeps its parent's source, but a save from that source never joins it |
    ///
    /// The values are stored in users' files: never renumber them, only add.
    /// </summary>
    public enum MeshLineageOrigin
    {
        Source = 0,
        Separated = 1,
        Joined = 2,
        Branched = 3
    }
}
