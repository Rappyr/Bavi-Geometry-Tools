namespace BaviGeometry.Common
{
    /// <summary>
    /// WHY A POLYGON IS NOT IN THE WALK MESH (<see cref="PolygonMesh"/>). Blender 4.3's FBX importer
    /// runs Blender's mesh validation on every mesh it reads (<c>mesh.validate</c> in
    /// <c>blen_read_geom</c>), and the validation removes these polygons. The walk mesh removes the
    /// same ones, so the loops see the mesh Blender sees. A removed polygon keeps its id.
    ///
    /// | Value | The polygon | Blender's check (mesh_validate.cc, 4.3) |
    /// |---|---|---|
    /// | <see cref="None"/> | is kept | |
    /// | <see cref="TooFewCorners"/> | has fewer than 3 corners | "Face is invalid": fewer than 3 corners |
    /// | <see cref="PointOutOfRange"/> | names a point the file does not have | "Corner has invalid vert reference" |
    /// | <see cref="RepeatedPoint"/> | uses one point at two corners (a collapsed quad, for example) | "Face has duplicated vert reference" |
    /// | <see cref="SamePointsAsAnother"/> | has the same point set as a polygon with a lower id, in any corner order (a reversed twin too) | "Faces use same vertices": the later one in a sort by sorted point lists is removed |
    /// </summary>
    public enum PolygonRemoval : byte
    {
        None = 0,
        TooFewCorners = 1,
        PointOutOfRange = 2,
        RepeatedPoint = 3,
        SamePointsAsAnother = 4,
    }
}
