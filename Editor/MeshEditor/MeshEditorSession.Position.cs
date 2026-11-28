using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.TransformTools;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>Which point of the selection the Position panel reads or sets (Docs/31, T4).</summary>
    internal enum SelectionPointKind { Median, Active }

    /// <summary>The Position panel's spaces: where the point is drawn in the world, or the mesh's own coordinates.</summary>
    internal enum PositionSpace { Global, Local }

    /// <summary>One point of the selection as the Position panel shows it.</summary>
    internal struct SelectionPoint
    {
        public bool Valid;
        /// <summary>"Median · 52 vertices", "Active edge", "Vertex 1234".</summary>
        public string Label;
        /// <summary>Where it is drawn in the world: the picture, a pose and a shape shown over the edited one included, as the gizmo stands.</summary>
        public Vector3 Global;
        /// <summary>The mesh's own coordinates of the shape being edited (no pose, no preview); valid when the point's vertices are on one mesh.</summary>
        public Vector3 Local;
        public bool LocalValid;
        /// <summary>The mesh of <see cref="Local"/>.</summary>
        public int Owner;
    }

    public partial class MeshEditorSession
    {
        // ── THE POSITION PANEL (Docs/31, T4) ──
        //
        // The median of the selection and its active element, read and set by value. Setting one
        // moves the whole selection so that point lands on the value: a move by the difference,
        // through RunTransform (one undo step; the Adjust panel shows it). Proportional editing
        // is not used, as Blender's Transform panel does not. Consecutive edits from the panel
        // (a label dragged, X then Y typed) stay one step while it is the newest action.

        sealed class PositionEdit
        {
            public TransformCommand Command;
            public PositionSpace Space;
            public Vector3 MedianStart, ActiveStart;   // in Space, before the first edit of the run
        }

        PositionEdit _positionEdit;

        /// <summary>The median of the selected vertices, or the active element's centre (the active vertex, edge or face).</summary>
        internal SelectionPoint SelectionPointOf(SelectionPointKind kind)
        {
            var point = new SelectionPoint();
            if (Selection == null || !Selection.HasSelection || InOwnerContext) return point;
            List<int> vertices = PointVertices(kind, out string label);
            if (vertices.Count == 0) return point;

            EditableMeshData data = EditSet.Data;
            Vector3[] drawn = null;
            Matrix4x4 toWorld = Matrix4x4.identity;
            if (Picture != null)
            {
                Vector3[] d = Picture.SourceWelded(out Matrix4x4 m);
                if (d != null && d.Length == data.Weld.WeldedCount) { drawn = d; toWorld = m; }
            }
            Vector3 global = Vector3.zero, local = Vector3.zero;
            int owner = data.WeldedOwners != null ? data.WeldedOwners[vertices[0]] : 0;
            bool oneMesh = true;
            foreach (int w in vertices)
            {
                global += drawn != null ? toWorld.MultiplyPoint3x4(drawn[w]) : data.GetWorldPosition(w);
                int o = data.WeldedOwners != null ? data.WeldedOwners[w] : 0;
                if (o != owner) oneMesh = false;
                local += EditSet.Owners[o].EditToLocal.MultiplyPoint3x4(data.WeldedPositions[w]);
            }
            point.Valid = true;
            point.Label = label;
            point.Global = global / vertices.Count;
            point.Local = local / vertices.Count;
            point.LocalValid = oneMesh;
            point.Owner = owner;
            return point;
        }

        List<int> PointVertices(SelectionPointKind kind, out string label)
        {
            var vertices = new List<int>();
            if (kind == SelectionPointKind.Median)
            {
                vertices.AddRange(Selection.Selected);
                label = vertices.Count == 1 ? $"Vertex {vertices[0]}" : $"Median · {vertices.Count:N0} vertices";
                return vertices;
            }
            label = "Active vertex";
            SurfaceTopology topology = Elements?.Topology;
            if (Elements != null && SelectMode == ElementMode.Edge && Elements.ActiveEdge >= 0)
            {
                vertices.Add(topology.EdgeV0[Elements.ActiveEdge]);
                vertices.Add(topology.EdgeV1[Elements.ActiveEdge]);
                label = "Active edge";
                return vertices;
            }
            if (Elements != null && SelectMode == ElementMode.Face && Elements.ActiveTriangle >= 0)
            {
                var seen = new HashSet<int>();
                SessionFaces faces = Elements.Faces;
                int face = faces != null ? faces.FaceOfTriangle(Elements.ActiveTriangle) : -1;
                if (face >= 0)
                    for (int i = faces.FaceTriangleStart(face); i < faces.FaceTriangleEnd(face); i++)
                        for (int k = 0; k < 3; k++) { int w = topology.CornerVertex[3 * faces.FaceTriangleAt(i) + k]; if (seen.Add(w)) vertices.Add(w); }
                else
                    for (int k = 0; k < 3; k++) { int w = topology.CornerVertex[3 * Elements.ActiveTriangle + k]; if (seen.Add(w)) vertices.Add(w); }
                label = "Active face";
                return vertices;
            }
            if (Selection.ActiveVertex >= 0 && Selection.IsSelected(Selection.ActiveVertex)) vertices.Add(Selection.ActiveVertex);
            return vertices;
        }

        /// <summary>
        /// Move the selection so that <paramref name="kind"/>'s point lands on <paramref name="target"/>
        /// in <paramref name="space"/>. Returns the status line, or a refusal.
        /// </summary>
        internal string SetSelectionPoint(SelectionPointKind kind, PositionSpace space, Vector3 target)
        {
            SelectionPoint now = SelectionPointOf(kind);
            if (!now.Valid) return "Position: nothing is selected";
            if (space == PositionSpace.Local && !now.LocalValid) return "Position: Local needs a selection on one mesh";
            // RunTransform's refusals before anything is taken back (the 2.0.55 rule).
            if (ToolDragActive) return "Position waits: a move, rotate, scale or stroke is running; finish it first";

            // Carry on the run while its step is still the newest action: the start is where it
            // began, and the step is taken back and made again with the whole difference.
            PositionEdit run = _positionEdit;
            bool carry = run != null && run.Space == space && LastTransform == run.Command;
            if (!carry)
            {
                SelectionPoint median = SelectionPointOf(SelectionPointKind.Median), active = SelectionPointOf(SelectionPointKind.Active);
                run = new PositionEdit
                {
                    Space = space,
                    MedianStart = space == PositionSpace.Global ? median.Global : median.Local,
                    ActiveStart = active.Valid ? (space == PositionSpace.Global ? active.Global : active.Local) : Vector3.zero,
                };
            }
            Vector3 start = kind == SelectionPointKind.Median ? run.MedianStart : run.ActiveStart;
            Vector3 current = space == PositionSpace.Global ? now.Global : now.Local;
            if (target == current) return null;

            TransformCommand command = TransformCommand.WithSessionSettings(this, TransformCommand.Operation.Move, target - start);
            command.Orientation = TransformOrientation.Global;
            command.Proportional = false;
            command.MeshSpace = space == PositionSpace.Local;
            command.MeshSpaceOwner = now.Owner;

            string status;
            if (carry)
            {
                // RerunLastTransform runs the panel's command again; this one replaces it.
                if (!RevertLatestUndo(_lastTransformSerial)) return null;
                _lastTransform = null;
            }
            status = RunTransform(command);
            run.Command = LastTransform;
            _positionEdit = run;
            return status;
        }
    }
}
