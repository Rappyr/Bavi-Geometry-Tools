namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The three items of the Delete menu (Docs/24, "Delete"): which faces a Delete removes, read
    /// from the selection. A Unity mesh holds triangles only, so every item removes faces, then the
    /// vertices that removal left without a face.
    ///
    /// | Item | The faces it removes |
    /// |---|---|
    /// | <see cref="Vertices"/> | Every face with a selected corner |
    /// | <see cref="Edges"/> | Every face with a selected side (a diagonal is never selected) |
    /// | <see cref="Faces"/> | The selected faces |
    /// </summary>
    internal enum DeleteKind
    {
        Vertices,
        Edges,
        Faces
    }
}
