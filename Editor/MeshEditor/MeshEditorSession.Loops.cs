using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;
using SelectionMode = BaviGeometry.MeshEditor.Core.SelectionMode;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── Loop selection (Docs/25) ──
        //
        // A double-click on an edge selects its edge loop (a face loop in face mode), an
        // Alt+double-click its edge ring, by Blender 4.3's rules (Common/Geometry/LoopClick.cs). The
        // walks run on each mesh's WALK MESH: the source file's own points and polygons where the
        // mesh's polygons are known, so the walk sees what Blender sees, or the mesh's triangles over
        // its welded vertices where they are not. Walk edges are then mapped to the session's edges.

        /// <summary>One mesh's walk mesh and its maps to the session's edges and faces.</summary>
        sealed class OwnerWalk
        {
            public PolygonMesh Mesh;
            public PolygonData Data;            // null: the walk mesh is the triangles
            public int TriangleOffset, WeldedOffset;
            public int[] SessionEdge;           // per walk edge: its session edge, or -1 (a side collapsed by the weld)
            public int[] PolygonTriangle;       // per walk polygon: one of its session triangles, or -1

            public int PointOf(SurfaceTopology topology, int sessionCorner)
                => Data != null ? Data.CornerPoint(sessionCorner - 3 * TriangleOffset) : topology.CornerVertex[sessionCorner] - WeldedOffset;

            /// <summary>The walk edge along a session triangle side, or -1 (a lone triangle, or a side inside a polygon).</summary>
            public int WalkEdgeOf(SurfaceTopology topology, int sessionCorner)
            {
                int next = SurfaceTopology.Next(sessionCorner);
                int a = PointOf(topology, sessionCorner), b = PointOf(topology, next);
                return a < 0 || b < 0 ? -1 : Mesh.FindEdge(a, b);
            }
        }

        readonly Dictionary<int, OwnerWalk> _walks = new Dictionary<int, OwnerWalk>();
        long _clickUndoSerial = long.MinValue;

        /// <summary>
        /// A press that is the second of a double-click: an even click count. Unity's count goes on
        /// rising with fast clicks (3, 4), so four fast clicks are two double-clicks, and the second
        /// can cycle to the whole boundary (Docs/25, critique F7). An odd count is a plain click.
        /// </summary>
        internal static bool IsLoopClick(Event evt) =>
            evt.type == EventType.MouseDown && evt.button == 0 && IsLoopClickCount(evt.clickCount);

        /// <summary>The click count of a double-click's second press: even, 2 or more (<see cref="IsLoopClick"/>).</summary>
        internal static bool IsLoopClickCount(int clickCount) => clickCount >= 2 && clickCount % 2 == 0;

        /// <summary>
        /// A plain click just selected something: remember its undo step, so the double-click it may
        /// begin starts from the selection before it and leaves one step behind, not two.
        /// </summary>
        internal void NoteClick() => _clickUndoSerial = Selection.LatestUndoSerial;

        /// <summary>
        /// As <see cref="NoteClick()"/>, for a click that may have changed nothing: <paramref name="serialBefore"/>
        /// is <see cref="VertexSelection.LatestUndoSerial"/> from before the click. A Shift or Ctrl press that
        /// picked no vertex pushes no step; remembering the latest step anyway made the double-click it began
        /// take back the step before it (the previous loop), so Shift+double-click replaced the selection
        /// instead of adding to it (2.0.110).
        /// </summary>
        internal void NoteClick(long serialBefore) =>
            _clickUndoSerial = Selection.LatestUndoSerial != serialBefore ? Selection.LatestUndoSerial : long.MinValue;

        /// <summary>
        /// A press that selected nothing as a click, such as one the transform gizmo took: the double-click it
        /// may begin takes back no step. Without this, a double-click whose first press landed on the gizmo
        /// took back the click before it (a Shift+clicked vertex, say), as in 2.0.110's fix (2.0.111).
        /// </summary>
        internal void ForgetClick() => _clickUndoSerial = long.MinValue;

        OwnerWalk WalkFor(int owner)
        {
            if (_walks.TryGetValue(owner, out OwnerWalk walk)) return walk;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            SurfaceTopology topology = EditSet.Topology;
            EditableMeshData data = EditSet.Data;
            PolygonData polygons = EditSet.Owners[owner].Polygons;
            int firstTriangle = data.OwnerTriangleOffsets[owner], endTriangle = data.OwnerTriangleOffsets[owner + 1];
            int weldedOffset = data.OwnerWeldedOffsets[owner];
            walk = new OwnerWalk { Data = polygons, TriangleOffset = firstTriangle, WeldedOffset = weldedOffset };

            int polygonCount;
            if (polygons != null)
            {
                walk.Mesh = PolygonMesh.Build(polygons.PointCount, polygons.PolygonStart, polygons.PolygonPoints);
                polygonCount = polygons.PolygonCount;
            }
            else
            {
                // No polygons: each triangle is a polygon over the mesh's welded vertices, and the
                // walks act as Blender's do on a triangulated mesh (open rims still work).
                int triangles = endTriangle - firstTriangle;
                var start = new int[triangles + 1];
                var points = new int[triangles * 3];
                for (int t = 0; t < triangles; t++)
                {
                    start[t + 1] = 3 * (t + 1);
                    for (int k = 0; k < 3; k++) points[3 * t + k] = topology.CornerVertex[3 * (firstTriangle + t) + k] - weldedOffset;
                }
                walk.Mesh = PolygonMesh.Build(data.OwnerWeldedOffsets[owner + 1] - weldedOffset, start, points);
                polygonCount = triangles;
            }

            walk.SessionEdge = new int[walk.Mesh.EdgeCount];
            walk.PolygonTriangle = new int[polygonCount];
            for (int e = 0; e < walk.SessionEdge.Length; e++) walk.SessionEdge[e] = -1;
            for (int p = 0; p < polygonCount; p++) walk.PolygonTriangle[p] = -1;
            for (int t = firstTriangle; t < endTriangle; t++)
            {
                int local = t - firstTriangle;
                int p = polygons != null ? polygons.TrianglePolygon[local] : local;
                if (p < 0) continue;
                if (walk.PolygonTriangle[p] < 0) walk.PolygonTriangle[p] = t;
                for (int k = 0; k < 3; k++)
                {
                    int c = 3 * t + k;
                    int sessionEdge = topology.CornerEdge[c];
                    if (sessionEdge < 0) continue;
                    int walkEdge = walk.WalkEdgeOf(topology, c);
                    if (walkEdge >= 0 && walk.SessionEdge[walkEdge] < 0) walk.SessionEdge[walkEdge] = sessionEdge;
                }
            }
            _walks[owner] = walk;
            Log?.Line($"Walk mesh of mesh {owner} ({(polygons != null ? "its polygons" : "its triangles")}): {walk.Mesh.EdgeCount} edges, " +
                $"{polygonCount} polygons: {clock.Elapsed.TotalMilliseconds:F1} ms");
            return walk;
        }

        /// <summary>
        /// The double-click: the nearest edge's loop (face mode: its face loop), or with
        /// <paramref name="ring"/> its ring, applied by <paramref name="op"/> in the select mode.
        /// False when no edge is near enough, so the caller can treat the press as a plain click.
        /// </summary>
        internal bool SelectLoopAt(Vector2 gui, Camera camera, SelectionMode op, bool ring)
        {
            if (Elements == null) return false;
            PickGesture g = BeginPick(camera);
            SurfaceTopology topology = Elements.Topology;
            int edge = ElementPicking.NearestEdge(topology, g.World, g.Gui, g.Front, gui, ElementPicking.EdgePickPixels,
                Elements.CanSelectEdge, PointSeen(g));
            if (edge < 0) return false;
            KeyDisplay.Did(ring ? "Select ring" : "Select loop");
            SelectLoop(edge, op, ring, g, gui);
            return true;
        }

        /// <summary>
        /// The loop, ring or face loop of session edge <paramref name="edge"/>, as a double-click on it
        /// selects it. <paramref name="g"/> and <paramref name="gui"/> (the press) choose the active
        /// element; without them the edge's second end and no preferred face are used.
        /// </summary>
        internal void SelectLoop(int edge, SelectionMode op, bool ring, PickGesture g = null, Vector2 gui = default)
        {
            // The selection from before the double-click: the first press already selected one
            // element and recorded a step, which is taken back here, so one step stays behind.
            Selection.RevertLatestPush(_clickUndoSerial);
            _clickUndoSerial = long.MinValue;
            Elements.Sync();
            // Run as a select command, so the Adjust panel can offer Continue Past Poles (Docs/27, C).
            SelectCommands.EdgeLoop.Set(edge, op, ring, g, gui);
            RunSelectCommand(SelectCommands.EdgeLoop);
        }

        /// <summary>The loop command's run: the walk from the selection before the double-click, one undo step.</summary>
        internal string ApplyLoop(SelectCommands.LoopSelect command)
        {
            SurfaceTopology topology = Elements.Topology;
            Elements.Sync();
            int edge = command.Edge;
            SelectionMode op = command.Op;
            int corner = topology.EdgeCorner[edge];
            int owner = EditSet.Data.TriangleOwners[corner / 3];
            OwnerWalk walk = WalkFor(owner);
            int walkEdge = walk.WalkEdgeOf(topology, corner);
            ElementMode mode = SelectMode;
            LoopContinuation continuation = command.ContinuePastPoles && !command.Ring && mode != ElementMode.Face
                ? new LoopContinuation(WalkPointPositions(walk, owner), command.MaxTurn, command.CreaseGuard)
                : null;
            LoopClickResult result = walkEdge < 0 ? null : LoopClick.Resolve(walk.Mesh, walkEdge, command.Ring, mode == ElementMode.Face,
                op == SelectionMode.Subtract, e => WalkEdgeWasSelected(walk, e, mode), p => WalkPolygonWasSelected(walk, p), continuation);
            command.Kind = result?.Kind ?? LoopWalkKind.None;

            Selection.PushUndo();
            if (mode == ElementMode.Face) ApplyLoopFaces(walk, result, edge, command.Gesture, command.Gui, op);
            else ApplyLoopEdges(walk, result, edge, command.Gesture, command.Gui, op, mode, command);
            AfterElementSelectionChanged();
            return null;
        }

        /// <summary>Each walk point's position now (the welded positions, read through the mesh's triangles).</summary>
        Vector3[] WalkPointPositions(OwnerWalk walk, int owner)
        {
            SurfaceTopology topology = Elements.Topology;
            EditableMeshData data = EditSet.Data;
            Vector3[] welded = data.WeldedPositions;
            var points = new Vector3[walk.Mesh.PointCount];
            for (int t = data.OwnerTriangleOffsets[owner]; t < data.OwnerTriangleOffsets[owner + 1]; t++)
                for (int k = 0; k < 3; k++)
                {
                    int c = 3 * t + k;
                    int point = walk.PointOf(topology, c);
                    if (point >= 0 && point < points.Length) points[point] = welded[topology.CornerVertex[c]];
                }
            return points;
        }

        bool WalkEdgeWasSelected(OwnerWalk walk, int walkEdge, ElementMode mode)
        {
            int e = walk.SessionEdge[walkEdge];
            if (e < 0) return false;
            SurfaceTopology topology = Elements.Topology;
            // Vertex mode: an edge counts as selected when both its ends are, as Blender sets edge flags there.
            if (mode == ElementMode.Vertex) return Selection.Selected.Contains(topology.EdgeV0[e]) && Selection.Selected.Contains(topology.EdgeV1[e]);
            return Elements.IsEdgeSelected(e);
        }

        bool WalkPolygonWasSelected(OwnerWalk walk, int polygon)
        {
            int t = polygon < walk.PolygonTriangle.Length ? walk.PolygonTriangle[polygon] : -1;
            return t >= 0 && Elements.IsTriangleSelected(t);
        }

        void ApplyLoopEdges(OwnerWalk walk, LoopClickResult result, int clicked, PickGesture g, Vector2 gui, SelectionMode op, ElementMode mode, SelectCommands.LoopSelect command)
        {
            var edges = new List<int>();
            if (result != null && result.Edges != null)
            {
                foreach (int we in result.Edges)
                {
                    int e = walk.SessionEdge[we];
                    if (e >= 0 && Elements.CanSelectEdge(e) && e != clicked) edges.Add(e);
                }
                // The clicked edge last, so it becomes the active one when adding (Blender's rule).
                foreach (int we in result.Edges) if (walk.SessionEdge[we] == clicked) { edges.Add(clicked); break; }
                if (HasHidden) edges = KeepJoinedToClicked(edges, clicked, command.Ring);
            }
            else edges.Add(clicked);

            if (mode == ElementMode.Edge)
            {
                Elements.ApplyEdges(edges, op);
                return;
            }
            // Vertex mode: the edges' ends; the active vertex is the clicked edge's end nearer the mouse.
            SurfaceTopology topology = Elements.Topology;
            var vertices = new HashSet<int>(op == SelectionMode.Replace ? (IEnumerable<int>)Array.Empty<int>() : Selection.Selected);
            foreach (int e in edges)
            {
                if (op == SelectionMode.Subtract) { vertices.Remove(topology.EdgeV0[e]); vertices.Remove(topology.EdgeV1[e]); }
                else { vertices.Add(topology.EdgeV0[e]); vertices.Add(topology.EdgeV1[e]); }
            }
            int v0 = topology.EdgeV0[clicked], v1 = topology.EdgeV1[clicked];
            int nearer = g == null ? v1 : (g.Gui[v0] - gui).sqrMagnitude <= (g.Gui[v1] - gui).sqrMagnitude ? v0 : v1;
            int active = op == SelectionMode.Subtract
                ? (vertices.Contains(Selection.ActiveVertex) ? Selection.ActiveVertex : -1)
                : vertices.Contains(nearer) ? nearer : (vertices.Contains(Selection.ActiveVertex) ? Selection.ActiveVertex : -1);
            Selection.ReplaceAll(vertices, active);
        }

        void ApplyLoopFaces(OwnerWalk walk, LoopClickResult result, int clicked, PickGesture g, Vector2 gui, SelectionMode op)
        {
            SessionFaces faces = Elements.Faces;
            var triangles = new List<int>();
            var faceIds = new HashSet<int>();
            if (result != null && result.Polygons != null)
                foreach (int p in result.Polygons)
                {
                    int t = p < walk.PolygonTriangle.Length ? walk.PolygonTriangle[p] : -1;
                    if (t >= 0) { triangles.Add(t); if (faces != null) faceIds.Add(faces.FaceOfTriangle(t)); }
                }
            if (HasHidden && triangles.Count > 0)
            {
                triangles = KeepFacesJoinedToClicked(triangles, clicked);
                faceIds.Clear();
                if (faces != null) foreach (int t in triangles) faceIds.Add(faces.FaceOfTriangle(t));
            }

            // The active face: of the clicked edge's faces, the one whose centre is nearer the mouse,
            // when it ends up selected. ApplyTriangles makes the last triangle the active one.
            if (faces != null && g != null && op != SelectionMode.Subtract && triangles.Count > 0)
            {
                SurfaceTopology topology = Elements.Topology;
                int c = topology.EdgeCorner[clicked];
                int twin = topology.Twin[c];
                var scratch = new List<int>(8);
                int best = -1;
                float bestDistance = float.MaxValue;
                foreach (int side in twin >= 0 ? new[] { c, twin } : new[] { c })
                {
                    int face = faces.FaceOfTriangle(side / 3);
                    if (!faceIds.Contains(face)) continue;
                    if (!g.Projection.TryProject(ElementPicking.FaceCentre(faces, topology, g.World, face, scratch), out Vector2 centre)) continue;
                    float distance = (centre - gui).sqrMagnitude;
                    if (distance < bestDistance) { bestDistance = distance; best = side / 3; }
                }
                if (best >= 0)
                {
                    int bestFace = faces.FaceOfTriangle(best);
                    triangles.RemoveAll(t => faces.FaceOfTriangle(t) == bestFace);
                    triangles.Add(best);
                }
            }
            // An empty result still clears on a plain double-click, as Blender's does.
            Elements.ApplyTriangles(triangles, op);
        }
    }
}
