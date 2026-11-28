using System;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE POLYGONS A MESH WAS AUTHORED WITH, laid over its triangles (Docs/25). Unity keeps only
    /// triangles; this says which polygon of the source file each triangle came from, and which
    /// corner of that polygon each triangle corner is.
    ///
    /// | Array | Size | Holds |
    /// |---|---|---|
    /// | <see cref="TrianglePolygon"/> | T | The polygon of each triangle (in <c>mesh.triangles</c> order), or -1 when the triangle stands alone |
    /// | <see cref="CornerSlot"/> | 3T | Which corner of its polygon each triangle corner (3t + k) is, 0 to n - 1, or -1 when the triangle stands alone |
    /// | <see cref="PolygonStart"/> | P + 1 | Polygon p's corners are PolygonPoints[PolygonStart[p]] up to PolygonPoints[PolygonStart[p + 1]] |
    /// | <see cref="PolygonPoints"/> | corners | The file point of each polygon corner, in the file's corner order |
    ///
    /// FILE POINTS are the source file's own points (an FBX control point), numbered 0 to
    /// <see cref="PointCount"/> - 1. Blender makes one vertex of each, so loops are walked over
    /// them; two points at one position are two points here even where the session welds them.
    ///
    /// POLYGON IDS ARE THE FILE'S polygon order, and corners keep the FILE'S corner order (Unity
    /// reverses it when it negates X). Blender's walks depend on both (Docs/25, "Order and winding").
    ///
    /// A triangle that matched no polygon stands alone: -1 in both arrays. Nothing is guessed.
    /// Immutable once built: the arrays are not copied, so the builder hands them over.
    /// </summary>
    public sealed class PolygonData
    {
        public int TriangleCount { get; }
        public int PointCount { get; }
        public int PolygonCount => PolygonStart.Length - 1;

        public int[] TrianglePolygon { get; }
        public int[] CornerSlot { get; }
        public int[] PolygonStart { get; }
        public int[] PolygonPoints { get; }

        public PolygonData(int pointCount, int[] trianglePolygon, int[] cornerSlot, int[] polygonStart, int[] polygonPoints)
        {
            TrianglePolygon = trianglePolygon ?? throw new ArgumentNullException(nameof(trianglePolygon));
            CornerSlot = cornerSlot ?? throw new ArgumentNullException(nameof(cornerSlot));
            PolygonStart = polygonStart ?? throw new ArgumentNullException(nameof(polygonStart));
            PolygonPoints = polygonPoints ?? throw new ArgumentNullException(nameof(polygonPoints));
            if (polygonStart.Length < 1) throw new ArgumentException("PolygonStart needs at least one entry.", nameof(polygonStart));
            TriangleCount = trianglePolygon.Length;
            PointCount = pointCount;
        }

        public int PolygonSize(int polygon) => PolygonStart[polygon + 1] - PolygonStart[polygon];

        /// <summary>The file point of triangle corner <paramref name="corner"/> (3t + k), or -1 when its triangle stands alone.</summary>
        public int CornerPoint(int corner)
        {
            int polygon = TrianglePolygon[corner / 3];
            int slot = CornerSlot[corner];
            return polygon < 0 || slot < 0 ? -1 : PolygonPoints[PolygonStart[polygon] + slot];
        }

        /// <summary>How many triangles stand alone (matched no polygon).</summary>
        public int StandaloneTriangleCount
        {
            get
            {
                int n = 0;
                foreach (int p in TrianglePolygon) if (p < 0) n++;
                return n;
            }
        }

        /// <summary>
        /// The consistency rules a stored or matched record must pass before anything uses it:
        /// the sizes agree; every polygon has 3 or more corners and its points are in range;
        /// a triangle in a polygon uses three different corners of it; no polygon owns more than
        /// n - 2 triangles. False with the first broken rule in <paramref name="problem"/>.
        /// </summary>
        public bool Validate(out string problem)
        {
            int triangles = TriangleCount, polygons = PolygonCount;
            if (PointCount < 0) { problem = $"a negative point count ({PointCount})"; return false; }
            if (CornerSlot.Length != triangles * 3) { problem = $"{CornerSlot.Length} corner slots for {triangles} triangles"; return false; }
            if (PolygonStart[0] != 0 || PolygonStart[polygons] != PolygonPoints.Length)
            { problem = "the polygon corner offsets do not cover the corner list"; return false; }
            for (int p = 0; p < polygons; p++)
            {
                int size = PolygonSize(p);
                if (size < 3) { problem = $"polygon {p} has {size} corners"; return false; }
                for (int i = PolygonStart[p]; i < PolygonStart[p + 1]; i++)
                    if ((uint)PolygonPoints[i] >= (uint)PointCount) { problem = $"polygon {p} uses point {PolygonPoints[i]} of {PointCount}"; return false; }
            }
            var owned = new int[polygons];
            for (int t = 0; t < triangles; t++)
            {
                int p = TrianglePolygon[t];
                int s0 = CornerSlot[3 * t], s1 = CornerSlot[3 * t + 1], s2 = CornerSlot[3 * t + 2];
                if (p < -1) { problem = $"triangle {t} names polygon {p}"; return false; }
                if (p == -1)
                {
                    if (s0 != -1 || s1 != -1 || s2 != -1) { problem = $"triangle {t} stands alone but has corner slots"; return false; }
                    continue;
                }
                if (p >= polygons) { problem = $"triangle {t} names polygon {p} of {polygons}"; return false; }
                int size = PolygonSize(p);
                if ((uint)s0 >= (uint)size || (uint)s1 >= (uint)size || (uint)s2 >= (uint)size)
                { problem = $"triangle {t} uses a corner outside polygon {p}"; return false; }
                if (s0 == s1 || s1 == s2 || s0 == s2) { problem = $"triangle {t} uses one corner of polygon {p} twice"; return false; }
                if (++owned[p] > size - 2) { problem = $"polygon {p} owns more than {size - 2} triangles"; return false; }
            }
            problem = null;
            return true;
        }
    }
}
