using System;
using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// BLENDER 4.3'S EDGE LOOP over a <see cref="PolygonMesh"/> (Docs/25's rules, 4.1). Written from
    /// the rules tables, not from Blender's code. The clicked edge's polygon count picks the walk:
    ///
    /// | Clicked edge | Walk | Rules |
    /// |---|---|---|
    /// | Inner (2 polygons) next to an n-gon hub | Round the hub n-gon | EL5 |
    /// | Inner, otherwise | Straight through each point with 4 edges, or with 2 | EL1 to EL3 |
    /// | Open (1 polygon) | Along the open edges, turning through the polygons round each point | EL6, EL10 |
    /// | Non-manifold (3 or more) | Along the edges with the same polygon count | EL11 |
    ///
    /// Every walk goes from the clicked edge to both of its ends. An edge already taken is never
    /// stepped onto, so a closed loop ends where it began (EL4). Blender walks to one end and then
    /// back over the whole loop to the other end. That gives the same edges as walking both ways
    /// from the clicked edge whenever a step taken backwards undoes the step, so the first
    /// direction does not matter:
    ///
    /// | Walk | A step backwards undoes it? | Why |
    /// |---|---|---|
    /// | Inner, hub, open | Yes, also where two surfaces touch at a point | The inner step crosses inner edges only; the hub step stays on one n-gon; the open turn stays in one fan of polygons |
    /// | Non-manifold | Not always | A junction test ignores edges already taken, so it can depend on which direction ran first |
    ///
    /// Blender's first direction follows the edge's stored direction (from the file's edge list, or
    /// low to high when Blender makes the edges), which the file's polygons do not carry; this walks
    /// towards <see cref="PolygonMesh.EdgeB"/> first. The review found the difference only in the
    /// non-manifold walk on tangled polygon soups (up to 45 answers in 239,800), never on meshes built
    /// from grids, holes, n-gons, fins and touching patches (0 in 157,011).
    ///
    /// "Edges at a point" counts every edge, since every edge of a <see cref="PolygonMesh"/> has a
    /// polygon (Blender ignores wire edges; there are none). Blender 4.3 has no loop options: no
    /// seam, sharp or inner-corner limits are built.
    ///
    /// Results are edge ids in the order the walk took them, the clicked edge first.
    /// </summary>
    public static class EdgeLoopWalk
    {
        /// <summary>The edge loop of <paramref name="edge"/>, by its polygon count (see the class summary).</summary>
        public static int[] Walk(PolygonMesh mesh, int edge)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            mesh.CheckEdge(edge, nameof(edge));
            int polygons = mesh.EdgePolygonCount(edge);
            if (polygons == 1) return OpenLoop(mesh, edge);
            if (polygons == 2) return InnerLoop(mesh, edge);
            return NonManifoldLoop(mesh, edge);
        }

        // ---------------------------------------------------------------- inner edges (EL1 to EL5)

        /// <summary>
        /// The loop from an inner edge: round the hub n-gon when there is one (EL5), else straight on
        /// (EL1 to EL3). With <paramref name="continuation"/> (Continue Past Poles, not Blender's), a
        /// straight walk that would stop goes on along the straightest edge where there is one.
        /// </summary>
        internal static int[] InnerLoop(PolygonMesh mesh, int edge, LoopContinuation continuation = null)
        {
            int hub = HubPolygon(mesh, edge);
            var taken = new HashSet<int> { edge };
            var result = new List<int> { edge };
            for (int direction = 0; direction < 2; direction++)
            {
                int current = edge;
                int far = direction == 0 ? mesh.EdgeB(edge) : mesh.EdgeA(edge);
                while (true)
                {
                    int next = hub >= 0 ? HubStep(mesh, hub, current, far) : StraightStep(mesh, current, far);
                    if (next < 0 && hub < 0 && continuation != null) next = continuation.Next(mesh, current, far);
                    if (next < 0 || !taken.Add(next)) break;
                    result.Add(next);
                    far = mesh.OtherEnd(next, far);
                    current = next;
                }
            }
            return result.ToArray();
        }

        /// <summary>
        /// EL1 and EL2: the next edge straight through <paramref name="point"/>, or -1. With 4 edges
        /// at the point: start in the current edge's newest polygon, take its other side at the
        /// point, cross that edge into its other polygon, and take that polygon's other side at the
        /// point. With 2 edges: the newest polygon's other side alone. Every edge passed and the
        /// edge reached must be inner. Any other count (a pole: 3, 5 or more) stops the walk (EL3).
        /// </summary>
        /// <remarks>
        /// Starting in the newest polygon matters only at a point whose polygons do not form one fan
        /// (rule RO1); round an ordinary point both polygons lead to the same opposite edge.
        /// </remarks>
        static int StraightStep(PolygonMesh mesh, int current, int point)
        {
            int edgesAtPoint = mesh.PointEdgeCount(point);
            int crossings = edgesAtPoint == 4 ? 2 : edgesAtPoint == 2 ? 1 : 0;
            if (crossings == 0) return -1;
            int corner = mesh.EdgeCorner(current, 0);
            for (int i = 1; ; i++)
            {
                corner = mesh.OtherCornerAt(corner, point);
                int edge = mesh.CornerEdge(corner);
                if (mesh.EdgePolygonCount(edge) != 2) return -1;
                if (i == crossings) return edge;
                corner = mesh.CornerAcross(corner);
            }
        }

        /// <summary>
        /// EL5: the n-gon a loop from <paramref name="edge"/> runs round, or -1. Chosen once, from the
        /// clicked edge: it is inner; one of its ends has exactly 3 edges and exactly 3 polygons;
        /// and its biggest polygon has 5 or more sides. A tie goes to the first in Blender's order,
        /// the newest polygon (RO1).
        /// </summary>
        /// <remarks>
        /// The polygon count at the end is Blender's fix for bug #84906: a point on an open rim has
        /// 3 edges but only 2 polygons, and must not start a hub walk.
        /// </remarks>
        internal static int HubPolygon(PolygonMesh mesh, int edge)
        {
            if (mesh.EdgePolygonCount(edge) != 2) return -1;
            if (!IsHubEnd(mesh, mesh.EdgeA(edge)) && !IsHubEnd(mesh, mesh.EdgeB(edge))) return -1;
            int best = -1, bestSize = 0;
            for (int i = 0; i < 2; i++)
            {
                int polygon = mesh.EdgePolygon(edge, i);
                int size = mesh.PolygonSize(polygon);
                if (size > bestSize) { best = polygon; bestSize = size; }
            }
            return bestSize >= 5 ? best : -1;
        }

        static bool IsHubEnd(PolygonMesh mesh, int point) => mesh.PointEdgeCount(point) == 3 && mesh.PointPolygonCount(point) == 3;

        /// <summary>
        /// EL5, each step: the far point must have exactly 3 edges (its polygons are not counted
        /// again); the next edge is the hub's other side there, and it must not be open. Otherwise
        /// the walk stops; it never falls back to the straight step.
        /// </summary>
        static int HubStep(PolygonMesh mesh, int hub, int current, int point)
        {
            if (mesh.PointEdgeCount(point) != 3) return -1;
            int corner = mesh.CornerIn(current, hub);
            if (corner < 0) return -1;
            int edge = mesh.CornerEdge(mesh.OtherCornerAt(corner, point));
            return mesh.EdgePolygonCount(edge) == 1 ? -1 : edge;
        }

        // ---------------------------------------------------------------- open edges (EL6, EL10)

        /// <summary>
        /// The loop from an open edge, as Blender 4.3 walks it (EL10). Two kinds of walk never mix:
        ///
        /// | Walk begun on | Turns at a far point with | Takes |
        /// |---|---|---|
        /// | An ordinary open edge | more than 2 edges (a point with 2 is an outer corner: stop) | open edges that are not n-gon rim edges |
        /// | An n-gon rim edge | exactly 2 edges | the n-gon's next open side, itself a rim edge |
        ///
        /// The turn (EL6) starts in the current edge's polygon, takes its other side at the far
        /// point, and while that edge is inner crosses into its other polygon and takes the next
        /// side; the first open edge met is the next edge. A non-manifold edge met on the way stops
        /// the walk. Inner corners (4 or more edges) do not stop it. A point where two rims touch
        /// has 4 edges, so it is no outer corner; the turn stays in the current rim's polygons.
        /// </summary>
        /// <remarks>
        /// Blender 5.1 differs in one case (LS-95 against LS-96): a walk on n-gon rim edges also
        /// crosses a point with 3 or more edges onto another n-gon's rim. 4.3 stops there; this
        /// follows 4.3, the owner's version.
        /// </remarks>
        internal static int[] OpenLoop(PolygonMesh mesh, int edge)
        {
            bool rim = IsNgonRimEdge(mesh, edge);
            var taken = new HashSet<int> { edge };
            var result = new List<int> { edge };
            for (int direction = 0; direction < 2; direction++)
            {
                int current = edge;
                int far = direction == 0 ? mesh.EdgeB(edge) : mesh.EdgeA(edge);
                while (true)
                {
                    int edgesAtPoint = mesh.PointEdgeCount(far);
                    if (rim ? edgesAtPoint != 2 : edgesAtPoint <= 2) break;
                    int next = TurnToOpenEdge(mesh, current, far);
                    if (next < 0) break;
                    if (!rim && IsNgonRimEdge(mesh, next)) break;
                    if (!taken.Add(next)) break;
                    result.Add(next);
                    far = mesh.OtherEnd(next, far);
                    current = next;
                }
            }
            return result.ToArray();
        }

        /// <summary>EL6's turn round <paramref name="point"/> from the open edge <paramref name="current"/> to the next open edge, or -1 at a non-manifold edge.</summary>
        static int TurnToOpenEdge(PolygonMesh mesh, int current, int point)
        {
            int corner = mesh.EdgeCorner(current, 0);
            // Each crossing enters a new polygon at the point; more than its polygon count means the fan closed on itself.
            for (int guard = mesh.PointPolygonCount(point); guard >= 0; guard--)
            {
                corner = mesh.OtherCornerAt(corner, point);
                int edge = mesh.CornerEdge(corner);
                int polygons = mesh.EdgePolygonCount(edge);
                if (polygons == 1) return edge;
                if (polygons != 2) return -1;
                corner = mesh.CornerAcross(corner);
            }
            return -1;
        }

        /// <summary>
        /// An n-gon rim edge: an open edge whose polygon has 5 or more sides, and whose previous or
        /// next side round that polygon is open too. Such edges keep apart from the other open
        /// edges (EL8, EL10), so an n-gon's open sides are not mixed with the quads' rim.
        /// </summary>
        internal static bool IsNgonRimEdge(PolygonMesh mesh, int edge)
        {
            if (mesh.EdgePolygonCount(edge) != 1) return false;
            int corner = mesh.EdgeCorner(edge, 0);
            if (mesh.PolygonSize(mesh.CornerPolygon(corner)) < 5) return false;
            return mesh.EdgePolygonCount(mesh.CornerEdge(mesh.PreviousCorner(corner))) == 1
                || mesh.EdgePolygonCount(mesh.CornerEdge(mesh.NextCorner(corner))) == 1;
        }

        // ---------------------------------------------------------------- non-manifold edges (EL11)

        /// <summary>
        /// EL11: from an edge with 3 or more polygons, the line of edges with the same polygon
        /// count. At the far point each polygon of the current edge gives an answer: go round the
        /// point from that polygon across inner edges to the first edge that is not inner. An answer
        /// counts when it has the clicked edge's polygon count and is not taken. One answer is the
        /// next edge; none, or two different ones (a junction), end that direction.
        /// </summary>
        internal static int[] NonManifoldLoop(PolygonMesh mesh, int edge)
        {
            int count = mesh.EdgePolygonCount(edge);
            var taken = new HashSet<int> { edge };
            var result = new List<int> { edge };
            for (int direction = 0; direction < 2; direction++)
            {
                int current = edge;
                int far = direction == 0 ? mesh.EdgeB(edge) : mesh.EdgeA(edge);
                while (true)
                {
                    int next = NonManifoldStep(mesh, current, far, count, taken);
                    if (next < 0) break;
                    taken.Add(next);
                    result.Add(next);
                    far = mesh.OtherEnd(next, far);
                    current = next;
                }
            }
            return result.ToArray();
        }

        static int NonManifoldStep(PolygonMesh mesh, int current, int point, int count, HashSet<int> taken)
        {
            int answer = -1;
            for (int i = 0; i < mesh.EdgePolygonCount(current); i++)
            {
                int reached = RoundToNonInnerEdge(mesh, mesh.EdgeCorner(current, i), point);
                if (reached < 0 || mesh.EdgePolygonCount(reached) != count || taken.Contains(reached)) continue;
                if (answer < 0) answer = reached;
                else if (answer != reached) return -1;
            }
            return answer;
        }

        /// <summary>From <paramref name="corner"/>'s polygon, round <paramref name="point"/> across inner edges to the first edge that is not inner; -1 if the fan closes without one.</summary>
        static int RoundToNonInnerEdge(PolygonMesh mesh, int corner, int point)
        {
            for (int guard = mesh.PointPolygonCount(point); guard >= 0; guard--)
            {
                corner = mesh.OtherCornerAt(corner, point);
                int edge = mesh.CornerEdge(corner);
                if (mesh.EdgePolygonCount(edge) != 2) return edge;
                corner = mesh.CornerAcross(corner);
            }
            return -1;
        }
    }
}
