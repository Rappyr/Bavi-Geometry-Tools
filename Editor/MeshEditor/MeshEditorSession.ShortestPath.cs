using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── SHORTEST PATH (Docs/27, B): Blender 4.3's Pick Shortest Path and Select Shortest Path ──
        //
        // Ctrl+click an element that is not selected: the path from the active element to it is added
        // to the selection, and the clicked element becomes the active one (Shift+Ctrl+click: Fill
        // Region). Ctrl+click on a selected element still takes it off, as before; Blender's would take
        // the path off. Select Linked ▸ Shortest Path joins the two selected elements. The path stays
        // on one mesh, crosses only elements that may be selected, and never walks a polygon's hidden
        // diagonal. Elements here are the select mode's: welded vertices, session edges, or faces
        // (SessionFaces ids; triangles where no polygons are known).

        /// <summary>The face of a triangle (the triangle itself where no polygons are known).</summary>
        int PathFaceOf(int triangle) => Elements.Faces?.FaceOfTriangle(triangle) ?? triangle;

        /// <summary>One triangle of a face.</summary>
        int PathFaceTriangle(int face) => Elements.Faces == null ? face : Elements.Faces.FaceTriangleAt(Elements.Faces.FaceTriangleStart(face));

        int PathFaceCount => Elements.Faces?.FaceCount ?? Elements.Topology.TriangleCount;

        /// <summary>The active element of the select mode, when it is selected; -1 otherwise.</summary>
        int ActivePathElement()
        {
            Elements.Sync();
            switch (SelectMode)
            {
                case ElementMode.Vertex:
                    return Selection.ActiveVertex >= 0 && Selection.Selected.Contains(Selection.ActiveVertex) ? Selection.ActiveVertex : -1;
                case ElementMode.Edge:
                    return Elements.ActiveEdge >= 0 && Elements.IsEdgeSelected(Elements.ActiveEdge) ? Elements.ActiveEdge : -1;
                default:
                    int t = Elements.ActiveTriangle;
                    return t >= 0 && Elements.IsTriangleSelected(t) ? PathFaceOf(t) : -1;
            }
        }

        bool IsPathElementSelected(int element)
        {
            Elements.Sync();
            switch (SelectMode)
            {
                case ElementMode.Vertex: return Selection.Selected.Contains(element);
                case ElementMode.Edge: return Elements.IsEdgeSelected(element);
                default: return Elements.IsTriangleSelected(PathFaceTriangle(element));
            }
        }

        /// <summary>Up to three selected elements of the select mode (enough to tell "exactly two").</summary>
        List<int> SelectedPathElements()
        {
            Elements.Sync();
            var found = new List<int>(3);
            switch (SelectMode)
            {
                case ElementMode.Vertex:
                    foreach (int w in Selection.Selected) { found.Add(w); if (found.Count == 3) break; }
                    break;
                case ElementMode.Edge:
                    for (int e = 0; e < Elements.Topology.EdgeCount && found.Count < 3; e++)
                        if (Elements.IsEdgeSelected(e)) found.Add(e);
                    break;
                default:
                    for (int t = 0; t < Elements.Topology.TriangleCount && found.Count < 3; t++)
                        if (Elements.IsTriangleSelected(t) && !found.Contains(PathFaceOf(t))) found.Add(PathFaceOf(t));
                    break;
            }
            found.Sort();
            return found;
        }

        int OwnerOfPathElement(int element)
        {
            EditableMeshData data = EditSet.Data;
            switch (SelectMode)
            {
                case ElementMode.Vertex:
                    for (int o = 0; o + 1 < data.OwnerWeldedOffsets.Length; o++)
                        if (element < data.OwnerWeldedOffsets[o + 1]) return o;
                    return -1;
                case ElementMode.Edge:
                    return data.TriangleOwners[Elements.Topology.EdgeCorner[element] / 3];
                default:
                    return data.TriangleOwners[PathFaceTriangle(element)];
            }
        }

        string PathNoun(int n) =>
            SelectMode == ElementMode.Vertex ? Counted(n, "vertex", "vertices")
            : SelectMode == ElementMode.Edge ? Counted(n, "edge", "edges") : Counted(n, "face", "faces");

        /// <summary>
        /// Ctrl+click (Shift+Ctrl+click: <paramref name="fill"/>): the path from the active element to
        /// the one under the cursor. False when the click is not a path (nothing there, or the element
        /// is selected): the caller then does what Ctrl+click did before, taking it off.
        /// </summary>
        internal bool PickShortestPathAt(Vector2 gui, Camera camera, bool fill)
        {
            if (Elements == null) return false;
            int clicked;
            switch (SelectMode)
            {
                case ElementMode.Vertex:
                    clicked = MeshRaycast.PickVertex(gui, EditData, camera, xRay: XRayMode, useDisplay: UseDisplayPositions);
                    break;
                case ElementMode.Edge:
                {
                    PickGesture g = BeginPick(camera);
                    clicked = ElementPicking.NearestEdge(Elements.Topology, g.World, g.Gui, g.Front, gui,
                        ElementPicking.EdgePickPixels, Elements.CanSelectEdge, PointSeen(g));
                    break;
                }
                default:
                {
                    BVHHit hit = RaycastPicture(HandleUtility.GUIPointToWorldRay(gui));
                    clicked = hit.Valid && Elements.CanSelectTriangle(hit.TriangleIndex) ? PathFaceOf(hit.TriangleIndex) : -1;
                    break;
                }
            }
            if (clicked < 0 || IsPathElementSelected(clicked)) return false;
            KeyDisplay.Did(fill ? "Fill region" : "Shortest path");
            PickShortestPath(clicked, fill);
            NoteClick();
            return true;
        }

        /// <summary>The pick, once the clicked element is known (tests call this directly).</summary>
        internal string PickShortestPath(int clicked, bool fill)
        {
            int active = ActivePathElement();
            if (active < 0)
            {
                // Nothing active: the click selects the element, which becomes the start of the next path (Blender's).
                ApplyPathElements(new List<int> { clicked });
                return null;
            }
            SelectCommands.PathSelect command = SelectCommands.PickShortestPath;
            command.From = active;
            command.To = clicked;
            command.FillRegion = fill;
            return RunSelectCommand(command);
        }

        /// <summary>The command's run: Pick Shortest Path from its two elements, or Select Shortest Path between the two selected.</summary>
        internal string SelectShortestPath(SelectCommands.PathSelect command)
        {
            string label = command.Title;
            if (Elements == null) return $"{label} needs the mesh's edges";
            int from = command.From, to = command.To;
            if (!command.Picked)
            {
                List<int> chosen = SelectedPathElements();
                if (chosen.Count != 2)
                    return $"{label} joins exactly two selected {(SelectMode == ElementMode.Vertex ? "vertices" : SelectMode == ElementMode.Edge ? "edges" : "faces")}; Ctrl+click draws a path from the active one";
                int active = ActivePathElement();
                from = chosen.Contains(active) ? active : chosen[0];
                to = from == chosen[0] ? chosen[1] : chosen[0];
            }
            int owner = OwnerOfPathElement(from);
            if (owner < 0 || owner != OwnerOfPathElement(to)) return $"{label}: the two are on different meshes";

            PathGraph graph = BuildPathGraph(owner, command.FaceStepping, command.AvoidCreases > 0f);
            List<int> nodes;
            if (command.FillRegion)
            {
                nodes = ShortestPath.Region(graph, from, to);
                if (nodes == null) return $"{label}: nothing joins the two";
                nodes.Remove(to);
                nodes.Add(to);
            }
            else
            {
                int[] path = ShortestPath.Find(graph, from, to, command.TopologyDistance, command.PreferStraight, command.AvoidCreases);
                if (path == null) return $"{label}: nothing joins the two";
                nodes = Checker(path, command.Deselected, command.Selected, command.Offset);
            }
            ApplyPathElements(nodes);
            return $"{label}: {PathNoun(nodes.Count)}{(command.FillRegion ? " in the region" : "")}";
        }

        /// <summary>
        /// Blender's Checker Deselect on a path: along it from the start, a repeating run of
        /// <paramref name="selected"/> kept then <paramref name="deselected"/> left out, shifted by
        /// <paramref name="offset"/>. The start stays selected with no offset, as Blender's active does.
        /// </summary>
        static List<int> Checker(int[] path, int deselected, int selected, int offset)
        {
            var kept = new List<int>(path);
            if (deselected <= 0) return kept;
            kept.Clear();
            selected = Mathf.Max(1, selected);
            int period = deselected + selected;
            for (int i = 0; i < path.Length; i++)
                if (((i + offset) % period + period) % period < selected) kept.Add(path[i]);
            return kept;
        }

        /// <summary>Add the elements to the selection, the last one active; one undo step.</summary>
        void ApplyPathElements(List<int> elements)
        {
            switch (SelectMode)
            {
                case ElementMode.Vertex: ApplySelectResult(elements, null, null, true); break;
                case ElementMode.Edge: ApplySelectResult(null, elements, null, true); break;
                default:
                    var triangles = new List<int>(elements.Count);
                    foreach (int f in elements) triangles.Add(PathFaceTriangle(f));
                    ApplySelectResult(null, null, triangles, true);
                    break;
            }
        }

        /// <summary>
        /// One mesh's graph in the select mode (see <see cref="PathGraph"/>):
        ///
        /// | Mode | Steps | With Face Stepping (Blender's) |
        /// |---|---|---|
        /// | Vertex | Along edges | To any vertex of a face it shares |
        /// | Edge | To an edge sharing an end; from middle to middle | To any edge of a face it shares (rings too) |
        /// | Face | Across an edge; from centre to centre | To any face sharing a vertex |
        ///
        /// Hidden diagonals are never a step, and only elements that may be selected take part.
        /// </summary>
        PathGraph BuildPathGraph(int owner, bool faceStepping, bool creases)
        {
            SurfaceTopology topology = Elements.Topology;
            EditableMeshData data = EditSet.Data;
            Vector3[] welded = data.WeldedPositions;
            int first = data.OwnerTriangleOffsets[owner], end = data.OwnerTriangleOffsets[owner + 1];
            int faceCount = PathFaceCount;

            int[] faceOf = null;
            Vector3[] faceNormals = null;
            if (creases)
            {
                faceOf = new int[topology.TriangleCount];
                for (int t = 0; t < faceOf.Length; t++) faceOf[t] = PathFaceOf(t);
                faceNormals = MeshTraits.FaceNormals(topology, welded, faceOf, faceCount);
            }
            float EdgeCrease(int e)
            {
                if (!creases) return 0f;
                float degrees = MeshTraits.EdgeAngle(topology, e, faceOf, faceNormals);
                return float.IsNaN(degrees) ? 0f : 1f - Mathf.Cos(degrees * Mathf.Deg2Rad);
            }
            float FaceCrease(int a, int b) => creases ? 1f - Vector3.Dot(faceNormals[a], faceNormals[b]) : 0f;

            // The owner's edges (each once, at its own corner) and faces (each once, at its first triangle).
            var edges = new List<int>();
            var faceList = new List<int>();
            for (int t = first; t < end; t++)
            {
                for (int k = 0; k < 3; k++)
                {
                    int c = 3 * t + k, e = topology.CornerEdge[c];
                    if (e >= 0 && topology.EdgeCorner[e] == c && !topology.IsDiagonal(e)) edges.Add(e);
                }
                int f = PathFaceOf(t);
                if (PathFaceTriangle(f) == t) faceList.Add(f);
            }
            List<int> FaceTriangles(int f)
            {
                var list = new List<int>(2);
                ForEachFaceTriangle(PathFaceTriangle(f), list.Add);
                return list;
            }

            PathGraph.Builder builder;
            switch (SelectMode)
            {
                case ElementMode.Vertex:
                {
                    builder = new PathGraph.Builder(welded.Length, welded);
                    foreach (int e in edges)
                    {
                        int a = topology.EdgeV0[e], b = topology.EdgeV1[e];
                        if (!EditSet.CanSelectVertex(a) || !EditSet.CanSelectVertex(b)) continue;
                        float crease = EdgeCrease(e);
                        builder.Link(a, b, crease, crease);
                    }
                    if (faceStepping)
                        foreach (int f in faceList)
                        {
                            var corners = new List<int>();
                            foreach (int t in FaceTriangles(f))
                                for (int k = 0; k < 3; k++)
                                {
                                    int w = topology.CornerVertex[3 * t + k];
                                    if (!corners.Contains(w) && EditSet.CanSelectVertex(w)) corners.Add(w);
                                }
                            for (int i = 0; i < corners.Count; i++)
                                for (int j = i + 1; j < corners.Count; j++) builder.Link(corners[i], corners[j]);
                        }
                    break;
                }
                case ElementMode.Edge:
                {
                    var middles = new Vector3[topology.EdgeCount];
                    var crease = new Dictionary<int, float>();
                    var allowed = new List<int>();
                    foreach (int e in edges)
                    {
                        if (!Elements.CanSelectEdge(e)) continue;
                        middles[e] = 0.5f * (welded[topology.EdgeV0[e]] + welded[topology.EdgeV1[e]]);
                        crease[e] = EdgeCrease(e);
                        allowed.Add(e);
                    }
                    builder = new PathGraph.Builder(topology.EdgeCount, middles);
                    void LinkAll(List<int> group)
                    {
                        for (int i = 0; i < group.Count; i++)
                            for (int j = i + 1; j < group.Count; j++) builder.Link(group[i], group[j], crease[group[j]], crease[group[i]]);
                    }
                    if (!faceStepping)
                    {
                        var atVertex = new Dictionary<int, List<int>>();
                        foreach (int e in allowed)
                            foreach (int w in new[] { topology.EdgeV0[e], topology.EdgeV1[e] })
                            {
                                if (!atVertex.TryGetValue(w, out List<int> list)) atVertex[w] = list = new List<int>(6);
                                list.Add(e);
                            }
                        foreach (List<int> group in atVertex.Values) LinkAll(group);
                    }
                    else
                        foreach (int f in faceList)
                        {
                            var group = new List<int>(4);
                            foreach (int t in FaceTriangles(f))
                                for (int k = 0; k < 3; k++)
                                {
                                    int e = topology.CornerEdge[3 * t + k];
                                    if (e >= 0 && crease.ContainsKey(e) && !group.Contains(e)) group.Add(e);
                                }
                            LinkAll(group);
                        }
                    break;
                }
                default:
                {
                    var centres = new Vector3[faceCount];
                    var allowed = new HashSet<int>();
                    var allowedList = new List<int>();
                    foreach (int f in faceList)
                    {
                        if (!Elements.CanSelectFace(f)) continue;
                        var corners = new HashSet<int>();
                        foreach (int t in FaceTriangles(f))
                            for (int k = 0; k < 3; k++) corners.Add(topology.CornerVertex[3 * t + k]);
                        Vector3 sum = Vector3.zero;
                        foreach (int w in corners) sum += welded[w];
                        centres[f] = sum / corners.Count;
                        allowed.Add(f);
                        allowedList.Add(f);
                    }
                    builder = new PathGraph.Builder(faceCount, centres);
                    if (!faceStepping)
                        foreach (int e in edges)
                        {
                            int c = topology.EdgeCorner[e], twin = topology.Twin[c];
                            if (twin < 0) continue;
                            int a = PathFaceOf(c / 3), b = PathFaceOf(twin / 3);
                            if (!allowed.Contains(a) || !allowed.Contains(b)) continue;
                            float crease = EdgeCrease(e);
                            builder.Link(a, b, crease, crease);
                        }
                    else
                    {
                        var atVertex = new Dictionary<int, List<int>>();
                        foreach (int f in allowedList)
                            foreach (int t in FaceTriangles(f))
                                for (int k = 0; k < 3; k++)
                                {
                                    int w = topology.CornerVertex[3 * t + k];
                                    if (!atVertex.TryGetValue(w, out List<int> list)) atVertex[w] = list = new List<int>(6);
                                    if (!list.Contains(f)) list.Add(f);
                                }
                        foreach (List<int> group in atVertex.Values)
                            for (int i = 0; i < group.Count; i++)
                                for (int j = i + 1; j < group.Count; j++)
                                {
                                    float crease = FaceCrease(group[i], group[j]);
                                    builder.Link(group[i], group[j], crease, crease);
                                }
                    }
                    break;
                }
            }
            return builder.Build();
        }
    }
}
