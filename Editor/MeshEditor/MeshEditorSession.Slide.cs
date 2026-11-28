using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.TransformTools;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── SLIDE (Docs/32) ──
        //
        // | Piece | What |
        // |---|---|
        // | BuildSlideSetup | The selection's slide on each mesh's walk mesh (its polygons where known, Docs/25): Edge Slide's two sides per vertex, or Vertex Slide's edges |
        // | RunSlide | A slide by value: a typed slide's command, the Adjust panel's rerun, later the AI API |
        //
        // A mesh whose selection cannot edge-slide is left out, as Blender leaves out an object in
        // multi-object editing; the slide fails only when no mesh can slide.

        /// <summary>
        /// The slide of the selection now, in the edit space, or null when nothing can slide this
        /// way (Edge Slide: no selected vertex with one or two selected edges on one or two
        /// polygons; Vertex Slide: nothing selected). The sides are not yet turned toward the mouse
        /// (<see cref="SlideSetup.BeginMouse"/>).
        /// </summary>
        internal SlideSetup BuildSlideSetup(bool vertexSlide)
        {
            if (Elements == null || Selection == null || !Selection.HasSelection) return null;
            Elements.Sync();
            SurfaceTopology topology = Elements.Topology;
            EditableMeshData data = EditSet.Data;
            Vector3[] welded = data.WeldedPositions;
            ElementMode mode = SelectMode;

            var slideWelded = new List<int>();
            var start = new List<Vector3>();
            var sideA = new List<Vector3>();
            var sideB = new List<Vector3>();
            var edgeLength = new List<float>();
            var loop = new List<int>();
            var targetStart = new List<int> { 0 };
            var targets = new List<Vector3>();
            int loops = 0;

            for (int owner = 0; owner < EditSet.Owners.Count; owner++)
            {
                int first = data.OwnerWeldedOffsets[owner], end = data.OwnerWeldedOffsets[owner + 1];
                bool any = false;
                for (int w = first; w < end && !any; w++) any = Selection.IsSelected(w);
                if (!any) continue;

                OwnerWalk walk = WalkFor(owner);
                int[] pointWelded = WalkPointWelded(walk, owner);
                var positions = new Vector3[pointWelded.Length];
                for (int p = 0; p < positions.Length; p++) if (pointWelded[p] >= 0) positions[p] = welded[pointWelded[p]];
                bool Selected(int p) => pointWelded[p] >= 0 && Selection.IsSelected(pointWelded[p]);

                if (!vertexSlide)
                {
                    EdgeSlideSides sides = EdgeSlideSides.Build(walk.Mesh, positions, Selected, e => WalkEdgeWasSelected(walk, e, mode));
                    if (sides == null) continue;
                    for (int i = 0; i < sides.Count; i++)
                    {
                        int p = sides.Point[i];
                        slideWelded.Add(pointWelded[p]);
                        start.Add(positions[p]);
                        sideA.Add(sides.SideA[i]);
                        sideB.Add(sides.SideB[i]);
                        edgeLength.Add(sides.EdgeLength[i]);
                        loop.Add(loops + sides.Loop[i]);
                    }
                    loops += sides.LoopCount;
                    continue;
                }

                // Vertex Slide: each selected vertex toward the far end of each of its edges (not
                // to a hidden vertex), or nowhere when it has none.
                PolygonMesh mesh = walk.Mesh;
                HiddenElements hidden = EditSet.Hidden;
                for (int p = 0; p < mesh.PointCount; p++)
                {
                    if (!Selected(p)) continue;
                    int before = targets.Count;
                    for (int k = 0; k < mesh.PointEdgeCount(p); k++)
                    {
                        int other = mesh.OtherEnd(mesh.PointEdge(p, k), p);
                        int ow = pointWelded[other];
                        if (ow < 0 || (hidden != null && hidden.IsVertexHidden(ow))) continue;
                        targets.Add(positions[other]);
                    }
                    if (targets.Count == before) targets.Add(positions[p]);
                    slideWelded.Add(pointWelded[p]);
                    start.Add(positions[p]);
                    targetStart.Add(targets.Count);
                }
            }

            if (slideWelded.Count == 0) return null;
            var setup = new SlideSetup
            {
                Kind = vertexSlide ? SlideSetup.SlideKind.Vertex : SlideSetup.SlideKind.Edge,
                Count = slideWelded.Count,
                Welded = slideWelded.ToArray(),
                Start = start.ToArray(),
            };
            if (vertexSlide)
            {
                setup.TargetStart = targetStart.ToArray();
                setup.Targets = targets.ToArray();
                setup.Chosen = new int[setup.Count];
            }
            else
            {
                setup.SideA = sideA.ToArray();
                setup.SideB = sideB.ToArray();
                setup.EdgeLength = edgeLength.ToArray();
                setup.Loop = loop.ToArray();
                setup.LoopCount = loops;
            }
            setup.IndexWelded();
            return setup;
        }

        /// <summary>Each walk point's welded vertex, or -1 for a point no triangle uses.</summary>
        int[] WalkPointWelded(OwnerWalk walk, int owner)
        {
            SurfaceTopology topology = Elements.Topology;
            EditableMeshData data = EditSet.Data;
            var result = new int[walk.Mesh.PointCount];
            for (int p = 0; p < result.Length; p++) result[p] = -1;
            for (int t = data.OwnerTriangleOffsets[owner]; t < data.OwnerTriangleOffsets[owner + 1]; t++)
                for (int k = 0; k < 3; k++)
                {
                    int c = 3 * t + k;
                    int point = walk.PointOf(topology, c);
                    if (point >= 0 && point < result.Length && result[point] < 0) result[point] = topology.CornerVertex[c];
                }
            return result;
        }

        /// <summary>
        /// The slide of a command by value: the one its modal made (the sides turned toward the mouse,
        /// the vertex the mouse read), or a new one without a mouse (Edge Slide first, Vertex Slide when
        /// the edges cannot slide; each string keeps its first sides, Even reads the first vertex).
        /// </summary>
        SlideSetup SlideFor(TransformCommand command)
        {
            if (command.Setup != null) return command.Setup;
            SlideSetup setup = command.SlideKind == SlideSetup.SlideKind.Vertex ? null : BuildSlideSetup(false);
            if (setup == null) setup = BuildSlideSetup(true);
            if (setup != null) command.SlideKind = setup.Kind;
            return setup;
        }

        /// <summary>Rename the newest undo step: a move that became a slide (G during G) is one step, named for what it did.</summary>
        internal void RelabelLatestUndo(long serial, string description)
        {
            int last = _undoStack.Count - 1;
            if (last < 0 || _undoStack[last].Serial != serial) return;
            UndoEntry entry = _undoStack[last];
            entry.Description = description;
            _undoStack[last] = entry;
        }

        /// <summary>The newest undo step's name (tests).</summary>
        internal string LatestUndoDescription => _undoStack.Count > 0 ? _undoStack[_undoStack.Count - 1].Description : null;
    }
}
