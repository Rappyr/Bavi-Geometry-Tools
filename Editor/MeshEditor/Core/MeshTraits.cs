using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// WHAT THE SELECT-BY-TRAIT COMMANDS READ (Docs/26): per edge, per face and per vertex, from the
    /// session's edge table (<see cref="SurfaceTopology"/>) and the meshes' own data. Pure functions;
    /// the session gathers the inputs (<c>MeshEditorSession.SelectBy</c>).
    ///
    /// A Unity mesh keeps no seam or sharp marks. It keeps what they left: a vertex is split where its
    /// UVs or its normals differ between faces. So an edge is a seam when the faces on its two sides
    /// use different UV0 at either end, and hard when they use different normals there.
    ///
    /// | Edge trait | True when | Blender's |
    /// |---|---|---|
    /// | <see cref="Seam"/> | The two faces' UV0 differ at either end | A seam mark (a UV-island border) |
    /// | <see cref="Hard"/> | The two faces' normals differ at either end | A sharp mark (split normals) |
    /// | <see cref="MaterialBorder"/> | The two faces use different material slots | Delimit by Material |
    ///
    /// An edge with one face (a border) has none of them. A diagonal (an edge inside one polygon) has
    /// none either. A FACE is a polygon where the mesh's polygons are known, otherwise a triangle;
    /// <c>faceOfTriangle</c> says which.
    ///
    /// DOUBLED SHELLS. The edge table pairs the two shells of double-sided cloth apart (each shell's
    /// edge has its two faces), as Blender sees them: two shells at one place are separate vertices
    /// there. So they are manifold here too. What stays non-manifold is what Blender would call so: a
    /// border, a third face on an edge (a fin), two faces wound opposite ways.
    /// </summary>
    internal static class MeshTraits
    {
        public const byte Seam = 1, Hard = 2, MaterialBorder = 4;

        /// <summary>Two values differ by more than float noise.</summary>
        const float UvTolerance = 1e-6f, NormalTolerance = 1e-6f;

        /// <summary>
        /// The two corners of the twin triangle at the edge of corner <paramref name="c"/>: the one at
        /// c's own vertex and the one at the next vertex. -1, -1 on a border.
        /// </summary>
        public static (int atStart, int atEnd) TwinCorners(SurfaceTopology topology, int c)
        {
            int tc = topology.Twin[c];
            if (tc < 0) return (-1, -1);
            int[] v = topology.CornerVertex;
            // A twin runs the other way, or (a flipped pair) the same way.
            return v[tc] == v[c] ? (tc, SurfaceTopology.Next(tc)) : (SurfaceTopology.Next(tc), tc);
        }

        /// <summary>
        /// Seam, Hard and MaterialBorder per edge. <paramref name="uv"/> and <paramref name="normals"/>
        /// are per split vertex (null, or a null entry range, for a mesh without them: no seams or hard
        /// edges there); <paramref name="triangleSlot"/> per triangle.
        /// </summary>
        public static byte[] EdgeTraits(SurfaceTopology topology, int[] splitTriangles, int[] faceOfTriangle,
            Vector2[] uv, bool[] hasUv, Vector3[] normals, bool[] hasNormals, int[] triangleSlot, int[] ownerOfTriangle)
        {
            var traits = new byte[topology.EdgeCount];
            for (int e = 0; e < topology.EdgeCount; e++)
            {
                int c = topology.EdgeCorner[e];
                var (ta, tb) = TwinCorners(topology, c);
                if (ta < 0) continue;
                int t0 = c / 3, t1 = ta / 3;
                if (faceOfTriangle[t0] == faceOfTriangle[t1]) continue;   // a diagonal
                int owner = ownerOfTriangle[t0];
                int a0 = splitTriangles[c], b0 = splitTriangles[SurfaceTopology.Next(c)];
                int a1 = splitTriangles[ta], b1 = splitTriangles[tb];
                byte flags = 0;
                if (uv != null && hasUv[owner] && (Differ(uv, a0, a1) || Differ(uv, b0, b1))) flags |= Seam;
                if (normals != null && hasNormals[owner] && (Differ(normals, a0, a1) || Differ(normals, b0, b1))) flags |= Hard;
                if (triangleSlot != null && triangleSlot[t0] != triangleSlot[t1]) flags |= MaterialBorder;
                traits[e] = flags;
            }
            return traits;
        }

        static bool Differ(Vector2[] values, int a, int b) => a != b && (values[a] - values[b]).sqrMagnitude > UvTolerance * UvTolerance;
        static bool Differ(Vector3[] values, int a, int b) => a != b && (values[a] - values[b]).sqrMagnitude > NormalTolerance * NormalTolerance;

        /// <summary>
        /// Each face's normal, from the welded positions: the sum of its triangles' cross products,
        /// which for a polygon is its Newell normal whatever the triangulation. Unit length; zero for
        /// a face with no area.
        /// </summary>
        public static Vector3[] FaceNormals(SurfaceTopology topology, Vector3[] welded, int[] faceOfTriangle, int faceCount)
        {
            var normals = new Vector3[faceCount];
            int[] v = topology.CornerVertex;
            for (int t = 0; t < topology.TriangleCount; t++)
            {
                Vector3 a = welded[v[3 * t]], b = welded[v[3 * t + 1]], d = welded[v[3 * t + 2]];
                normals[faceOfTriangle[t]] += Vector3.Cross(b - a, d - a);
            }
            for (int f = 0; f < faceCount; f++)
            {
                float m = normals[f].magnitude;
                normals[f] = m > 1e-20f ? normals[f] / m : Vector3.zero;
            }
            return normals;
        }

        /// <summary>
        /// The angle in degrees between the faces on an edge's two sides (0: flat; 180: folded back), as
        /// Blender's Select Sharp Edges measures it; NaN for a border, a diagonal or a face with no area.
        /// </summary>
        public static float EdgeAngle(SurfaceTopology topology, int edge, int[] faceOfTriangle, Vector3[] faceNormals)
        {
            int c = topology.EdgeCorner[edge];
            int tc = topology.Twin[c];
            if (tc < 0) return float.NaN;
            int f0 = faceOfTriangle[c / 3], f1 = faceOfTriangle[tc / 3];
            if (f0 == f1) return float.NaN;
            Vector3 n0 = faceNormals[f0], n1 = faceNormals[f1];
            if (n0 == Vector3.zero || n1 == Vector3.zero) return float.NaN;
            return Mathf.Acos(Mathf.Clamp(Vector3.Dot(n0, n1), -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>The number of sides of each face: a polygon of n sides has n − 2 triangles.</summary>
        public static int[] FaceSides(int[] faceOfTriangle, int faceCount)
        {
            var sides = new int[faceCount];
            foreach (int f in faceOfTriangle) sides[f]++;
            for (int f = 0; f < faceCount; f++) sides[f] += 2;
            return sides;
        }

        /// <summary>
        /// THE NON-MANIFOLD EDGES, by Blender's kinds (Select All by Trait > Non Manifold). A paired
        /// doubled shell is manifold (the class summary).
        /// </summary>
        public static bool IsBoundary(SurfaceTopology topology, int edge)
            => (topology.EdgeFlags[edge] & (SurfaceTopology.EdgeBoundary | SurfaceTopology.EdgeNonManifold)) == SurfaceTopology.EdgeBoundary;

        /// <summary>A third face on an edge (a fin): the part of a welded pair left unpaired.</summary>
        public static bool IsMultipleFaces(SurfaceTopology topology, int edge)
            => (topology.EdgeFlags[edge] & (SurfaceTopology.EdgeBoundary | SurfaceTopology.EdgeNonManifold))
               == (SurfaceTopology.EdgeBoundary | SurfaceTopology.EdgeNonManifold);

        /// <summary>Two faces wound opposite ways along the edge (their normals face apart).</summary>
        public static bool IsNonContiguous(SurfaceTopology topology, int edge)
            => (topology.EdgeFlags[edge] & SurfaceTopology.EdgeFlippedPair) != 0;

        /// <summary>
        /// Non-manifold vertices (Blender's Non Manifold > Vertices), the kinds that can be told here:
        /// a vertex no face uses, and a vertex on a fin (<see cref="IsMultipleFaces"/>). Blender also
        /// counts a vertex where faces meet only at that point (a pinch). Not here: the weld joins the
        /// two shells of double-sided cloth at every point, so every point of such cloth would count,
        /// where Blender sees two separate vertices.
        /// </summary>
        public static List<int> NonManifoldVertices(SurfaceTopology topology, int weldedCount)
        {
            var used = new bool[weldedCount];
            foreach (int w in topology.CornerVertex) used[w] = true;
            var result = new HashSet<int>();
            for (int w = 0; w < weldedCount; w++) if (!used[w]) result.Add(w);
            for (int e = 0; e < topology.EdgeCount; e++)
                if (IsMultipleFaces(topology, e)) { result.Add(topology.EdgeV0[e]); result.Add(topology.EdgeV1[e]); }
            var list = new List<int>(result);
            list.Sort();
            return list;
        }

        /// <summary>Vertices no face uses (Loose Geometry in vertex mode).</summary>
        public static List<int> LooseVertices(SurfaceTopology topology, int weldedCount)
        {
            var used = new bool[weldedCount];
            foreach (int w in topology.CornerVertex) used[w] = true;
            var list = new List<int>();
            for (int w = 0; w < weldedCount; w++) if (!used[w]) list.Add(w);
            return list;
        }
    }
}
