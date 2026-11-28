using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE VIEWERS' DRAWN MESHES (2.1.0, thirteenth round: moved unchanged from Advanced Shape Transfer's viewer, so Weight
    /// Transfer's viewer draws the same way). A drawn copy of a mesh from welded positions and colours, with the clipping
    /// as a second submesh and the wireframe as a third; and a mesh's edges, made once per triangle list.
    /// </summary>
    public static class PreviewMeshes
    {
        static readonly Dictionary<int[], int[]> WireEdges = new Dictionary<int[], int[]>();

        /// <summary>
        /// A drawn copy (split vertices, so the mesh's own triangles draw it): the welded positions spread to the split
        /// vertices, coloured per welded vertex. With <paramref name="marked"/>, a second submesh holds the triangles with a
        /// vertex it marks: the clipping, drawn again faintly where something is in front of it. With
        /// <paramref name="lines"/>, a third submesh holds the edges (the wireframe).
        /// </summary>
        public static Mesh Display(Mesh display, string name, WeldMap weld, Vector3[] welded, int[] splitTriangles,
            System.Func<int, Color32> colour, System.Func<int, bool> marked, int[] lines)
        {
            if (weld == null || splitTriangles == null) return display;
            var byWeld = new Color32[welded.Length];
            for (int w = 0; w < welded.Length; w++) byWeld[w] = colour(w);
            return Display(display, name, weld, welded, splitTriangles, byWeld, marked, lines);
        }

        /// <summary>
        /// As above, with the colours already worked out, one per welded vertex (2.1.0, twentieth round: Weight Transfer's
        /// viewer works them out on every core for an outfit of 300,000 vertices).
        /// </summary>
        public static Mesh Display(Mesh display, string name, WeldMap weld, Vector3[] welded, int[] splitTriangles,
            Color32[] byWeld, System.Func<int, bool> marked, int[] lines)
        {
            if (weld == null || splitTriangles == null) return display;
            int n = weld.OriginalToWelded.Length;
            if (display == null)
            {
                display = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                display.MarkDynamic();
            }
            var positions = new Vector3[n];
            var colours = new Color32[n];
            for (int i = 0; i < n; i++)
            {
                int w = weld.OriginalToWelded[i];
                positions[i] = welded[w];
                colours[i] = byWeld[w];
            }
            if (display.vertexCount != n) display.Clear();
            display.SetVertices(positions);
            display.SetColors(colours);
            List<int> second = MarkedTriangles(weld, splitTriangles, marked);
            display.subMeshCount = lines != null || second.Count > 0 ? 2 : 1;
            display.SetTriangles(splitTriangles, 0, false);
            if (display.subMeshCount > 1) display.SetTriangles(second, 1, false);
            display.RecalculateNormals();   // before the lines: Unity reads every submesh's triangles and refuses lines
            if (lines != null)
            {
                display.subMeshCount = 3;
                display.SetIndices(lines, MeshTopology.Lines, 2, false);
            }
            display.RecalculateBounds();
            return display;
        }

        /// <summary>The triangles with a vertex <paramref name="marked"/> marks (none without it): the clipping submesh.</summary>
        static List<int> MarkedTriangles(WeldMap weld, int[] splitTriangles, System.Func<int, bool> marked)
        {
            var second = new List<int>();
            if (marked == null) return second;
            int[] toWelded = weld.OriginalToWelded;
            for (int i = 0; i + 2 < splitTriangles.Length; i += 3)
            {
                int a = splitTriangles[i], b = splitTriangles[i + 1], c = splitTriangles[i + 2];
                if (!marked(toWelded[a]) && !marked(toWelded[b]) && !marked(toWelded[c])) continue;
                second.Add(a);
                second.Add(b);
                second.Add(c);
            }
            return second;
        }

        /// <summary>
        /// The same drawn copy with new colours (one per welded vertex) and a new clipping submesh, its positions, normals,
        /// triangles and wireframe kept (2.1.0, twentieth round: a change of view or of the bone on show rebuilt every drawn
        /// mesh in full, 60 to 120 ms on an outfit of 440,000 vertices). False when the copy does not fit
        /// <paramref name="weld"/> (rebuild it with <see cref="Display(Mesh, string, WeldMap, Vector3[], int[], Color32[], System.Func{int, bool}, int[])"/>).
        /// <paramref name="colours"/> is kept by the caller between calls (made or resized here).
        /// </summary>
        public static bool Recolour(Mesh display, WeldMap weld, int[] splitTriangles, Color32[] byWeld, System.Func<int, bool> marked,
            ref Color32[] colours)
        {
            if (display == null || weld == null || splitTriangles == null || byWeld == null) return false;
            int n = weld.OriginalToWelded.Length;
            if (display.vertexCount != n) return false;
            if (colours == null || colours.Length != n) colours = new Color32[n];
            int[] toWelded = weld.OriginalToWelded;
            for (int i = 0; i < n; i++) colours[i] = byWeld[toWelded[i]];
            display.SetColors(colours);
            List<int> second = MarkedTriangles(weld, splitTriangles, marked);
            bool lines = display.subMeshCount > 2;
            if (second.Count > 0 && display.subMeshCount < 2) display.subMeshCount = 2;
            // The second submesh is empty without clipping marks; with a wireframe it stays (the lines are the third).
            if (display.subMeshCount >= 2) display.SetTriangles(second, 1, false);
            if (!lines && second.Count == 0 && display.subMeshCount == 2) display.subMeshCount = 1;
            return true;
        }

        /// <summary>
        /// The same drawn copy moved: new welded positions spread to the split vertices, with their normals, its colours and
        /// triangles kept (2.1.0, nineteenth round: an animation frame rebuilt every drawn mesh in full, colours and all, and
        /// that was most of a frame). <paramref name=positions/> and <paramref name=normals/> are kept by the caller between
        /// frames (made or resized here).
        /// </summary>
        public static void Move(Mesh display, WeldMap weld, Vector3[] welded, int[] lines, ref Vector3[] positions)
        {
            if (display == null || weld == null || welded == null) return;
            int n = weld.OriginalToWelded.Length;
            if (display.vertexCount != n) return;
            if (positions == null || positions.Length != n) positions = new Vector3[n];
            for (int i = 0; i < n; i++) positions[i] = welded[weld.OriginalToWelded[i]];
            display.SetVertices(positions);
            // Unity's normals (fast, native) refuse a line submesh: the wireframe is taken off for them and put back.
            bool wire = lines != null && display.subMeshCount > 2;
            if (wire) display.subMeshCount = 2;
            display.RecalculateNormals();
            if (wire)
            {
                display.subMeshCount = 3;
                display.SetIndices(lines, MeshTopology.Lines, 2, false);
            }
            display.RecalculateBounds();
        }

        /// <summary>
        /// A mesh's edges, once per triangle list: each welded edge once, as a pair of split vertices (a seam draws one line).
        /// </summary>
        public static int[] Edges(int[] splitTriangles, WeldMap weld)
        {
            if (splitTriangles == null || weld == null) return null;
            if (WireEdges.TryGetValue(splitTriangles, out int[] known)) return known;
            // A long's own hash is its two halves XORed: for (vertex, vertex) keys most edges collided, and the first
            // wireframe of 17 meshes took 7 s. The comparer mixes the bits.
            var seen = new HashSet<long>(MixedLong.Comparer);
            var lines = new List<int>(splitTriangles.Length);
            for (int t = 0; t + 2 < splitTriangles.Length; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = splitTriangles[t + k], b = splitTriangles[t + (k + 1) % 3];
                    int wa = weld.OriginalToWelded[a], wb = weld.OriginalToWelded[b];
                    if (wa == wb) continue;
                    long key = wa < wb ? ((long)wa << 32) | (uint)wb : ((long)wb << 32) | (uint)wa;
                    if (!seen.Add(key)) continue;
                    lines.Add(a);
                    lines.Add(b);
                }
            int[] edges = lines.ToArray();
            if (WireEdges.Count > 64) WireEdges.Clear();
            WireEdges[splitTriangles] = edges;
            return edges;
        }

        /// <summary>A long's hash with its bits mixed (Fibonacci hashing), for edge keys made of two vertex indices.</summary>
        sealed class MixedLong : IEqualityComparer<long>
        {
            public static readonly MixedLong Comparer = new MixedLong();
            public bool Equals(long x, long y) => x == y;
            public int GetHashCode(long key) => (int)(((ulong)key * 0x9E3779B97F4A7C15UL) >> 32);
        }

    }
}
