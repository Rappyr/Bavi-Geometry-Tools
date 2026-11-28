using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;
using SelectionMode = BaviGeometry.MeshEditor.Core.SelectionMode;

namespace BaviGeometry.MeshEditor
{
    /// <summary>What Select Linked stops at (Blender's Delimit). Seam is a UV border here; Sharp a hard edge (split normals).</summary>
    [Flags]
    internal enum SelectDelimit
    {
        None = 0,
        Seam = 1,
        Sharp = 2,
        Material = 4,
    }

    /// <summary>Faces by Sides: how a face's side count compares with the number.</summary>
    internal enum SidesCompare { Equal, NotEqual, Greater, Less }

    public partial class MeshEditorSession
    {
        // ── SELECT BY TRAIT (Docs/26; the owner's choices of 2026-10-13) ──
        //
        // Blender 4.3's: Select Sharp Edges, Select Linked with Delimit, Linked Flat Faces, Select All by
        // Trait, Select Mirror; and two that read what a Unity mesh keeps instead of Blender's marks:
        // Select Seams (UV borders) and Select Hard Edges (split normals). Core/MeshTraits says how each
        // trait is read. Each command records one undo step and leaves the elements of the select mode
        // selected (vertices, edges or faces), as Blender's do. Each returns its status line, or why it
        // did nothing.

        /// <summary>The meshes' data the traits read, gathered once per command.</summary>
        sealed class TraitInputs
        {
            public SurfaceTopology Topology;
            public int[] FaceOf;
            public int FaceCount;
            public int[] SplitTriangles;
            public Vector2[] Uv;
            public bool[] HasUv;
            public Vector3[] Normals;
            public bool[] HasNormals;
            public int[] TriangleSlot;
            public int[] OwnerOfTriangle;
            Vector3[] _faceNormals;
            byte[] _edgeTraits;

            public Vector3[] FaceNormals(Vector3[] welded) => _faceNormals ??= MeshTraits.FaceNormals(Topology, welded, FaceOf, FaceCount);
            public byte[] EdgeTraits => _edgeTraits ??= MeshTraits.EdgeTraits(Topology, SplitTriangles, FaceOf, Uv, HasUv, Normals, HasNormals, TriangleSlot, OwnerOfTriangle);
        }

        TraitInputs GatherTraits(bool meshChannels)
        {
            EditableMeshData data = EditSet.Data;
            SurfaceTopology topology = EditSet.Topology;
            var inputs = new TraitInputs { Topology = topology, SplitTriangles = data.Triangles };
            int triangles = topology.TriangleCount;
            SessionFaces faces = Elements?.Faces;
            inputs.FaceOf = new int[triangles];
            if (faces != null)
            {
                for (int t = 0; t < triangles; t++) inputs.FaceOf[t] = faces.FaceOfTriangle(t);
                inputs.FaceCount = faces.FaceCount;
            }
            else
            {
                for (int t = 0; t < triangles; t++) inputs.FaceOf[t] = t;
                inputs.FaceCount = triangles;
            }
            int owners = EditSet.Owners.Count;
            inputs.OwnerOfTriangle = new int[triangles];
            inputs.TriangleSlot = new int[triangles];
            for (int o = 0; o < owners; o++)
            {
                int first = data.OwnerTriangleOffsets[o], end = data.OwnerTriangleOffsets[o + 1];
                int[] slots = EditSet.Owners[o].TriangleMaterialSlots;
                for (int t = first; t < end; t++)
                {
                    inputs.OwnerOfTriangle[t] = o;
                    inputs.TriangleSlot[t] = slots != null && t - first < slots.Length ? slots[t - first] : 0;
                }
            }
            if (!meshChannels) return inputs;

            // UV0 and normals per split vertex, from each mesh's working copy.
            inputs.Uv = new Vector2[data.VertexCount];
            inputs.Normals = new Vector3[data.VertexCount];
            inputs.HasUv = new bool[owners];
            inputs.HasNormals = new bool[owners];
            for (int o = 0; o < owners; o++)
            {
                Mesh mesh = EditSet.Owners[o].WorkingMesh;
                int offset = data.OwnerSplitOffsets[o], count = data.OwnerSplitOffsets[o + 1] - offset;
                if (mesh == null) continue;
                Vector2[] uv = mesh.uv;
                Vector3[] normals = mesh.normals;
                if (uv != null && uv.Length == count) { Array.Copy(uv, 0, inputs.Uv, offset, count); inputs.HasUv[o] = true; }
                if (normals != null && normals.Length == count) { Array.Copy(normals, 0, inputs.Normals, offset, count); inputs.HasNormals[o] = true; }
            }
            return inputs;
        }

        // ── Applying a result ──

        /// <summary>
        /// Select <paramref name="vertices"/>, <paramref name="edges"/> and the faces of
        /// <paramref name="triangles"/> as the select mode shows them (Blender's flush): in vertex mode
        /// every one's vertices; in edge mode the edges, the faces' sides, and the edges whose two ends
        /// are among the vertices; in face mode the faces, and the faces whose sides or corners are all
        /// among the edges or vertices. Added to the selection, or in its place. One undo step.
        /// </summary>
        void ApplySelectResult(IReadOnlyCollection<int> vertices, IReadOnlyList<int> edges, IReadOnlyList<int> triangles, bool extend)
        {
            SurfaceTopology topology = EditSet.Topology;
            int[] cv = topology.CornerVertex;
            Selection.PushUndo();
            switch (SelectMode)
            {
                case ElementMode.Vertex:
                {
                    var set = extend ? new HashSet<int>(Selection.Selected) : new HashSet<int>();
                    int active = -1;
                    if (vertices != null) foreach (int w in vertices) { set.Add(w); active = w; }
                    if (edges != null) foreach (int e in edges) { set.Add(topology.EdgeV0[e]); set.Add(topology.EdgeV1[e]); active = topology.EdgeV1[e]; }
                    if (triangles != null)
                        foreach (int t in triangles)
                        {
                            if (!Elements.CanSelectTriangle(t)) continue;
                            ForEachFaceTriangle(t, ft => { set.Add(cv[3 * ft]); set.Add(cv[3 * ft + 1]); set.Add(cv[3 * ft + 2]); });
                            active = cv[3 * t];
                        }
                    Selection.ReplaceAll(set, active >= 0 ? active : Selection.ActiveVertex);
                    break;
                }
                case ElementMode.Edge:
                {
                    var list = new List<int>();
                    if (edges != null) list.AddRange(edges);
                    if (triangles != null)
                        foreach (int t in triangles)
                            ForEachFaceTriangle(t, ft => { for (int k = 0; k < 3; k++) { int e = topology.CornerEdge[3 * ft + k]; if (e >= 0 && !topology.IsDiagonal(e)) list.Add(e); } });
                    if (vertices != null && vertices.Count > 0)
                    {
                        var set = vertices as HashSet<int> ?? new HashSet<int>(vertices);
                        for (int e = 0; e < topology.EdgeCount; e++)
                            if (set.Contains(topology.EdgeV0[e]) && set.Contains(topology.EdgeV1[e])) list.Add(e);
                    }
                    Elements.ApplyEdges(list, extend ? SelectionMode.Add : SelectionMode.Replace);
                    break;
                }
                default:
                {
                    var list = new List<int>();
                    if (triangles != null) list.AddRange(triangles);
                    if ((edges != null && edges.Count > 0) || (vertices != null && vertices.Count > 0))
                    {
                        var edgeSet = edges != null ? new HashSet<int>(edges) : new HashSet<int>();
                        var vertexSet = vertices != null ? new HashSet<int>(vertices) : new HashSet<int>();
                        TraitInputs inputs = GatherTraits(false);
                        var faceTriangles = FaceTriangleLists(inputs);
                        for (int f = 0; f < inputs.FaceCount; f++)
                        {
                            List<int> tris = faceTriangles[f];
                            if (tris.Count == 0) continue;
                            bool allEdges = edgeSet.Count > 0, allVertices = vertexSet.Count > 0;
                            foreach (int ft in tris)
                                for (int k = 0; k < 3; k++)
                                {
                                    int e = topology.CornerEdge[3 * ft + k];
                                    if (e >= 0 && !topology.IsDiagonal(e) && !edgeSet.Contains(e)) allEdges = false;
                                    if (!vertexSet.Contains(cv[3 * ft + k])) allVertices = false;
                                }
                            if (allEdges || allVertices) list.Add(tris[0]);
                        }
                    }
                    Elements.ApplyTriangles(list, extend ? SelectionMode.Add : SelectionMode.Replace);
                    break;
                }
            }
            AfterElementSelectionChanged();
        }

        /// <summary>Call <paramref name="each"/> for every triangle of <paramref name="triangle"/>'s face.</summary>
        void ForEachFaceTriangle(int triangle, Action<int> each)
        {
            SessionFaces faces = Elements?.Faces;
            if (faces == null) { each(triangle); return; }
            int face = faces.FaceOfTriangle(triangle);
            for (int i = faces.FaceTriangleStart(face); i < faces.FaceTriangleEnd(face); i++) each(faces.FaceTriangleAt(i));
        }

        static List<int>[] FaceTriangleLists(TraitInputs inputs)
        {
            var lists = new List<int>[inputs.FaceCount];
            for (int f = 0; f < lists.Length; f++) lists[f] = new List<int>(2);
            for (int t = 0; t < inputs.FaceOf.Length; t++) lists[inputs.FaceOf[t]].Add(t);
            return lists;
        }

        static string Counted(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";

        // ── Edges by trait ──

        /// <summary>Select Sharp Edges (Blender): edges whose two faces meet at more than <paramref name="sharpness"/> degrees.</summary>
        internal string SelectSharpEdges(float sharpness, bool extend = true)
        {
            if (SelectMode == ElementMode.Face) return "Select Sharp Edges works in vertex or edge select mode";
            TraitInputs inputs = GatherTraits(false);
            Vector3[] normals = inputs.FaceNormals(EditSet.Data.WeldedPositions);
            var edges = new List<int>();
            for (int e = 0; e < inputs.Topology.EdgeCount; e++)
            {
                float angle = MeshTraits.EdgeAngle(inputs.Topology, e, inputs.FaceOf, normals);
                if (angle > sharpness && Elements.CanSelectEdge(e)) edges.Add(e);
            }
            ApplySelectResult(null, edges, null, extend);
            return $"Select Sharp Edges: {Counted(edges.Count, "edge", "edges")} sharper than {sharpness:0.#}°";
        }

        /// <summary>Select Seams: every edge on a UV-island border (UV0 split).</summary>
        internal string SelectSeams(bool extend = true) => SelectEdgesWith(MeshTraits.Seam, "Select Seams", "on a UV border", extend);

        /// <summary>Select Hard Edges: every edge where the normals are split.</summary>
        internal string SelectHardEdges(bool extend = true) => SelectEdgesWith(MeshTraits.Hard, "Select Hard Edges", "with split normals", extend);

        string SelectEdgesWith(byte trait, string label, string what, bool extend)
        {
            if (SelectMode == ElementMode.Face) return $"{label} works in vertex or edge select mode";
            TraitInputs inputs = GatherTraits(true);
            byte[] traits = inputs.EdgeTraits;
            var edges = new List<int>();
            for (int e = 0; e < traits.Length; e++)
                if ((traits[e] & trait) != 0 && Elements.CanSelectEdge(e)) edges.Add(e);
            ApplySelectResult(null, edges, null, extend);
            return $"{label}: {Counted(edges.Count, "edge", "edges")} {what}";
        }

        // ── Select All by Trait ──

        /// <summary>Non Manifold (Blender): borders, fins, faces wound opposite ways, and the vertices of the kinds MeshTraits can tell.</summary>
        internal string SelectNonManifold(bool boundaries, bool multipleFaces, bool nonContiguous, bool vertices, bool extend = true)
        {
            if (SelectMode == ElementMode.Face) return "Non Manifold works in vertex or edge select mode (as in Blender)";
            SurfaceTopology topology = EditSet.Topology;
            var edges = new List<int>();
            for (int e = 0; e < topology.EdgeCount; e++)
            {
                bool on = (boundaries && MeshTraits.IsBoundary(topology, e)) || (multipleFaces && MeshTraits.IsMultipleFaces(topology, e))
                          || (nonContiguous && MeshTraits.IsNonContiguous(topology, e));
                if (on && Elements.CanSelectEdge(e)) edges.Add(e);
            }
            var verts = new List<int>();
            if (vertices)
                foreach (int w in MeshTraits.NonManifoldVertices(topology, topology.WeldedCount))
                    if (EditSet.Data.CanSelectVertex(w)) verts.Add(w);
            ApplySelectResult(verts, edges, null, extend);
            return $"Non Manifold: {Counted(edges.Count, "edge", "edges")}{(vertices ? ", " + Counted(verts.Count, "vertex", "vertices") : "")}";
        }

        /// <summary>Loose Geometry (Blender): vertices no face uses (vertex and edge mode); faces that share no side with another (face mode).</summary>
        internal string SelectLooseGeometry(bool extend = true)
        {
            SurfaceTopology topology = EditSet.Topology;
            if (SelectMode != ElementMode.Face)
            {
                var verts = new List<int>();
                foreach (int w in MeshTraits.LooseVertices(topology, topology.WeldedCount))
                    if (EditSet.Data.CanSelectVertex(w)) verts.Add(w);
                if (SelectMode == ElementMode.Edge) return "Loose Geometry: a Unity mesh has no edge without a face; in vertex mode it selects the loose vertices";
                ApplySelectResult(verts, null, null, extend);
                return $"Loose Geometry: {Counted(verts.Count, "vertex", "vertices")} no face uses";
            }
            TraitInputs inputs = GatherTraits(false);
            List<int>[] faceTriangles = FaceTriangleLists(inputs);
            var result = new List<int>();
            for (int f = 0; f < inputs.FaceCount; f++)
            {
                if (faceTriangles[f].Count == 0) continue;
                bool alone = true;
                foreach (int t in faceTriangles[f])
                    for (int k = 0; k < 3 && alone; k++)
                    {
                        int tw = topology.Twin[3 * t + k];
                        if (tw >= 0 && inputs.FaceOf[tw / 3] != f) alone = false;
                    }
                if (alone && Elements.CanSelectTriangle(faceTriangles[f][0])) result.Add(faceTriangles[f][0]);
            }
            ApplySelectResult(null, null, result, extend);
            return $"Loose Geometry: {Counted(result.Count, "face", "faces")} sharing no side";
        }

        /// <summary>Interior Faces (Blender): faces every side of which also has another face beyond the usual two (a fin).</summary>
        internal string SelectInteriorFaces(bool extend = true)
        {
            SurfaceTopology topology = EditSet.Topology;
            var crowded = new HashSet<long>();
            for (int e = 0; e < topology.EdgeCount; e++)
                if (MeshTraits.IsMultipleFaces(topology, e)) crowded.Add(((long)topology.EdgeV0[e] << 32) | (uint)topology.EdgeV1[e]);
            TraitInputs inputs = GatherTraits(false);
            List<int>[] faceTriangles = FaceTriangleLists(inputs);
            var result = new List<int>();
            if (crowded.Count > 0)
                for (int f = 0; f < inputs.FaceCount; f++)
                {
                    if (faceTriangles[f].Count == 0) continue;
                    bool all = true;
                    foreach (int t in faceTriangles[f])
                        for (int k = 0; k < 3 && all; k++)
                        {
                            int e = topology.CornerEdge[3 * t + k];
                            if (e < 0 || topology.IsDiagonal(e)) continue;
                            if (!crowded.Contains(((long)topology.EdgeV0[e] << 32) | (uint)topology.EdgeV1[e])) all = false;
                        }
                    if (all && Elements.CanSelectTriangle(faceTriangles[f][0])) result.Add(faceTriangles[f][0]);
                }
            ApplySelectResult(null, null, result, extend);
            return $"Interior Faces: {Counted(result.Count, "face", "faces")}";
        }

        /// <summary>Faces by Sides (Blender): faces whose side count compares with <paramref name="number"/>. Without the source file's polygons every face is a triangle.</summary>
        internal string SelectFacesBySides(int number, SidesCompare compare, bool extend = true)
        {
            TraitInputs inputs = GatherTraits(false);
            int[] sides = MeshTraits.FaceSides(inputs.FaceOf, inputs.FaceCount);
            List<int>[] faceTriangles = FaceTriangleLists(inputs);
            var result = new List<int>();
            for (int f = 0; f < inputs.FaceCount; f++)
            {
                if (faceTriangles[f].Count == 0) continue;
                int n = sides[f];
                bool on = compare == SidesCompare.Equal ? n == number : compare == SidesCompare.NotEqual ? n != number
                    : compare == SidesCompare.Greater ? n > number : n < number;
                if (on && Elements.CanSelectTriangle(faceTriangles[f][0])) result.Add(faceTriangles[f][0]);
            }
            ApplySelectResult(null, null, result, extend);
            string how = compare == SidesCompare.Equal ? "" : compare == SidesCompare.NotEqual ? "not " : compare == SidesCompare.Greater ? "more than " : "fewer than ";
            return $"Faces by Sides: {Counted(result.Count, "face", "faces")} with {how}{number} sides";
        }

        /// <summary>Ungrouped Vertices (Blender): vertices with no weight in any group (bone, custom or mask). Vertex mode only, as in Blender.</summary>
        internal string SelectUngroupedVertices(bool extend = true)
        {
            if (SelectMode != ElementMode.Vertex) return "Ungrouped Vertices works in vertex select mode (as in Blender)";
            EditableMeshData data = EditSet.Data;
            var verts = new List<int>();
            for (int o = 0; o < EditSet.Owners.Count; o++)
            {
                MeshEditOwner owner = EditSet.Owners[o];
                int offset = data.OwnerWeldedOffsets[o], count = data.OwnerWeldedOffsets[o + 1] - offset;
                var grouped = new bool[count];
                if (owner.Groups != null)
                    foreach (VertexGroup group in owner.Groups.Groups)
                    {
                        if (group?.Weights == null) continue;
                        for (int i = 0; i < count && i < group.Weights.Length; i++) if (group.Weights[i] > 0f) grouped[i] = true;
                    }
                for (int i = 0; i < count; i++)
                    if (!grouped[i] && data.CanSelectVertex(offset + i)) verts.Add(offset + i);
            }
            ApplySelectResult(verts, null, null, extend);
            return $"Ungrouped Vertices: {Counted(verts.Count, "vertex", "vertices")} with no group weight";
        }

        // ── Linked ──

        /// <summary>
        /// Select Linked (Ctrl+L, Blender): everything joined to the selection. With a delimit, it walks
        /// faces and stops at the chosen borders: a seam (UV border), a sharp (hard) edge, a material
        /// change. Without one, it follows the mesh's edges, as L always has.
        /// </summary>
        internal string SelectLinkedFromSelection(SelectDelimit delimit)
        {
            if (!Selection.HasSelection) return "Select Linked: nothing is selected";
            if (delimit == SelectDelimit.None)
            {
                var reached = FloodVertices(Selection.Selected);
                ApplySelectResult(reached, null, null, true);
                return $"Select Linked: {Counted(reached.Count, "vertex", "vertices")}";
            }
            TraitInputs inputs = GatherTraits(true);
            List<int>[] faceTriangles = FaceTriangleLists(inputs);
            var seeds = new List<int>();
            SurfaceTopology topology = EditSet.Topology;
            for (int f = 0; f < inputs.FaceCount; f++)
            {
                if (faceTriangles[f].Count == 0) continue;
                bool touched = false;
                foreach (int t in faceTriangles[f])
                    for (int k = 0; k < 3 && !touched; k++)
                    {
                        if (SelectMode == ElementMode.Face) touched = Elements.IsTriangleSelected(t);
                        else if (SelectMode == ElementMode.Edge) { int e = topology.CornerEdge[3 * t + k]; touched = e >= 0 && Elements.IsEdgeSelected(e); }
                        else touched = Selection.IsSelected(topology.CornerVertex[3 * t + k]);
                    }
                if (touched) seeds.Add(f);
            }
            List<int> faces = FloodFaces(inputs, faceTriangles, seeds, delimit);
            var triangles = new List<int>(faces.Count);
            foreach (int f in faces) triangles.Add(faceTriangles[f][0]);
            ApplySelectResult(null, null, triangles, true);
            return $"Select Linked: {Counted(faces.Count, "face", "faces")}, stopping at {DelimitWords(delimit)}";
        }

        /// <summary>
        /// Pick Linked (L, Blender): what is joined to the element under the cursor. Without a delimit,
        /// the island of the vertex nearest the cursor (L's old behaviour); with one, the faces reached
        /// from the face under the cursor without crossing the chosen borders.
        /// </summary>
        internal string SelectLinkedPick(int pickedVertex, int pickedTriangle, SelectDelimit delimit)
        {
            if (delimit == SelectDelimit.None || pickedTriangle < 0)
            {
                if (pickedVertex < 0) return "Pick Linked: nothing under the cursor";
                var reached = FloodVertices(new[] { pickedVertex });
                ApplySelectResult(reached, null, null, true);
                return $"Pick Linked: {Counted(reached.Count, "vertex", "vertices")}";
            }
            TraitInputs inputs = GatherTraits(true);
            List<int>[] faceTriangles = FaceTriangleLists(inputs);
            List<int> faces = FloodFaces(inputs, faceTriangles, new List<int> { inputs.FaceOf[pickedTriangle] }, delimit);
            var triangles = new List<int>(faces.Count);
            foreach (int f in faces) triangles.Add(faceTriangles[f][0]);
            ApplySelectResult(null, null, triangles, true);
            return $"Pick Linked: {Counted(faces.Count, "face", "faces")}, stopping at {DelimitWords(delimit)}";
        }

        static string DelimitWords(SelectDelimit delimit)
        {
            var words = new List<string>();
            if ((delimit & SelectDelimit.Seam) != 0) words.Add("seams (UV borders)");
            if ((delimit & SelectDelimit.Sharp) != 0) words.Add("sharp (hard) edges");
            if ((delimit & SelectDelimit.Material) != 0) words.Add("material changes");
            return string.Join(", ", words);
        }

        HashSet<int> FloodVertices(IEnumerable<int> seeds)
        {
            EditableMeshData data = EditSet.Data;
            var reached = new HashSet<int>();
            var queue = new Queue<int>();
            foreach (int s in seeds) if (data.CanSelectVertex(s) && reached.Add(s)) queue.Enqueue(s);
            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                List<int> neighbours = data.WeldedAdjacency[current];
                for (int i = 0; i < neighbours.Count; i++)
                    if (data.CanSelectVertex(neighbours[i]) && reached.Add(neighbours[i])) queue.Enqueue(neighbours[i]);
            }
            return reached;
        }

        List<int> FloodFaces(TraitInputs inputs, List<int>[] faceTriangles, List<int> seeds, SelectDelimit delimit)
        {
            SurfaceTopology topology = inputs.Topology;
            byte stop = 0;
            if ((delimit & SelectDelimit.Seam) != 0) stop |= MeshTraits.Seam;
            if ((delimit & SelectDelimit.Sharp) != 0) stop |= MeshTraits.Hard;
            if ((delimit & SelectDelimit.Material) != 0) stop |= MeshTraits.MaterialBorder;
            byte[] traits = stop != 0 ? inputs.EdgeTraits : null;
            var reached = new bool[inputs.FaceCount];
            var result = new List<int>();
            var queue = new Queue<int>();
            foreach (int f in seeds) if (!reached[f]) { reached[f] = true; queue.Enqueue(f); }
            while (queue.Count > 0)
            {
                int f = queue.Dequeue();
                result.Add(f);
                foreach (int t in faceTriangles[f])
                    for (int k = 0; k < 3; k++)
                    {
                        int c = 3 * t + k, tw = topology.Twin[c];
                        if (tw < 0) continue;
                        int g = inputs.FaceOf[tw / 3];
                        if (reached[g]) continue;
                        if (EditSet.Hidden != null && EditSet.Hidden.IsTriangleHidden(tw / 3)) continue;   // Docs/30
                        int e = topology.CornerEdge[c];
                        if (traits != null && e >= 0 && (traits[e] & stop) != 0) continue;
                        reached[g] = true;
                        queue.Enqueue(g);
                    }
            }
            return result;
        }

        /// <summary>
        /// Linked Flat Faces (Blender): from the selected faces, the faces joined to them across edges
        /// where the two faces meet at no more than <paramref name="sharpness"/> degrees.
        /// </summary>
        internal string SelectLinkedFlatFaces(float sharpness)
        {
            TraitInputs inputs = GatherTraits(false);
            SurfaceTopology topology = inputs.Topology;
            Vector3[] normals = inputs.FaceNormals(EditSet.Data.WeldedPositions);
            List<int>[] faceTriangles = FaceTriangleLists(inputs);
            var reached = new bool[inputs.FaceCount];
            var queue = new Queue<int>();
            int[] cv = topology.CornerVertex;
            for (int f = 0; f < inputs.FaceCount; f++)
            {
                if (faceTriangles[f].Count == 0) continue;
                bool selected = true;
                foreach (int t in faceTriangles[f])
                    for (int k = 0; k < 3; k++) if (!Selection.IsSelected(cv[3 * t + k])) selected = false;
                if (selected) { reached[f] = true; queue.Enqueue(f); }
            }
            if (queue.Count == 0) return "Linked Flat Faces: no face is selected";
            float limit = Mathf.Cos(sharpness * Mathf.Deg2Rad);
            var result = new List<int>();
            while (queue.Count > 0)
            {
                int f = queue.Dequeue();
                result.Add(faceTriangles[f][0]);
                foreach (int t in faceTriangles[f])
                    for (int k = 0; k < 3; k++)
                    {
                        int tw = topology.Twin[3 * t + k];
                        if (tw < 0) continue;
                        int g = inputs.FaceOf[tw / 3];
                        if (reached[g] || !Elements.CanSelectTriangle(tw / 3)) continue;
                        if (normals[f] == Vector3.zero || normals[g] == Vector3.zero) continue;
                        if (Vector3.Dot(normals[f], normals[g]) < limit - 1e-6f) continue;
                        reached[g] = true;
                        queue.Enqueue(g);
                    }
            }
            ApplySelectResult(null, null, result, true);
            return $"Linked Flat Faces: {Counted(result.Count, "face", "faces")} within {sharpness:0.#}°";
        }

        // ── Mirror ──

        /// <summary>
        /// Select Mirror (Shift+Ctrl+M, Blender): the selection's mirror across <paramref name="axis"/>,
        /// in place of it or (<paramref name="extend"/>) added to it. Uses the session's mirror pairing
        /// for that axis, made for this command when the axis is not in use. A vertex with no partner
        /// is left out; an element is mirrored when all its vertices have partners.
        /// </summary>
        internal string SelectMirror(SymmetryAxis axis, bool extend)
        {
            if (!Selection.HasSelection) return "Select Mirror: nothing is selected";
            SymmetryMap map = axis == SymmetryAxis.X ? SymmetryX : axis == SymmetryAxis.Y ? SymmetryY : SymmetryZ;
            map ??= SymmetryMap.Build(EditData, axis);
            SurfaceTopology topology = EditSet.Topology;
            var vertices = new HashSet<int>();
            int missing = 0;
            foreach (int w in Selection.Selected)
            {
                int m = map.GetMirror(w);
                if (m >= 0) vertices.Add(m); else missing++;
            }
            List<int> edges = null, triangles = null;
            if (SelectMode == ElementMode.Edge)
            {
                var byPair = new Dictionary<long, int>();
                for (int e = 0; e < topology.EdgeCount; e++)
                {
                    long key = ((long)topology.EdgeV0[e] << 32) | (uint)topology.EdgeV1[e];
                    if (!byPair.ContainsKey(key)) byPair[key] = e;
                }
                edges = new List<int>();
                for (int e = 0; e < topology.EdgeCount; e++)
                {
                    if (!Elements.IsEdgeSelected(e)) continue;
                    int a = map.GetMirror(topology.EdgeV0[e]), b = map.GetMirror(topology.EdgeV1[e]);
                    if (a < 0 || b < 0) continue;
                    long key = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
                    if (byPair.TryGetValue(key, out int m)) edges.Add(m);
                }
                vertices = null;
            }
            else if (SelectMode == ElementMode.Face)
            {
                TraitInputs inputs = GatherTraits(false);
                List<int>[] faceTriangles = FaceTriangleLists(inputs);
                // Each face by its sorted corner set; the mirror of a face has the mirrored set.
                var byCorners = new Dictionary<string, int>();
                for (int f = 0; f < inputs.FaceCount; f++)
                    if (faceTriangles[f].Count > 0) byCorners[CornerKey(faceTriangles[f], topology, null)] = faceTriangles[f][0];
                triangles = new List<int>();
                for (int f = 0; f < inputs.FaceCount; f++)
                {
                    if (faceTriangles[f].Count == 0 || !Elements.IsTriangleSelected(faceTriangles[f][0])) continue;
                    string key = CornerKey(faceTriangles[f], topology, map);
                    if (key != null && byCorners.TryGetValue(key, out int t)) triangles.Add(t);
                }
                vertices = null;
            }
            ApplySelectResult(vertices, edges, triangles, extend);
            string label = $"Select Mirror ({axis})";
            return missing > 0 ? $"{label}: {Counted(missing, "vertex has", "vertices have")} no mirror partner" : $"{label}: done";
        }

        static string CornerKey(List<int> triangles, SurfaceTopology topology, SymmetryMap map)
        {
            var corners = new SortedSet<int>();
            foreach (int t in triangles)
                for (int k = 0; k < 3; k++)
                {
                    int w = topology.CornerVertex[3 * t + k];
                    if (map != null) { w = map.GetMirror(w); if (w < 0) return null; }
                    corners.Add(w);
                }
            return string.Join(",", corners);
        }
    }
}
