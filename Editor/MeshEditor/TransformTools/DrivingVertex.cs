using BaviGeometry.MeshEditor.Core;

namespace BaviGeometry.MeshEditor.TransformTools
{
    /// <summary>
    /// WHICH VERTEX'S FRAME A TRANSFORM IS AIMED BY. One frame converts a whole single-mesh drag
    /// (Docs/20, Option B step 2), and the gizmo is drawn in it. The gizmo asks every repaint
    /// (PivotResolver) and the drag asks at the press (DragCache); both ask this, so the two
    /// halves of one drag cannot sit in two bone frames. They used to answer separately, and with
    /// proportional editing on they parted: the drag took the first vertex of the field, which
    /// lists the selection in ascending index and then whatever the radius reached.
    ///
    /// The answer is always a SELECTED vertex while there is a selection. The selection is what
    /// the user aimed at, the pivot is drawn from it, and the proportional field is centred on
    /// it. A vertex the field only reached never chooses, so growing the radius in the middle of
    /// a transform cannot turn the frame.
    ///
    /// | Step | The vertex | Why |
    /// |---|---|---|
    /// | 1 | The active vertex, if it is selected and the tool mask lets it through | The vertex the user was looking at, and it moves |
    /// | 2 | The first selected vertex the mask lets through, in the selection's own order | It moves |
    /// | 3 | Every selected vertex masked out: the active vertex if it drives a partner on a live plane, else the first selected vertex that does, X before Y before Z | A partner's write is its driver's delta mirrored, converted through the driver's frame |
    /// | 4 | The active vertex if it is selected, else the first selected vertex | Nothing selected moves itself; the field around it may |
    /// </summary>
    internal static class DrivingVertex
    {
        /// <summary>The driving vertex (welded), or -1 with nothing selected.</summary>
        internal static int Resolve(MeshEditorSession session)
        {
            VertexSelection selection = session.Selection;
            // Null when nothing restricts the tools: the ordinary case.
            float[] mask = session.GetToolMaskWeights();

            int active = selection.ActiveVertex;
            bool activeSelected = active >= 0 && selection.IsSelected(active);
            if (activeSelected && Moves(active, mask)) return active;

            int first = -1;
            foreach (int w in selection.Selected)
            {
                if (first < 0) first = w;
                if (Moves(w, mask)) return w;
            }
            if (first < 0) return -1;

            // Every selected vertex is masked out; a masked-out vertex still drives its partner.
            if (activeSelected && (DrivesAcross(session, 0, active, mask) || DrivesAcross(session, 1, active, mask)
                                   || DrivesAcross(session, 2, active, mask)))
                return active;
            for (int axis = 0; axis < 3; axis++)
                foreach (int w in selection.Selected)
                    if (DrivesAcross(session, axis, w, mask)) return w;
            return activeSelected ? active : first;
        }

        /// <summary>
        /// The mask lets the vertex through. For a selected vertex this is exactly "it writes
        /// itself": its field weight is 1, and no side filter drops a selected vertex.
        /// </summary>
        static bool Moves(int welded, float[] mask)
            => mask == null || ((uint)welded < (uint)mask.Length && mask[welded] >= TransformReach.MinWeight);

        /// <summary>On a live plane the vertex's partner is another vertex, not selected, that the mask lets through.</summary>
        static bool DrivesAcross(MeshEditorSession session, int axis, int welded, float[] mask)
        {
            if (!session.IsMirrorAxisActive(axis)) return false;
            SymmetryMap map = axis == 0 ? session.SymmetryX : axis == 1 ? session.SymmetryY : session.SymmetryZ;
            int partner = map != null ? map.GetMirror(welded) : -1;
            return partner >= 0 && partner != welded && !session.Selection.IsSelected(partner) && Moves(partner, mask);
        }
    }
}
