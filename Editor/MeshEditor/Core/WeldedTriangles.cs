using System;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// The mesh's triangles by welded vertex (2.0.87, D-b): each triangle as three welded corners,
    /// and for each welded vertex the triangles it is a corner of. The walk that measures distance
    /// across faces (FootprintMeasure.WalkAcrossFaces) reads it; the welded adjacency gives edges
    /// only. A triangle whose corners weld to fewer than three vertices has no area and is left out.
    /// Not used by a tool since 2.0.89 (ROADMAP, "Remove the unused surface walks"). Built by the caller: the triangles and the
    /// weld do not change during the data's life.
    /// </summary>
    internal sealed class WeldedTriangles
    {
        /// <summary>Three welded corners per triangle.</summary>
        internal int[] Corners;

        /// <summary>Per welded vertex v, its triangles are Faces[Offsets[v] .. Offsets[v + 1]) (triangle numbers into Corners / 3).</summary>
        internal int[] Offsets, Faces;

        internal static WeldedTriangles Build(int[] triangles, int[] originalToWelded, int weldedCount)
        {
            int count = triangles.Length / 3;
            var corners = new int[count * 3];
            var offsets = new int[weldedCount + 1];
            int kept = 0;
            for (int t = 0; t < count; t++)
            {
                int a = originalToWelded[triangles[3 * t]], b = originalToWelded[triangles[3 * t + 1]], c = originalToWelded[triangles[3 * t + 2]];
                if (a == b || b == c || a == c) continue;
                corners[3 * kept] = a;
                corners[3 * kept + 1] = b;
                corners[3 * kept + 2] = c;
                offsets[a + 1]++;
                offsets[b + 1]++;
                offsets[c + 1]++;
                kept++;
            }
            Array.Resize(ref corners, kept * 3);
            for (int v = 0; v < weldedCount; v++) offsets[v + 1] += offsets[v];
            var faces = new int[offsets[weldedCount]];
            var fill = new int[weldedCount];
            for (int t = 0; t < kept; t++)
                for (int k = 0; k < 3; k++)
                {
                    int v = corners[3 * t + k];
                    faces[offsets[v] + fill[v]++] = t;
                }
            return new WeldedTriangles { Corners = corners, Offsets = offsets, Faces = faces };
        }
    }
}
