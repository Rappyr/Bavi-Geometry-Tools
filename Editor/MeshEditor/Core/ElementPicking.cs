using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// PICKING EDGES AND FACES on the screen (Docs/23, step M3). Pure functions over the picture's
    /// positions projected once (<see cref="ProjectAll"/>), the session's topology, and two
    /// questions the caller answers: may this element be selected (the mesh's Editable box, the
    /// material limit) and can the camera see this point (null in X-ray). The session answers the
    /// second with a raycast of the picture (MeshEditorSession.Elements.cs), the rule vertex
    /// picking uses, so what is drawn, what is pickable and what is hidden agree.
    ///
    /// | Element | Click | Box | Circle |
    /// |---|---|---|---|
    /// | Edge | Nearest within <see cref="EdgePickPixels"/>; the nearest one the camera sees wins | Both ends inside and seen | Passes through the circle, its nearest point seen |
    /// | Face (triangle) | The triangle under the cursor (the caller raycasts) | Centre inside and seen | Centre inside and seen |
    /// </summary>
    internal static class ElementPicking
    {
        internal const float EdgePickPixels = 12f;

        /// <summary>Project every welded vertex; <paramref name="front"/> is false for one behind the camera.</summary>
        internal static void ProjectAll(Vector3[] world, in ScreenProjection projection, ref Vector2[] gui, ref bool[] front)
        {
            int n = world.Length;
            if (gui == null || gui.Length < n) gui = new Vector2[n];
            if (front == null || front.Length < n) front = new bool[n];
            for (int w = 0; w < n; w++) front[w] = projection.TryProject(world[w], out gui[w]);
        }

        /// <summary>
        /// The edge nearest <paramref name="cursor"/>, within <paramref name="radius"/>, whose
        /// nearest point the camera sees (any, when <paramref name="visible"/> is null); -1 for none.
        /// </summary>
        internal static int NearestEdge(SurfaceTopology topology, Vector3[] world, Vector2[] gui, bool[] front,
            Vector2 cursor, float radius, Func<int, bool> eligible, Func<Vector3, bool> visible)
        {
            var candidates = new List<(float distance, int edge, float along)>();
            int[] v0 = topology.EdgeV0, v1 = topology.EdgeV1;
            for (int e = 0; e < topology.EdgeCount; e++)
            {
                int a = v0[e], b = v1[e];
                if (!front[a] || !front[b]) continue;
                Vector2 pa = gui[a], pb = gui[b];
                if (Mathf.Min(pa.x, pb.x) > cursor.x + radius || Mathf.Max(pa.x, pb.x) < cursor.x - radius
                    || Mathf.Min(pa.y, pb.y) > cursor.y + radius || Mathf.Max(pa.y, pb.y) < cursor.y - radius) continue;
                float d = SegmentDistance(cursor, pa, pb, out float along);
                if (d <= radius && (eligible == null || eligible(e))) candidates.Add((d, e, along));
            }
            candidates.Sort((x, y) => x.distance != y.distance ? x.distance.CompareTo(y.distance) : x.edge.CompareTo(y.edge));
            foreach (var (_, e, along) in candidates)
                if (visible == null || visible(Vector3.Lerp(world[v0[e]], world[v1[e]], along))) return e;
            return -1;
        }

        /// <summary>Edges with both ends inside <paramref name="rect"/> and seen (<paramref name="vertexSeen"/> null in X-ray).</summary>
        internal static List<int> EdgesInRect(SurfaceTopology topology, Vector2[] gui, bool[] front, Rect rect,
            Func<int, bool> eligible, Func<int, bool> vertexSeen)
        {
            var result = new List<int>();
            int[] v0 = topology.EdgeV0, v1 = topology.EdgeV1;
            for (int e = 0; e < topology.EdgeCount; e++)
            {
                int a = v0[e], b = v1[e];
                if (!front[a] || !front[b] || !rect.Contains(gui[a]) || !rect.Contains(gui[b])) continue;
                if (eligible != null && !eligible(e)) continue;
                if (vertexSeen != null && (!vertexSeen(a) || !vertexSeen(b))) continue;
                result.Add(e);
            }
            return result;
        }

        /// <summary>Edges that pass through the circle and whose nearest point to its centre is seen.</summary>
        internal static List<int> EdgesInCircle(SurfaceTopology topology, Vector3[] world, Vector2[] gui, bool[] front,
            Vector2 centre, float radius, Func<int, bool> eligible, Func<Vector3, bool> visible)
        {
            var result = new List<int>();
            int[] v0 = topology.EdgeV0, v1 = topology.EdgeV1;
            for (int e = 0; e < topology.EdgeCount; e++)
            {
                int a = v0[e], b = v1[e];
                if (!front[a] || !front[b]) continue;
                Vector2 pa = gui[a], pb = gui[b];
                if (Mathf.Min(pa.x, pb.x) > centre.x + radius || Mathf.Max(pa.x, pb.x) < centre.x - radius
                    || Mathf.Min(pa.y, pb.y) > centre.y + radius || Mathf.Max(pa.y, pb.y) < centre.y - radius) continue;
                if (SegmentDistance(centre, pa, pb, out float along) > radius) continue;
                if (eligible != null && !eligible(e)) continue;
                if (visible != null && !visible(Vector3.Lerp(world[a], world[b], along))) continue;
                result.Add(e);
            }
            return result;
        }

        /// <summary>The world centre of a triangle of the picture.</summary>
        internal static Vector3 TriangleCentre(SurfaceTopology topology, Vector3[] world, int triangle)
        {
            int[] corner = topology.CornerVertex;
            int c = triangle * 3;
            return (world[corner[c]] + world[corner[c + 1]] + world[corner[c + 2]]) / 3f;
        }

        /// <summary>Triangles whose centre is inside <paramref name="rect"/>, or the circle when <paramref name="radius"/> is positive, and seen.</summary>
        internal static List<int> TrianglesInShape(SurfaceTopology topology, Vector3[] world, Vector2[] gui, bool[] front,
            in ScreenProjection projection, Rect rect, Vector2 centre, float radius, Func<int, bool> eligible, Func<int, bool> triangleSeen)
        {
            var result = new List<int>();
            int[] corner = topology.CornerVertex;
            bool circle = radius > 0f;
            float radiusSq = radius * radius;
            for (int t = 0; t < topology.TriangleCount; t++)
            {
                int c = t * 3, a = corner[c], b = corner[c + 1], d = corner[c + 2];
                if (!front[a] || !front[b] || !front[d]) continue;
                // A cheap reject on the corners' box before the centre is projected.
                Vector2 pa = gui[a], pb = gui[b], pd = gui[d];
                float minX = Mathf.Min(pa.x, Mathf.Min(pb.x, pd.x)), maxX = Mathf.Max(pa.x, Mathf.Max(pb.x, pd.x));
                float minY = Mathf.Min(pa.y, Mathf.Min(pb.y, pd.y)), maxY = Mathf.Max(pa.y, Mathf.Max(pb.y, pd.y));
                if (circle ? (minX > centre.x + radius || maxX < centre.x - radius || minY > centre.y + radius || maxY < centre.y - radius)
                           : (minX > rect.xMax || maxX < rect.xMin || minY > rect.yMax || maxY < rect.yMin)) continue;
                if (!projection.TryProject(TriangleCentre(topology, world, t), out Vector2 centreGui)) continue;
                if (circle ? (centreGui - centre).sqrMagnitude > radiusSq : !rect.Contains(centreGui)) continue;
                if (eligible != null && !eligible(t)) continue;
                if (triangleSeen != null && !triangleSeen(t)) continue;
                result.Add(t);
            }
            return result;
        }

        /// <summary>
        /// The world centre of a face of the picture: the mean of its corners, Blender's median
        /// centre. A quad's centre lies on neither of its triangles' centres.
        /// </summary>
        internal static Vector3 FaceCentre(SessionFaces faces, SurfaceTopology topology, Vector3[] world, int face, List<int> scratch)
        {
            int[] corner = topology.CornerVertex;
            scratch.Clear();
            Vector3 sum = Vector3.zero;
            for (int i = faces.FaceTriangleStart(face); i < faces.FaceTriangleEnd(face); i++)
            {
                int c = faces.FaceTriangleAt(i) * 3;
                for (int k = 0; k < 3; k++)
                {
                    int v = corner[c + k];
                    if (scratch.Contains(v)) continue;
                    scratch.Add(v);
                    sum += world[v];
                }
            }
            return scratch.Count > 0 ? sum / scratch.Count : Vector3.zero;
        }

        /// <summary>
        /// Faces (polygons where known, Docs/25) whose centre is inside <paramref name="rect"/>, or the
        /// circle when <paramref name="radius"/> is positive, and seen: Blender's face-centre rule.
        /// Returns one triangle of each face; selecting it selects the face.
        /// </summary>
        internal static List<int> FacesInShape(SessionFaces faces, SurfaceTopology topology, Vector3[] world, Vector2[] gui, bool[] front,
            in ScreenProjection projection, Rect rect, Vector2 centre, float radius, Func<int, bool> eligible, Func<int, Vector3, bool> faceSeen)
        {
            var result = new List<int>();
            var scratch = new List<int>(8);
            int[] corner = topology.CornerVertex;
            bool circle = radius > 0f;
            float radiusSq = radius * radius;
            for (int f = 0; f < faces.FaceCount; f++)
            {
                int start = faces.FaceTriangleStart(f), end = faces.FaceTriangleEnd(f);
                if (end == start) continue;
                bool allFront = true;
                float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
                for (int i = start; i < end && allFront; i++)
                {
                    int c = faces.FaceTriangleAt(i) * 3;
                    for (int k = 0; k < 3; k++)
                    {
                        int v = corner[c + k];
                        if (!front[v]) { allFront = false; break; }
                        Vector2 p = gui[v];
                        if (p.x < minX) minX = p.x; if (p.x > maxX) maxX = p.x;
                        if (p.y < minY) minY = p.y; if (p.y > maxY) maxY = p.y;
                    }
                }
                if (!allFront) continue;
                if (circle ? (minX > centre.x + radius || maxX < centre.x - radius || minY > centre.y + radius || maxY < centre.y - radius)
                           : (minX > rect.xMax || maxX < rect.xMin || minY > rect.yMax || maxY < rect.yMin)) continue;
                Vector3 faceCentre = FaceCentre(faces, topology, world, f, scratch);
                if (!projection.TryProject(faceCentre, out Vector2 centreGui)) continue;
                if (circle ? (centreGui - centre).sqrMagnitude > radiusSq : !rect.Contains(centreGui)) continue;
                int representative = faces.FaceTriangleAt(start);
                if (eligible != null && !eligible(representative)) continue;
                if (faceSeen != null && !faceSeen(f, faceCentre)) continue;
                result.Add(representative);
            }
            return result;
        }

        /// <summary>Distance from <paramref name="p"/> to the segment from <paramref name="a"/> to <paramref name="b"/>; <paramref name="along"/> is where the nearest point lies (0 at a, 1 at b).</summary>
        internal static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b, out float along)
        {
            Vector2 ab = b - a;
            float lengthSq = ab.sqrMagnitude;
            along = lengthSq > 1e-12f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / lengthSq) : 0f;
            return (a + ab * along - p).magnitude;
        }
    }
}
