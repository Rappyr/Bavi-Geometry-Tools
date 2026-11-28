using System;
using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// BLENDER 4.3'S EDGE RING over a <see cref="PolygonMesh"/> (Docs/25's rules, 4.3): across each
    /// quad beside the edge to the quad's opposite side, and on. Written from the rules tables, not
    /// from Blender's code.
    ///
    /// | Met on the way | What happens | Rule |
    /// |---|---|---|
    /// | An open edge | It is taken, and nothing lies beyond it on that side | ER2 |
    /// | An edge with 3 or more polygons | It is not taken, and that side ends | ER2 |
    /// | A triangle or an n-gon | That side ends (Blender 4.3 rings cross quads only) | ER1 |
    /// | An edge already taken | That side ends, so a closed ring ends where it began | ER4 |
    /// | A pole | Nothing: rings do not look at points | ER6 |
    ///
    /// A clicked edge with 3 or more polygons, or with no quad beside it, rings only itself (ER3).
    /// The ring is walked from the clicked edge through each of its quads. Blender walks to one end
    /// and back over the whole ring; on a ring that gives the same edges, because a ring crosses
    /// each edge's two polygons and so has only two ways to go from any edge.
    ///
    /// Blender 4.3 has no ring options: no ring through n-gons, no seam, sharp or material limits.
    /// Results are edge ids in the order the walk took them, the clicked edge first.
    /// </summary>
    public static class EdgeRingWalk
    {
        public static int[] Walk(PolygonMesh mesh, int edge)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            mesh.CheckEdge(edge, nameof(edge));
            int polygons = mesh.EdgePolygonCount(edge);
            if (polygons > 2) return new[] { edge };

            var taken = new HashSet<int> { edge };
            var result = new List<int> { edge };
            for (int i = 0; i < polygons; i++)
            {
                int corner = mesh.EdgeCorner(edge, i);
                while (mesh.PolygonSize(mesh.CornerPolygon(corner)) == 4)
                {
                    // The quad's opposite side, two corners on.
                    int opposite = mesh.NextCorner(mesh.NextCorner(corner));
                    int next = mesh.CornerEdge(opposite);
                    int nextPolygons = mesh.EdgePolygonCount(next);
                    if (nextPolygons > 2 || !taken.Add(next)) break;
                    result.Add(next);
                    if (nextPolygons == 1) break;
                    corner = mesh.CornerAcross(opposite);
                }
            }
            return result.ToArray();
        }
    }
}
