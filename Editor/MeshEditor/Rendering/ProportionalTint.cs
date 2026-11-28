using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using BaviGeometry.MeshEditor.TransformTools;

namespace BaviGeometry.MeshEditor.Rendering
{
    /// <summary>
    /// THE TINT IS WHAT MOVES. The vertex dots show each vertex's proportional weight; this fills
    /// them from the same parts a transform pressed now would write (TransformTools/TransformReach),
    /// so the tint follows the mask, Side Lock X, Connected Only and the mirror planes exactly as
    /// the drag does. It used to measure a mirror field of its own: always straight-line, always
    /// the exact pairing, X mirrored under Side Lock X, no mask, the planes merged by largest
    /// weight where the drag averaged them.
    ///
    /// ONE VALUE PER VERTEX: what the drag applies to it. A vertex with several parts (its own
    /// and a carried one, near a mirror plane) is moved by their weighted average, sum w² / sum w
    /// (DragCache.ApplyAveragedPositions, for a move no plane flips), so that is the value shown.
    /// It is drawn in the mirror colour only where its carried parts outweigh its own in that
    /// average; a vertex near the plane on the selection's side keeps its own colour.
    ///
    /// Both renderers (the GPU one and the GL fallback) read it. Inside a mesh view nothing is
    /// tinted: the field is indexed by the whole session's vertices.
    /// </summary>
    internal static class ProportionalTint
    {
        // Pooled across repaints, sized by the largest field so far; given back at the session's
        // end (DropPools).
        static List<TransformReach.Part> _parts = new List<TransformReach.Part>();
        static HashSet<int> _scratch = new HashSet<int>();
        static Dictionary<int, int> _slotOf = new Dictionary<int, int>();
        static List<int> _receivers = new List<int>();
        static List<float> _sumW = new List<float>();
        static List<float> _sumW2 = new List<float>();
        static List<float> _sumCarriedW2 = new List<float>();

        /// <summary>
        /// The session's end: the pools go. Main thread, between repaints, like every caller.
        /// MeshEditorSceneViewHandler.DropToolsAfterSession calls it.
        /// </summary>
        internal static void DropPools()
        {
            _parts = new List<TransformReach.Part>();
            _scratch = new HashSet<int>();
            _slotOf = new Dictionary<int, int>();
            _receivers = new List<int>();
            _sumW = new List<float>();
            _sumW2 = new List<float>();
            _sumCarriedW2 = new List<float>();
        }

        /// <summary>
        /// Fill <paramref name="direct"/> (shown in the vertex's own colour) and
        /// <paramref name="mirrored"/> (shown in the mirror colour), each zeroed by the caller and
        /// at least <paramref name="count"/> long; a vertex gets a value in one of the two.
        /// Selected vertices are left at 0: their own mark shows them. Every vertex written is
        /// appended to <paramref name="touched"/> when it is given, so a caller can clear just those next time.
        /// </summary>
        internal static void Fill(MeshEditorSession session, float[] direct, float[] mirrored, int count, List<int> touched = null)
        {
            if (!Resolve(session)) return;
            for (int i = 0; i < _receivers.Count; i++)
            {
                int v = _receivers[i];
                if ((uint)v >= (uint)count) continue;
                float shown = _sumW2[i] / _sumW[i];
                if (CarriedDominates(i)) mirrored[v] = shown;
                else direct[v] = shown;
                touched?.Add(v);
            }
        }

        /// <summary>The same, into dictionaries (the GL fallback emits only the vertices with a tint).</summary>
        internal static void Fill(MeshEditorSession session, Dictionary<int, float> direct, Dictionary<int, float> mirrored)
        {
            direct.Clear();
            mirrored.Clear();
            if (!Resolve(session)) return;
            for (int i = 0; i < _receivers.Count; i++)
            {
                float shown = _sumW2[i] / _sumW[i];
                if (CarriedDominates(i)) mirrored[_receivers[i]] = shown;
                else direct[_receivers[i]] = shown;
            }
        }

        /// <summary>The carried parts' share of the average is larger than the vertex's own.</summary>
        static bool CarriedDominates(int i) => _sumCarriedW2[i] > _sumW2[i] - _sumCarriedW2[i];

        /// <summary>Collect the parts and reduce each receiver to its sums. False when nothing is tinted.</summary>
        static bool Resolve(MeshEditorSession session)
        {
            _slotOf.Clear();
            _receivers.Clear();
            _sumW.Clear();
            _sumW2.Clear();
            _sumCarriedW2.Clear();
            if (!session.Proportional.Enabled || session.InOwnerContext) return false;
            TransformReach.Collect(session, session.Proportional.Field, _parts, _scratch);
            VertexSelection selection = session.Selection;
            for (int i = 0; i < _parts.Count; i++)
            {
                TransformReach.Part p = _parts[i];
                if (selection.IsSelected(p.Receiver)) continue;
                if (!_slotOf.TryGetValue(p.Receiver, out int slot))
                {
                    slot = _receivers.Count;
                    _slotOf.Add(p.Receiver, slot);
                    _receivers.Add(p.Receiver);
                    _sumW.Add(0f);
                    _sumW2.Add(0f);
                    _sumCarriedW2.Add(0f);
                }
                float w2 = p.Weight * p.Weight;
                _sumW[slot] += p.Weight;
                _sumW2[slot] += w2;
                if (p.Axis >= 0) _sumCarriedW2[slot] += w2;
            }
            return _receivers.Count > 0;
        }
    }
}
