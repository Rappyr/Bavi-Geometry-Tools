using System;
using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// BLENDER 4.3'S FACE LOOP over a <see cref="PolygonMesh"/> (Docs/25's rules, 4.4): the strip of
    /// quads the clicked edge crosses. Written from the rules tables, not from Blender's code; its
    /// quirks are copied on purpose (decision D2), because they follow from the walk itself.
    ///
    /// | Rule | Behaviour |
    /// |---|---|
    /// | FL1 | Only an inner edge starts a face loop. An open or non-manifold edge gives nothing. |
    /// | FL2 | The walk starts in the clicked edge's newest polygon (RO1). Each step first tries the polygon across the edge the current polygon was entered by, then the current polygon's side two corners on from it, in the file's corner order (RO2). The polygon reached is entered only if it is a quad, the side crossed is inner, and it was not already entered through an edge already used. |
    /// | FL2 | The walk runs to one end of the strip, then starts again there and runs back over everything to the other end. The result is that second run. |
    /// | FL3 | So when the walk cannot leave the newest polygon at all, that polygon alone is the result even when it is not a quad (LS-111). When the newest polygon is not a quad but the walk leaves it, it is not in the result (LS-22, LS-38). |
    /// | FL4 | A polygon counts as taken only together with an edge already used to enter one, so a closed strip ends where it began. |
    ///
    /// The face loop is the same with the loop key and the ring key (FL5); <see cref="LoopClick"/>
    /// sends both here. Results are polygon ids in the order of the second run, each once.
    /// </summary>
    public static class FaceLoopWalk
    {
        public static int[] Walk(PolygonMesh mesh, int edge)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            mesh.CheckEdge(edge, nameof(edge));
            if (!mesh.IsInnerEdge(edge)) return Array.Empty<int>();

            // A state is the corner whose side the walk entered its polygon by.
            var enteredPolygons = new HashSet<int>();
            var enteredEdges = new HashSet<int>();

            // First run: from the newest polygon to one end. Only the polygon counts as entered;
            // the clicked edge was not crossed to get there.
            int state = mesh.EdgeCorner(edge, 0);
            enteredPolygons.Add(mesh.CornerPolygon(state));
            for (int next = Step(mesh, state, enteredPolygons, enteredEdges); next >= 0; next = Step(mesh, state, enteredPolygons, enteredEdges))
                state = next;

            // Second run: from that end back over everything to the other end.
            enteredPolygons.Clear();
            enteredEdges.Clear();
            enteredPolygons.Add(mesh.CornerPolygon(state));
            enteredEdges.Add(mesh.CornerEdge(state));
            var result = new List<int> { mesh.CornerPolygon(state) };
            var inResult = new HashSet<int> { mesh.CornerPolygon(state) };
            for (int next = Step(mesh, state, enteredPolygons, enteredEdges); next >= 0; next = Step(mesh, state, enteredPolygons, enteredEdges))
            {
                state = next;
                if (inResult.Add(mesh.CornerPolygon(state))) result.Add(mesh.CornerPolygon(state));
            }
            return result.ToArray();
        }

        /// <summary>
        /// One step from the polygon entered by <paramref name="corner"/>'s side: across that side
        /// first, then across the side two corners on. Returns the corner of the side the next
        /// polygon is entered by (and marks it), or -1 at the end of the strip.
        /// </summary>
        static int Step(PolygonMesh mesh, int corner, HashSet<int> enteredPolygons, HashSet<int> enteredEdges)
        {
            int across = mesh.CornerAcross(corner);
            if (across >= 0 && TryEnter(mesh, across, enteredPolygons, enteredEdges)) return across;
            int onward = mesh.CornerAcross(mesh.NextCorner(mesh.NextCorner(corner)));
            if (onward >= 0 && TryEnter(mesh, onward, enteredPolygons, enteredEdges)) return onward;
            return -1;
        }

        /// <summary>Enter <paramref name="corner"/>'s polygon by its side, if it is a quad not already entered through an edge already used.</summary>
        static bool TryEnter(PolygonMesh mesh, int corner, HashSet<int> enteredPolygons, HashSet<int> enteredEdges)
        {
            int polygon = mesh.CornerPolygon(corner);
            int edge = mesh.CornerEdge(corner);
            if (mesh.PolygonSize(polygon) != 4) return false;
            if (enteredPolygons.Contains(polygon) && enteredEdges.Contains(edge)) return false;
            enteredPolygons.Add(polygon);
            enteredEdges.Add(edge);
            return true;
        }
    }
}
