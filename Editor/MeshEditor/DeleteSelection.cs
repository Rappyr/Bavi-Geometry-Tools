using System;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// WHICH FACES A DELETE REMOVES (Docs/24, "Delete"), read from the selection as Blender reads
    /// it. Pure: the session's topology, its faces and the selection in, one flag per session
    /// triangle out. A face is a polygon where the mesh's polygons are known, otherwise a triangle,
    /// and it always goes whole: deleting a quad's corner deletes the quad.
    ///
    /// The selection a Delete reads depends on the select mode, because the session keeps the
    /// primary set of its mode and flushes the others from it (Docs/23):
    ///
    /// | Select mode | Selected edges | Selected faces |
    /// |---|---|---|
    /// | Vertex | An edge whose two ends are selected | A face whose corners are all selected |
    /// | Edge | The selected edges | A face whose sides are all selected |
    /// | Face | The sides of the selected faces | The selected faces |
    ///
    /// The vertex set is always the flushed one, so Delete Vertices reads it in every mode. A
    /// diagonal (an edge inside a polygon) is never a selected edge: Blender has no such edge.
    /// </summary>
    internal static class DeleteSelection
    {
        /// <summary>
        /// The session triangles <paramref name="kind"/> removes, whole faces.
        /// <paramref name="vertexSelected"/> has one flag per welded vertex (the flushed set);
        /// <paramref name="edgeSelected"/> is read in edge and face mode only, and
        /// <paramref name="triangleSelected"/> in face mode only. <paramref name="faces"/> null: each
        /// triangle is a face.
        /// </summary>
        public static bool[] Triangles(DeleteKind kind, ElementMode mode, SurfaceTopology topology, SessionFaces faces,
            bool[] vertexSelected, Func<int, bool> edgeSelected, Func<int, bool> triangleSelected)
        {
            if (topology == null) throw new ArgumentNullException(nameof(topology));
            if (vertexSelected == null || vertexSelected.Length != topology.WeldedCount)
                throw new ArgumentException("One flag per welded vertex.", nameof(vertexSelected));
            if (mode != ElementMode.Vertex && edgeSelected == null) throw new ArgumentNullException(nameof(edgeSelected));
            if (mode == ElementMode.Face && triangleSelected == null) throw new ArgumentNullException(nameof(triangleSelected));

            int triangles = topology.TriangleCount;
            var hit = new bool[triangles];
            int[] corner = topology.CornerVertex;
            int[] cornerEdge = topology.CornerEdge;
            switch (kind)
            {
                case DeleteKind.Vertices:
                    // A triangle with a selected corner; its face goes whole below.
                    for (int t = 0; t < triangles; t++)
                        hit[t] = vertexSelected[corner[3 * t]] || vertexSelected[corner[3 * t + 1]] || vertexSelected[corner[3 * t + 2]];
                    return WholeFaces(hit, faces, any: true);

                case DeleteKind.Edges:
                    // A triangle with a selected side; a diagonal is no side.
                    for (int t = 0; t < triangles; t++)
                        for (int k = 0; k < 3 && !hit[t]; k++)
                        {
                            int e = cornerEdge[3 * t + k];
                            hit[t] = e >= 0 && !topology.IsDiagonal(e) && EdgeSelected(e, mode, topology, vertexSelected, edgeSelected);
                        }
                    return WholeFaces(hit, faces, any: true);

                default:
                    return SelectedFaces(mode, topology, faces, vertexSelected, edgeSelected, triangleSelected);
            }
        }

        static bool EdgeSelected(int edge, ElementMode mode, SurfaceTopology topology, bool[] vertexSelected, Func<int, bool> edgeSelected)
        {
            if (mode == ElementMode.Vertex) return vertexSelected[topology.EdgeV0[edge]] && vertexSelected[topology.EdgeV1[edge]];
            return edgeSelected(edge);
        }

        /// <summary>The selected faces by the mode's rule (the class summary's table).</summary>
        static bool[] SelectedFaces(ElementMode mode, SurfaceTopology topology, SessionFaces faces,
            bool[] vertexSelected, Func<int, bool> edgeSelected, Func<int, bool> triangleSelected)
        {
            int triangles = topology.TriangleCount;
            var hit = new bool[triangles];
            int[] corner = topology.CornerVertex;
            int[] cornerEdge = topology.CornerEdge;
            if (mode == ElementMode.Face)
            {
                for (int t = 0; t < triangles; t++) hit[t] = triangleSelected(t);
                return WholeFaces(hit, faces, any: true);
            }
            if (mode == ElementMode.Vertex)
            {
                // Every corner of every triangle of the face selected.
                for (int t = 0; t < triangles; t++)
                    hit[t] = vertexSelected[corner[3 * t]] && vertexSelected[corner[3 * t + 1]] && vertexSelected[corner[3 * t + 2]];
                return WholeFaces(hit, faces, any: false);
            }
            // Edge mode: every side of the face selected, and the face has a side (a triangle
            // whose sides all collapsed in the weld has none and is never selected this way).
            var sideSeen = new bool[triangles];
            for (int t = 0; t < triangles; t++)
            {
                bool all = true;
                for (int k = 0; k < 3; k++)
                {
                    int e = cornerEdge[3 * t + k];
                    if (e < 0 || topology.IsDiagonal(e)) continue;
                    sideSeen[t] = true;
                    if (!edgeSelected(e)) all = false;
                }
                hit[t] = all;
            }
            bool[] whole = WholeFaces(hit, faces, any: false);
            // A face with no side at all is not selected.
            if (faces == null)
            {
                for (int t = 0; t < triangles; t++) whole[t] &= sideSeen[t];
                return whole;
            }
            for (int f = 0; f < faces.FaceCount; f++)
            {
                int start = faces.FaceTriangleStart(f), end = faces.FaceTriangleEnd(f);
                bool anySide = false;
                for (int i = start; i < end && !anySide; i++) anySide = sideSeen[faces.FaceTriangleAt(i)];
                if (!anySide) for (int i = start; i < end; i++) whole[faces.FaceTriangleAt(i)] = false;
            }
            return whole;
        }

        /// <summary>
        /// Per face: with <paramref name="any"/>, the whole face when any of its triangles is hit;
        /// otherwise the whole face only when all of them are.
        /// </summary>
        static bool[] WholeFaces(bool[] hit, SessionFaces faces, bool any)
        {
            if (faces == null) return hit;
            var whole = new bool[hit.Length];
            for (int f = 0; f < faces.FaceCount; f++)
            {
                int start = faces.FaceTriangleStart(f), end = faces.FaceTriangleEnd(f);
                if (end == start) continue;
                bool result = !any;
                for (int i = start; i < end; i++)
                {
                    bool h = hit[faces.FaceTriangleAt(i)];
                    if (any && h) { result = true; break; }
                    if (!any && !h) { result = false; break; }
                }
                if (result) for (int i = start; i < end; i++) whole[faces.FaceTriangleAt(i)] = true;
            }
            return whole;
        }
    }
}
