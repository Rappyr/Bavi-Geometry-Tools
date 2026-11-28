namespace BaviGeometry.Common
{
    /// <summary>
    /// What made a written version (Docs/24, lineage schema 2). Each version record stores one.
    ///
    /// | Value | Written by |
    /// |---|---|
    /// | <see cref="Unknown"/> | A version found on disk when a schema 1 lineage was read: nothing recorded how it was made |
    /// | <see cref="Edit"/> | The Mesh Editor's exit review: sculpts, shapes, weights, vertex groups |
    /// | <see cref="Transfer"/> | Shape Transfer, Weight Transfer, Simple Shape Transfer |
    /// | <see cref="Bake"/> | Blendshape Bake, Bone Scale Bake |
    /// | <see cref="Delete"/>, <see cref="Split"/>, <see cref="Separate"/>, <see cref="Join"/> | The topology edits (Docs/24, phases 2 to 5) |
    ///
    /// The values are stored in users' files: never renumber them, only add.
    /// </summary>
    public enum MeshOperation
    {
        Unknown = 0,
        Edit = 1,
        Transfer = 2,
        Bake = 3,
        Delete = 4,
        Split = 5,
        Separate = 6,
        Join = 7
    }
}
