using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;
using SelectionMode = BaviGeometry.MeshEditor.Core.SelectionMode;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── HIDE AND REVEAL (Blender's H, Shift+H, Ctrl+H; Docs/30) ──
        //
        // | Command | Blender's rule |
        // |---|---|
        // | Hide (H) | The selected elements of the select mode are hidden, and deselected |
        // | Hide Unselected (Shift+H) | The unselected ones are hidden: the selection is isolated. The owner's addition: the scene's other objects are not drawn while it holds |
        // | Reveal (Ctrl+H) | Everything hidden comes back, selected |
        //
        // One undo step each, with the selection. While anything is hidden, the edited meshes are
        // drawn by the overlay as a plain solid surface of their visible faces (the owner's choice:
        // Unity's renderer cannot leave faces out without a second copy of the mesh).

        int _hiddenSyncedVersion = int.MinValue;

        internal HiddenElements Hidden => EditSet?.Hidden;

        /// <summary>True while any vertex, edge or face is hidden.</summary>
        internal bool HasHidden => Hidden != null && Hidden.Any;

        void CreateHiddenElements()
        {
            var hidden = new HiddenElements(EditSet.Topology, EditSet.Faces);
            EditSet.Hidden = hidden;
            if (Elements != null) Elements.Hidden = hidden;
            _hiddenSyncedVersion = int.MinValue;
        }

        /// <summary>Hide (H): the selected elements of the select mode. Returns the status line.</summary>
        internal string HideSelected() => Hide(false);

        /// <summary>Hide Unselected (Shift+H): everything but the selection, and the scene's other objects. Returns the status line.</summary>
        internal string HideUnselected() => Hide(true);

        string Hide(bool unselected)
        {
            HiddenElements hidden = Hidden;
            if (Elements == null || hidden == null) return null;
            string name = unselected ? "Hide Unselected" : "Hide";
            string busy = HideRefusal();
            if (busy != null) return $"{name} waits: {busy}.";
            Elements.Sync();
            SurfaceTopology topology = Elements.Topology;
            ElementMode mode = SelectMode;
            var chosen = new List<int>();
            if (mode == ElementMode.Vertex)
            {
                for (int w = 0; w < topology.WeldedCount; w++)
                    if (!hidden.IsVertexHidden(w) && Selection.IsSelected(w) != unselected) chosen.Add(w);
            }
            else if (mode == ElementMode.Edge)
            {
                for (int e = 0; e < topology.EdgeCount; e++)
                    if (!topology.IsDiagonal(e) && !hidden.IsEdgeHidden(e) && Elements.IsEdgeSelected(e) != unselected) chosen.Add(e);
            }
            else
            {
                for (int t = 0; t < topology.TriangleCount; t++)
                    if (!hidden.IsTriangleHidden(t) && Elements.IsTriangleSelected(t) != unselected) chosen.Add(t);
            }
            if (chosen.Count == 0)
                return unselected ? $"{name}: everything is selected; nothing to hide" : $"{name}: nothing is selected";

            Selection.PushUndo();
            if (mode == ElementMode.Vertex) hidden.HideVertices(chosen, unselected);
            else if (mode == ElementMode.Edge) hidden.HideEdges(chosen, unselected);
            else hidden.HideFaces(chosen, unselected);
            DeselectHidden(mode);
            SyncHiddenState();
            AfterElementSelectionChanged();
            return $"{name}: {DescribeHidden(hidden)} hidden";
        }

        /// <summary>
        /// Reveal (Ctrl+H): everything hidden comes back and, as Blender's Reveal does by default, is
        /// added to the selection. Returns the status line.
        /// </summary>
        internal string Reveal(bool select = true)
        {
            HiddenElements hidden = Hidden;
            if (Elements == null || hidden == null || !hidden.Any) return "Reveal: nothing is hidden";
            string busy = HideRefusal();
            if (busy != null) return $"Reveal waits: {busy}.";
            string what = DescribeHidden(hidden);
            Selection.PushUndo();
            ElementMode mode = SelectMode;
            List<int> revealed = hidden.RevealAll(mode);
            // The edge and face sets are derived again where nothing was selected explicitly.
            Elements.Hidden = hidden;
            if (select && revealed.Count > 0)
            {
                if (mode == ElementMode.Vertex)
                {
                    var vertices = new List<int>(Selection.Selected);
                    vertices.AddRange(revealed);
                    Selection.ReplaceAll(vertices, Selection.ActiveVertex);
                }
                else if (mode == ElementMode.Edge) Elements.ApplyEdges(revealed, SelectionMode.Add);
                else Elements.ApplyTriangles(revealed, SelectionMode.Add);
            }
            SyncHiddenState();
            AfterElementSelectionChanged();
            return $"Reveal: {what} shown again";
        }

        /// <summary>Why hiding cannot run now (a drag or a stroke is live), or null.</summary>
        string HideRefusal()
        {
            if (ToolDragActive) return "a move, rotate, scale or stroke is running; finish it first";
            if (InOwnerContext) return "a mesh view is open";
            return null;
        }

        /// <summary>Hidden elements are deselected (Blender): the primary set is put again without them.</summary>
        void DeselectHidden(ElementMode mode)
        {
            SurfaceTopology topology = Elements.Topology;
            if (mode == ElementMode.Vertex)
            {
                // ReplaceAll keeps only what may be selected, and a hidden vertex may not.
                Selection.ReplaceAll(new List<int>(Selection.Selected), Selection.ActiveVertex);
                Elements.Hidden = Hidden;
                return;
            }
            if (mode == ElementMode.Edge)
            {
                var edges = new List<int>();
                for (int e = 0; e < topology.EdgeCount; e++) if (Elements.IsEdgeSelected(e) && Elements.CanSelectEdge(e)) edges.Add(e);
                if (Elements.ActiveEdge >= 0 && edges.Remove(Elements.ActiveEdge)) edges.Add(Elements.ActiveEdge);
                Elements.ApplyEdges(edges, SelectionMode.Replace);
                return;
            }
            var triangles = new List<int>();
            for (int t = 0; t < topology.TriangleCount; t++) if (Elements.IsTriangleSelected(t) && Elements.CanSelectTriangle(t)) triangles.Add(t);
            if (Elements.ActiveTriangle >= 0 && triangles.Remove(Elements.ActiveTriangle)) triangles.Add(Elements.ActiveTriangle);
            Elements.ApplyTriangles(triangles, SelectionMode.Replace);
        }

        static string DescribeHidden(HiddenElements hidden)
        {
            string faces = hidden.HiddenFaceCount == 1 ? "1 face" : $"{hidden.HiddenFaceCount:N0} faces";
            string vertices = hidden.HiddenVertexCount == 1 ? "1 vertex" : $"{hidden.HiddenVertexCount:N0} vertices";
            return $"{faces} and {vertices}";
        }

        /// <summary>
        /// Bring everything that follows the hidden elements up to date with them, when they changed
        /// (a hide, a reveal, an undo or redo of one): picking, the tool mask, the overlay, and which
        /// renderers are drawn. Cheap when nothing changed; the Scene view calls it on every event.
        /// </summary>
        internal void SyncHiddenState()
        {
            if (EditSet == null) return;
            HiddenElements hidden = Hidden;
            // A mesh view draws without the overlay, so the renderers follow it too.
            int version = unchecked((hidden?.Version ?? -1) * 4 + (InOwnerContext ? 1 : 0) + (Overlay != null ? 2 : 0));
            if (version == _hiddenSyncedVersion) return;
            _hiddenSyncedVersion = version;
            bool any = hidden != null && hidden.Any;

            EditableMeshData data = EditSet.Data;
            data.TriangleHidden = any ? hidden.IsTriangleHidden : (System.Func<int, bool>)null;
            data.VertexHidden = any ? hidden.IsVertexHidden : (System.Func<int, bool>)null;
            foreach (MeshEditOwner owner in EditSet.Owners)
            {
                bool has = false;
                if (any)
                {
                    for (int w = data.OwnerWeldedOffsets[owner.Id]; w < data.OwnerWeldedOffsets[owner.Id + 1] && !has; w++) has = hidden.IsVertexHidden(w);
                    for (int t = data.OwnerTriangleOffsets[owner.Id]; t < data.OwnerTriangleOffsets[owner.Id + 1] && !has; t++) has = hidden.IsTriangleHidden(t);
                }
                owner.HasHidden = has;
            }
            InvalidateToolMaskCache();
            Proportional?.MarkDirty();
            MarkOverlayDirty();
            ApplyHiddenRenderers();
            SceneView.RepaintAll();
        }

        /// <summary>
        /// The renderers switched off while something is hidden: the edited meshes (the overlay draws
        /// their visible faces) when the overlay can draw them, and the scene's other objects while
        /// the selection is isolated.
        /// </summary>
        void ApplyHiddenRenderers()
        {
            HiddenElements hidden = Hidden;
            var wanted = new List<Renderer>();
            var joined = new HashSet<Renderer>();
            foreach (MeshEditOwner owner in EditSet.Owners)
                if (owner.JoinedFrom != null) foreach (Renderer r in owner.JoinedFrom) if (r != null) joined.Add(r);
            if (hidden != null && hidden.Any)
            {
                var edited = new HashSet<Renderer>();
                foreach (MeshEditOwner owner in EditSet.Owners) if (owner.Renderer != null) edited.Add(owner.Renderer);
                if (Overlay != null && !InOwnerContext) wanted.AddRange(edited);
                // The scene is read once, when isolating starts; what is added to it later stays drawn.
                if (hidden.Isolating)
                {
                    if (HiddenRenderers.Isolated == null) HiddenRenderers.Isolated = HiddenRenderers.OthersInScene(edited);
                    wanted.AddRange(HiddenRenderers.Isolated);
                }
            }
            if (hidden == null || !hidden.Any || !hidden.Isolating) HiddenRenderers.Isolated = null;
            HiddenRenderers.Apply(wanted, joined);
        }

        // ── Loops stop at hidden elements (Blender's walkers skip them) ──

        /// <summary>
        /// Of a loop's or ring's visible edges, the run joined to <paramref name="clicked"/>: a loop's
        /// edges join at a shared vertex, a ring's across a visible face. A hidden stretch cuts the
        /// walk there, as Blender's walk stops at a hidden element. The clicked edge stays last.
        /// </summary>
        List<int> KeepJoinedToClicked(List<int> edges, int clicked, bool ring)
        {
            SurfaceTopology topology = Elements.Topology;
            SessionFaces faces = Elements.Faces;
            var parent = new int[edges.Count];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            var firstAt = new Dictionary<int, int>();
            for (int i = 0; i < edges.Count; i++)
            {
                int e = edges[i];
                if (!ring)
                {
                    Join(parent, firstAt, topology.EdgeV0[e], i);
                    Join(parent, firstAt, topology.EdgeV1[e], i);
                    continue;
                }
                int c = topology.EdgeCorner[e];
                if (c < 0) continue;
                int twin = topology.Twin[c];
                foreach (int corner in twin >= 0 ? new[] { c, twin } : new[] { c })
                {
                    int t = corner / 3;
                    if (Hidden.IsTriangleHidden(t)) continue;
                    Join(parent, firstAt, faces != null ? faces.FaceOfTriangle(t) : t, i);
                }
            }
            int at = edges.LastIndexOf(clicked);
            if (at < 0) return edges;
            int root = Find(parent, at);
            var kept = new List<int>(edges.Count);
            for (int i = 0; i < edges.Count; i++) if (Find(parent, i) == root) kept.Add(edges[i]);
            return kept;
        }

        /// <summary>Of a face loop's visible faces, the run joined (across shared edges) to a face of <paramref name="clicked"/>.</summary>
        List<int> KeepFacesJoinedToClicked(List<int> triangles, int clicked)
        {
            SurfaceTopology topology = Elements.Topology;
            SessionFaces faces = Elements.Faces;
            System.Func<int, int> faceOf = t => faces != null ? faces.FaceOfTriangle(t) : t;
            var index = new Dictionary<int, int>();   // face -> its slot
            var visible = new List<int>();
            foreach (int t in triangles)
            {
                if (Hidden.IsTriangleHidden(t)) continue;
                int f = faceOf(t);
                if (index.ContainsKey(f)) continue;
                index[f] = visible.Count;
                visible.Add(t);
            }
            var parent = new int[visible.Count];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            foreach (KeyValuePair<int, int> pair in index)
            {
                int face = pair.Key;
                int start = faces != null ? faces.FaceTriangleStart(face) : face;
                int end = faces != null ? faces.FaceTriangleEnd(face) : face + 1;
                for (int i = start; i < end; i++)
                {
                    int t = faces != null ? faces.FaceTriangleAt(i) : i;
                    for (int k = 0; k < 3; k++)
                    {
                        int twin = topology.Twin[t * 3 + k];
                        if (twin < 0) continue;
                        if (index.TryGetValue(faceOf(twin / 3), out int other)) Union(parent, pair.Value, other);
                    }
                }
            }
            int c = topology.EdgeCorner[clicked];
            int root = -1;
            if (c >= 0)
            {
                int tw = topology.Twin[c];
                foreach (int corner in tw >= 0 ? new[] { c, tw } : new[] { c })
                    if (index.TryGetValue(faceOf(corner / 3), out int slot)) { root = Find(parent, slot); break; }
            }
            if (root < 0) return visible;
            var kept = new List<int>(visible.Count);
            for (int i = 0; i < visible.Count; i++) if (Find(parent, i) == root) kept.Add(visible[i]);
            return kept;
        }

        static void Join(int[] parent, Dictionary<int, int> firstAt, int key, int i)
        {
            if (firstAt.TryGetValue(key, out int other)) Union(parent, i, other);
            else firstAt[key] = i;
        }

        static int Find(int[] parent, int i)
        {
            while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; }
            return i;
        }

        static void Union(int[] parent, int a, int b)
        {
            a = Find(parent, a);
            b = Find(parent, b);
            if (a != b) parent[a] = b;
        }

        // ── Through a topology operation (Docs/30: what is hidden stays hidden) ──

        void GatherCarriedHidden(TopologyCarry carry)
        {
            HiddenElements hidden = Hidden;
            if (hidden == null || !hidden.Any) return;
            SurfaceTopology topology = EditSet.Topology;
            carry.HiddenVertices = new HashSet<int>();
            carry.HiddenEdges = new HashSet<long>();
            carry.HiddenTriangles = new HashSet<int>();
            for (int w = 0; w < topology.WeldedCount; w++) if (hidden.IsVertexHidden(w)) carry.HiddenVertices.Add(w);
            for (int e = 0; e < topology.EdgeCount; e++)
                if (hidden.IsEdgeHidden(e)) carry.HiddenEdges.Add(EdgeKey(topology.EdgeV0[e], topology.EdgeV1[e]));
            for (int t = 0; t < topology.TriangleCount; t++) if (hidden.IsTriangleHidden(t)) carry.HiddenTriangles.Add(t);
            carry.HiddenIsolating = hidden.Isolating;
        }

        void LoadCarriedHidden(TopologyCarry carry)
        {
            HiddenElements hidden = Hidden;
            if (hidden == null || carry.HiddenTriangles == null) return;
            SurfaceTopology topology = EditSet.Topology;
            var vertices = new List<int>();
            for (int w = 0; w < carry.WeldedNewToOld.Length; w++)
            {
                int old = carry.WeldedNewToOld[w];
                if (old >= 0 && carry.HiddenVertices.Contains(old)) vertices.Add(w);
            }
            var edges = new List<int>();
            for (int e = 0; e < topology.EdgeCount; e++)
            {
                int a = carry.WeldedNewToOld[topology.EdgeV0[e]], b = carry.WeldedNewToOld[topology.EdgeV1[e]];
                if (a >= 0 && b >= 0 && carry.HiddenEdges.Contains(EdgeKey(a, b))) edges.Add(e);
            }
            var triangles = new List<int>();
            for (int t = 0; t < carry.TriangleNewToOld.Length; t++)
            {
                int old = carry.TriangleNewToOld[t];
                if (old >= 0 && carry.HiddenTriangles.Contains(old)) triangles.Add(t);
            }
            hidden.LoadCarried(vertices, edges, triangles, carry.HiddenIsolating);
            _hiddenSyncedVersion = int.MinValue;
        }
    }
}
