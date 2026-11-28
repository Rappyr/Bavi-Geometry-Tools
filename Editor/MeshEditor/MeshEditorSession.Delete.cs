using System;
using System.Collections.Generic;
using System.Diagnostics;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// THE DELETE COMMAND (Docs/24, "Delete"): Shift+X and the Delete block of the Shift+right-click
    /// menu (<see cref="DeleteMenu"/>) come here.
    ///
    /// | Step | What | Where |
    /// |---|---|---|
    /// | 1 | Refuse while an operation may not run (a stroke, a modal transform, a mesh view, Prefab Mode) or when the selection gives no face | <see cref="DeleteRefusal"/> |
    /// | 2 | The faces: from the selection by the item and the select mode, whole polygons where known | <see cref="DeleteSelection"/> |
    /// | 3 | One plan per mesh with faces to remove (<c>TopologyPlanner.DeleteFaces</c>): its triangles without those faces, its vertices without the ones only they used. Vertices loose in the file stay (decision S5) | <see cref="DeleteSelected"/> |
    /// | 4 | A mesh left with no faces refuses the whole Delete, with the way to hide it instead (decision S4) | <see cref="DeleteSelected"/> |
    /// | 5 | One operation over every mesh with faces to remove, one re-entry, one Ctrl+Z | <see cref="ApplyTopology"/> |
    /// | 6 | Nothing selected afterwards (Blender clears it; decision S14), with no undo step, so Ctrl+Z goes straight back across the Delete | <see cref="ClearSelectionWithoutUndo"/> |
    ///
    /// Nothing is written: the exit review writes the meshes' next versions.
    /// </summary>
    public partial class MeshEditorSession
    {
        /// <summary>
        /// Test seam: shows the refusal of a Delete that would leave a mesh with no faces, as
        /// (title, message). Null shows Unity's dialog. Tests set it and set it back.
        /// </summary>
        internal static Action<string, string> DeleteRefusalDialog;

        /// <summary>The operation's name for menus, the status line, the review and the undo question.</summary>
        internal static string DeleteLabel(DeleteKind kind) =>
            kind == DeleteKind.Vertices ? "Delete Vertices" : kind == DeleteKind.Edges ? "Delete Edges" : "Delete Faces";

        /// <summary>
        /// The session triangles <paramref name="kind"/> would remove now, whole faces (<see cref="DeleteSelection"/>).
        /// Only the selection the edits reach counts: a mesh whose Edits box is off, or a vertex its
        /// material limit leaves out, keeps its faces, as it keeps its positions under G. The
        /// selection tools never select there, but a selection made before the box was unticked
        /// stays (the experience review of 2026-10-10).
        /// </summary>
        internal bool[] TrianglesToDelete(DeleteKind kind)
        {
            SurfaceTopology topology = EditSet.Topology;
            var vertexSelected = new bool[topology.WeldedCount];
            foreach (int w in Selection.Selected)
                if ((uint)w < (uint)vertexSelected.Length && EditSet.CanSelectVertex(w)) vertexSelected[w] = true;
            ElementMode mode = SelectMode;
            ElementSelection elements = Elements;
            Func<int, bool> edgeSelected = elements != null ? e => elements.IsEdgeSelected(e) && elements.CanSelectEdge(e) : (Func<int, bool>)null;
            Func<int, bool> triangleSelected = elements != null ? t => elements.IsTriangleSelected(t) && elements.CanSelectTriangle(t) : (Func<int, bool>)null;
            return DeleteSelection.Triangles(kind, mode, topology, EditSet.Faces, vertexSelected, edgeSelected, triangleSelected);
        }

        /// <summary>
        /// Why <paramref name="kind"/> cannot run now, in the words its greyed menu item shows
        /// ("a stroke is running; finish it first", "no face is selected"); null when it can, with
        /// the triangles it would remove in <paramref name="triangles"/>.
        /// </summary>
        internal string DeleteRefusal(DeleteKind kind, out bool[] triangles)
        {
            triangles = null;
            string busy = TopologyRefusal();
            if (busy != null) return busy;
            triangles = TrianglesToDelete(kind);
            foreach (bool doomed in triangles) if (doomed) return null;
            triangles = null;
            return NothingToDelete(kind);
        }

        string NothingToDelete(DeleteKind kind)
        {
            // The same first words on every item when the reason is the selection as a whole
            // (the experience review of 2026-10-10: with nothing selected, Edges said "no edge has
            // both its ends selected" and Faces "no face has all its corners selected").
            if (!Selection.HasSelection) return "nothing is selected";
            bool reached = false;
            foreach (int w in Selection.Selected)
                if (EditSet.CanSelectVertex(w)) { reached = true; break; }
            if (!reached) return "edits do not reach the selection (Edits box or material limit)";
            ElementMode mode = SelectMode;
            switch (kind)
            {
                case DeleteKind.Vertices:
                    return "no face uses the selected vertices";
                case DeleteKind.Edges:
                    return mode == ElementMode.Vertex ? "no edge has both its ends selected" : "no edge is selected";
                default:
                    return mode == ElementMode.Vertex ? "no face has all its corners selected"
                        : mode == ElementMode.Edge ? "no face has all its sides selected" : "no face is selected";
            }
        }

        /// <summary>
        /// Delete Vertices, Edges or Faces (the class summary's steps). Returns what happened: the
        /// session the Delete started (now the running one), or why nothing changed, which the
        /// status line and the run log also say.
        /// </summary>
        internal TopologyEditResult DeleteSelected(DeleteKind kind)
        {
            string label = DeleteLabel(kind);
            var clock = Stopwatch.StartNew();
            string refusal = DeleteRefusal(kind, out bool[] doomed);
            if (refusal != null)
            {
                string text = $"{label} was not done: {refusal}.";
                ReportStatus(text);
                return TopologyEditResult.Refused(text);
            }

            // One plan per mesh with faces to remove.
            var plans = new List<OwnerTopologyPlan>();
            var emptied = new List<string>();
            EditableMeshData data = EditSet.Data;
            for (int o = 0; o < EditSet.Owners.Count; o++)
            {
                int first = data.OwnerTriangleOffsets[o], end = data.OwnerTriangleOffsets[o + 1];
                bool any = false;
                for (int t = first; t < end && !any; t++) any = doomed[t];
                if (!any) continue;
                MeshEditOwner owner = EditSet.Owners[o];
                var selected = new bool[end - first];
                Array.Copy(doomed, first, selected, 0, selected.Length);
                TopologyInput input = TopologyInput.FromMesh(owner.WorkingMesh);
                // Known polygons go whole (the planner expands again; the faces are whole already).
                int[] faceOf = owner.Polygons != null ? TopologyPlanner.FacesFromPolygons(owner.Polygons) : null;
                bool[] faces = faceOf == null ? selected : TopologyPlanner.FacesOfTriangles(selected, faceOf, FaceCountOf(faceOf));
                TopologyPlan plan = TopologyPlanner.DeleteFaces(input, faces, faceOf);
                if (plan.TriangleCount == 0) emptied.Add(OwnerName(owner));
                plans.Add(new OwnerTopologyPlan(o, plan));
            }
            Log?.Line($"{label}: plans for {plans.Count} mesh(es) in {clock.Elapsed.TotalMilliseconds:F1} ms");

            // Decision S4: never an empty mesh. The whole Delete is refused, and the way to hide
            // the mesh is offered instead: its renderer switched off, never its GameObject, which
            // would also stop what hangs under it, such as PhysBones (Docs/24, rule 11; the
            // experience review of 2026-10-10 found the dialog offering the object too).
            if (emptied.Count > 0)
            {
                string names = string.Join(", ", emptied.ConvertAll(n => "'" + n + "'"));
                bool one = emptied.Count == 1;
                string text = $"{label} was not done: it would leave {names} with no faces. Switch {(one ? "its renderer" : "their renderers")} off instead.";
                ReportStatus(text);
                ShowDeleteRefusal(label,
                    $"{label} would leave {names} with no faces, and a Unity mesh needs at least one. Nothing was deleted.\n\nTo " +
                    $"hide {(one ? "it" : "them")} instead, switch {(one ? "its renderer" : "their renderers")} off: leave edit mode " +
                    $"(Tab), then untick the {(one ? "renderer's" : "renderers'")} box in the Inspector. Leave the object itself " +
                    "on: switching it off also switches off the objects under it, such as PhysBones. The mesh file is not changed.");
                return TopologyEditResult.Refused(text);
            }

            TopologyEditResult result = ApplyTopology(plans, label, MeshOperation.Delete);
            if (result.Applied) result.Session.ClearSelectionWithoutUndo();
            return result;
        }

        static int FaceCountOf(int[] faceOf)
        {
            int max = -1;
            foreach (int f in faceOf) if (f > max) max = f;
            return max + 1;
        }

        static void ShowDeleteRefusal(string title, string message)
        {
            if (DeleteRefusalDialog != null) { DeleteRefusalDialog(title, message); return; }
            EditorUtility.DisplayDialog(title, message, "OK");
        }

        /// <summary>
        /// Nothing selected, in every select mode, with no undo step: what a Delete leaves. The
        /// session a Delete starts has an empty history, so the next Ctrl+Z resumes the session
        /// before the Delete, with its selection as it was.
        /// </summary>
        internal void ClearSelectionWithoutUndo()
        {
            if (Elements != null)
                Elements.LoadCarried(Elements.Mode, Array.Empty<int>(), -1, Array.Empty<int>(), -1, Array.Empty<int>(), -1);
            else
                Selection.ReplaceAll(Array.Empty<int>(), -1);
            MarkOverlayDirty();
            AfterElementSelectionChanged();
        }
    }
}
