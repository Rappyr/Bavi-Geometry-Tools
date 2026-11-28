using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;


namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// SPLIT FACES (Y; Docs/24, "Split Faces"): the selected faces come loose from the rest of their
    /// mesh. Every vertex a selected and an unselected face share is copied, byte for byte, and the
    /// selected faces take the copies. Nothing moves until G; then the piece moves alone, and loops,
    /// Select Linked and connected proportional editing stop at the new rim.
    ///
    /// | Step | What | Where |
    /// |---|---|---|
    /// | 1 | Refuse while an operation may not run, or when no whole face is selected | <see cref="SplitFacesRefusal"/> |
    /// | 2 | The faces: the selected ones in face mode; in vertex and edge mode the faces whose corners or sides are all selected (Delete Faces' reading), whole polygons where known | <see cref="DeleteSelection"/> |
    /// | 3 | One plan per mesh whose selected faces share a vertex with the rest (<c>TopologyPlanner.SplitFaces</c>). Faces already apart, or every face of a mesh, need no plan | <see cref="SplitSelectedFaces"/> |
    /// | 4 | One operation, one re-entry, one Ctrl+Z | <see cref="ApplyTopology"/> |
    /// | 5 | The split faces stay selected, and only they: the rim's other side is no longer part of the selection (Blender selects what the split made) | <see cref="SelectFacesWithoutUndo"/> |
    ///
    /// The copies keep their source's normals (rule 1), so the shading across the cut stays smooth
    /// until the piece is moved; Blender would shade the cut sharp. The weld record written with the
    /// next version keeps the piece apart at the next Tab, also when it was not moved.
    /// </summary>
    public partial class MeshEditorSession
    {
        /// <summary>The operation's name for menus, the status line, the review and the undo question. "Split" alone is a shape command (Split L/R).</summary>
        internal const string SplitFacesLabel = "Split Faces";

        /// <summary>
        /// Why Split Faces cannot run now, in the words its greyed menu item shows; null when it can,
        /// with the session triangles that would come loose in <paramref name="triangles"/> (whole faces).
        /// </summary>
        internal string SplitFacesRefusal(out bool[] triangles)
        {
            triangles = null;
            string busy = TopologyRefusal();
            if (busy != null) return busy;
            bool[] chosen = TrianglesToDelete(DeleteKind.Faces);
            foreach (bool selected in chosen)
                if (selected) { triangles = chosen; return null; }
            if (!Selection.HasSelection) return "nothing is selected";
            // A selection only on meshes edits do not reach is no face to act on, but not for want of whole faces.
            foreach (int w in Selection.Selected)
                if (EditSet.CanSelectVertex(w)) return "select whole faces";
            return "edits do not reach the selection (Edits box or material limit)";
        }

        /// <summary>
        /// Split Faces (the class summary's steps). Returns what happened: the session the split
        /// started (now the running one), or why nothing changed, which the status line also says.
        /// </summary>
        internal TopologyEditResult SplitSelectedFaces()
        {
            string refusal = SplitFacesRefusal(out bool[] chosen);
            if (refusal != null)
            {
                string text = $"{SplitFacesLabel} was not done: {refusal}.";
                ReportStatus(text);
                return TopologyEditResult.Refused(text);
            }

            var plans = new List<OwnerTopologyPlan>();
            EditableMeshData data = EditSet.Data;
            for (int o = 0; o < EditSet.Owners.Count; o++)
            {
                int first = data.OwnerTriangleOffsets[o], end = data.OwnerTriangleOffsets[o + 1];
                bool any = false;
                for (int t = first; t < end && !any; t++) any = chosen[t];
                if (!any) continue;
                MeshEditOwner owner = EditSet.Owners[o];
                var selected = new bool[end - first];
                Array.Copy(chosen, first, selected, 0, selected.Length);
                TopologyInput input = TopologyInput.FromMesh(owner.WorkingMesh);
                int[] faceOf = owner.Polygons != null ? TopologyPlanner.FacesFromPolygons(owner.Polygons) : null;
                bool[] faces = faceOf == null ? selected : TopologyPlanner.FacesOfTriangles(selected, faceOf, FaceCountOf(faceOf));
                TopologyPlan plan = TopologyPlanner.SplitFaces(input, faces, faceOf);
                // No vertex shared with the rest: the faces are apart already (or they are the whole
                // mesh). The mesh is left as it is.
                if (plan.RepeatedVertexCount == 0) continue;
                plans.Add(new OwnerTopologyPlan(o, plan));
            }
            if (plans.Count == 0)
            {
                string text = $"{SplitFacesLabel} was not done: the selected faces share no vertex with the rest of their mesh, so they are apart already.";
                ReportStatus(text);
                return TopologyEditResult.Refused(text);
            }

            TopologyEditResult result = ApplyTopology(plans, SplitFacesLabel, MeshOperation.Split);
            // A split keeps every triangle in its place, so the chosen triangles are the new
            // session's piece (and a mesh left alone keeps its selected faces).
            if (result.Applied) result.Session.SelectFacesWithoutUndo(chosen);
            return result;
        }

        /// <summary>
        /// The faces of <paramref name="triangles"/> (session triangles) selected and nothing else, in
        /// the select mode the user is in, with no undo step (the first Ctrl+Z resumes the session
        /// before the operation, selection and all): after Split Faces the split faces, after Separate
        /// the new meshes. Face mode: the faces. Edge mode: their sides (a diagonal is never one).
        /// Vertex mode: their corners, which after a split are the piece's side of the rim.
        /// </summary>
        internal void SelectFacesWithoutUndo(bool[] triangles)
        {
            SurfaceTopology topology = EditSet.Topology;
            if (topology == null || triangles == null || triangles.Length != topology.TriangleCount) return;
            var vertexSet = new HashSet<int>();
            var faceList = new List<int>();
            var edgeSet = new HashSet<int>();
            for (int t = 0; t < triangles.Length; t++)
            {
                if (!triangles[t]) continue;
                faceList.Add(t);
                for (int k = 0; k < 3; k++)
                {
                    vertexSet.Add(topology.CornerVertex[3 * t + k]);
                    int e = topology.CornerEdge[3 * t + k];
                    if (e >= 0) edgeSet.Add(e);
                }
            }
            if (Elements != null)
            {
                var edges = new List<int>();
                foreach (int e in edgeSet)
                    if (Elements.CanSelectEdge(e)) edges.Add(e);
                edges.Sort();
                var vertices = new List<int>(vertexSet);
                vertices.Sort();
                Elements.LoadCarried(Elements.Mode, vertices, -1, edges, -1, faceList, -1);
            }
            else
            {
                var vertices = new List<int>(vertexSet);
                vertices.Sort();
                Selection.ReplaceAll(vertices, -1);
            }
            MarkOverlayDirty();
            AfterElementSelectionChanged();
        }
    }
}
