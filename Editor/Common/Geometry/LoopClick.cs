using System;
using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE LOOP DOUBLE-CLICK, as a pure function (Docs/25's rules, 4.5): which walk runs, what it
    /// gives, and the click-again cycling on open edges. It needs no camera and no session: the
    /// caller picks the edge, says the mode and keys, and gives the selection from before the
    /// double-click began.
    ///
    /// WHICH WALK (CK6).
    ///
    /// | Mode | Clicked edge | Walk |
    /// |---|---|---|
    /// | Face (loop key or ring key, FL5) | Inner | <see cref="FaceLoopWalk"/> |
    /// | Face | Open | OUR ADDITION (decision D1): the polygons beside the edges of the open-edge loop. Blender selects nothing here. |
    /// | Face | 3 or more polygons | Nothing (FL1) |
    /// | Edge or vertex, ring key | Any | <see cref="EdgeRingWalk"/> |
    /// | Edge or vertex | Open | The open-edge loop of <see cref="EdgeLoopWalk"/>, or the whole boundary when cycling |
    /// | Edge or vertex | 3 or more polygons | The non-manifold loop of <see cref="EdgeLoopWalk"/> |
    /// | Edge or vertex | Inner | The edge loop of <see cref="EdgeLoopWalk"/> |
    ///
    /// CLICK AGAIN (CK3, CK4). Only from an open edge. The click's target state is "selected" for a
    /// plain or Shift double-click and "unselected" for Ctrl. When every edge of the loop is
    /// already in the target state, the click acts on the whole boundary (<see cref="BoundaryWalk"/>)
    /// instead; when every edge of the whole boundary is too, it acts on the loop again. So plain
    /// double-clicks go loop, whole boundary, loop. Inner edges, non-manifold edges, rings and face
    /// loops never cycle. Our face-mode addition (D1) cycles the same way, measured on polygons:
    /// the loop's polygons, then the whole boundary's polygons, then the loop's again.
    ///
    /// THE SELECTION BEFORE. <c>edgeWasSelected</c> and <c>polygonWasSelected</c> must describe
    /// the selection from before the double-click began. The first click of a
    /// double-click already selects the clicked edge, so measured after it a lone quad's single
    /// open edge would count as "already wholly selected" and cycle at once (LS-120). With fast
    /// repeated clicks Unity's click count goes on rising (3, 4); the caller treats each even count
    /// as a double-click and passes the selection from before that pair (critique F7).
    /// </summary>
    public static class LoopClick
    {
        /// <param name="mesh">The walk mesh.</param>
        /// <param name="edge">The clicked edge (a <see cref="PolygonMesh"/> edge id).</param>
        /// <param name="ring">The ring key was held (Alt+double-click).</param>
        /// <param name="faceMode">The select mode is face; vertex and edge mode are the same here.</param>
        /// <param name="subtract">Ctrl: the click removes. Plain and Shift both select, and resolve the same.</param>
        /// <param name="edgeWasSelected">Whether an edge was selected before the double-click began; null means none was. In vertex mode an edge counts as selected when both its ends are: Blender counts edge flags, and in vertex mode it sets them from the vertices.</param>
        /// <param name="polygonWasSelected">Whether a polygon was selected before the double-click began (face mode); null means none was.</param>
        /// <param name="continuation">Continue Past Poles (Docs/27, not Blender's): the edge loop from an inner edge goes on where Blender's stops. Null: Blender's loop. Rings, face loops, rims and non-manifold loops ignore it.</param>
        public static LoopClickResult Resolve(PolygonMesh mesh, int edge, bool ring, bool faceMode, bool subtract,
            Func<int, bool> edgeWasSelected, Func<int, bool> polygonWasSelected, LoopContinuation continuation = null)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            mesh.CheckEdge(edge, nameof(edge));
            bool target = !subtract;
            int polygons = mesh.EdgePolygonCount(edge);

            if (faceMode)
            {
                if (polygons == 2) return new LoopClickResult(LoopWalkKind.FaceLoop, null, FaceLoopWalk.Walk(mesh, edge), false);
                if (polygons > 2) return new LoopClickResult(LoopWalkKind.None, null, null, false);

                // OUR ADDITION (decision D1): Blender's face loop selects nothing from an open edge.
                // We select the polygons along the open-edge loop instead (a hem's row of polygons),
                // with the same click-again cycling as in edge mode, measured on polygons.
                int[] loopPolygons = PolygonsBeside(mesh, EdgeLoopWalk.OpenLoop(mesh, edge));
                if (AllInState(loopPolygons, polygonWasSelected, target))
                {
                    int[] wholePolygons = PolygonsBeside(mesh, BoundaryWalk.Walk(mesh, edge));
                    if (!AllInState(wholePolygons, polygonWasSelected, target))
                        return new LoopClickResult(LoopWalkKind.WholeBoundaryPolygons, null, wholePolygons, true);
                }
                return new LoopClickResult(LoopWalkKind.OpenEdgeLoopPolygons, null, loopPolygons, false);
            }

            if (ring) return new LoopClickResult(LoopWalkKind.EdgeRing, EdgeRingWalk.Walk(mesh, edge), null, false);
            if (polygons > 2) return new LoopClickResult(LoopWalkKind.NonManifoldLoop, EdgeLoopWalk.NonManifoldLoop(mesh, edge), null, false);
            if (polygons == 2) return new LoopClickResult(LoopWalkKind.EdgeLoop, EdgeLoopWalk.InnerLoop(mesh, edge, continuation), null, false);

            int[] loop = EdgeLoopWalk.OpenLoop(mesh, edge);
            if (AllInState(loop, edgeWasSelected, target))
            {
                int[] whole = BoundaryWalk.Walk(mesh, edge);
                if (!AllInState(whole, edgeWasSelected, target))
                    return new LoopClickResult(LoopWalkKind.WholeBoundary, whole, null, true);
            }
            return new LoopClickResult(LoopWalkKind.OpenEdgeLoop, loop, null, false);
        }

        static bool AllInState(int[] elements, Func<int, bool> wasSelected, bool target)
        {
            foreach (int element in elements)
                if ((wasSelected != null && wasSelected(element)) != target) return false;
            return true;
        }

        /// <summary>The polygon of each open edge, each once, in the edges' order.</summary>
        static int[] PolygonsBeside(PolygonMesh mesh, int[] openEdges)
        {
            var seen = new HashSet<int>();
            var result = new List<int>(openEdges.Length);
            foreach (int edge in openEdges)
                for (int i = 0; i < mesh.EdgePolygonCount(edge); i++)
                {
                    int polygon = mesh.EdgePolygon(edge, i);
                    if (seen.Add(polygon)) result.Add(polygon);
                }
            return result.ToArray();
        }
    }
}
