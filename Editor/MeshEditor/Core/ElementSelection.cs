using System;
using System.Collections.Generic;
using BaviGeometry.Common;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE SELECT MODE AND THE EDGE AND FACE SELECTION (Docs/23, step M3; Docs/25), beside the
    /// vertex selection every tool reads.
    ///
    /// THE VERTEX SET IS ALWAYS THE FLUSHED SELECTION. In edge and face mode the selected edges or
    /// faces are the primary set, and the vertex selection is kept equal to their vertices, so
    /// Move, Rotate, Scale, proportional editing, the mirror highlight and the Weight Tools work
    /// unchanged in every mode. Ids are <see cref="SurfaceTopology"/>'s, fixed for the session.
    ///
    /// A FACE is a polygon of the source file where the mesh's polygons are known
    /// (<see cref="SessionFaces"/>), otherwise a triangle. Selecting one triangle of a polygon
    /// selects the polygon. A diagonal, an edge inside a polygon, is never a selectable edge: Blender
    /// has no such edge.
    ///
    /// | Event | What happens (Blender's rules) |
    /// |---|---|
    /// | An edge or face is selected or deselected here | The primary set changes; the vertex set becomes its vertices (flush down) |
    /// | The vertex set changes elsewhere (select all, grow, linked) | In edge mode an edge is selected when both its ends are; in face mode a face when all its corners are (flush up) |
    /// | Undo and redo | The edges and faces come back exactly as they were (they are recorded with the step), so a ring stays a ring |
    /// | Switch up (vertex to edge to face) | Only complete elements stay selected; the vertex set shrinks to theirs |
    /// | Switch down | Everything stays selected |
    ///
    /// In face mode the selected edges are the sides of the selected faces, kept for drawing. While
    /// polygons are known the face set is kept in every mode, for drawing: in vertex mode a face
    /// whose corners are all selected, in edge mode a face whose sides are all selected, as Blender
    /// draws them; otherwise the overlay derives faces from the vertices per triangle.
    /// </summary>
    public sealed class ElementSelection
    {
        readonly VertexSelection _vertices;
        readonly SurfaceTopology _topology;
        readonly Func<int, bool> _canSelectVertex;
        HiddenElements _hidden;
        readonly uint[] _edgeWords;
        readonly uint[] _triangleWords;
        SessionFaces _faces;
        bool[] _vertexMask;
        uint _flushedCounter;
        bool _current;   // the sets match the vertex set as of _flushedCounter

        public ElementMode Mode { get; private set; }

        /// <summary>Bumped whenever the edge or face sets change: the overlay uploads them then.</summary>
        public int Version { get; private set; }

        public int SelectedEdgeCount { get; private set; }
        public int SelectedTriangleCount { get; private set; }
        public int ActiveEdge { get; private set; } = -1;
        public int ActiveTriangle { get; private set; } = -1;

        internal SurfaceTopology Topology => _topology;
        internal VertexSelection Vertices => _vertices;
        internal SessionFaces Faces => _faces;

        /// <summary>True while the face set is kept in every mode (polygons are known): the overlay draws faces from it.</summary>
        internal bool FacesKeptInEveryMode => _faces != null && _faces.HasPolygons;

        public ElementSelection(VertexSelection vertices, SurfaceTopology topology, Func<int, bool> canSelectVertex, ElementMode mode = ElementMode.Vertex)
        {
            _vertices = vertices ?? throw new ArgumentNullException(nameof(vertices));
            _topology = topology ?? throw new ArgumentNullException(nameof(topology));
            _canSelectVertex = canSelectVertex ?? (_ => true);
            _edgeWords = new uint[(topology.EdgeCount + 31) / 32];
            _triangleWords = new uint[(topology.TriangleCount + 31) / 32];
            _vertices.CaptureElements = CaptureState;
            _vertices.RestoreElements = RestoreState;
            _vertices.PrepareRestore = PrepareRestore;
            Mode = ElementMode.Vertex;
            if (mode != ElementMode.Vertex) SetMode(mode, pushUndo: false);
        }

        /// <summary>
        /// Use <paramref name="faces"/> (polygons where known). The sets are derived again from the
        /// vertex set on the next read, as complete faces.
        /// </summary>
        internal void SetFaces(SessionFaces faces)
        {
            if (faces != null && faces.TriangleCount != _topology.TriangleCount)
                throw new ArgumentException("The faces cover another set of triangles.", nameof(faces));
            _faces = faces;
            _hidden?.SetFaces(faces);
            _current = false;
            Version++;
        }

        /// <summary>
        /// The hidden elements (Docs/30): a hidden edge or face cannot be selected, and an undo step
        /// records and takes back what was hidden with the selection, as Blender's does.
        /// </summary>
        internal HiddenElements Hidden
        {
            get => _hidden;
            set { _hidden = value; _current = false; Version++; }
        }

        // ── Reading ──

        /// <summary>
        /// Bring the edge and face sets in line with the vertex set if it changed elsewhere (flush
        /// up). Cheap when nothing changed. Every reader calls it first.
        /// </summary>
        public void Sync()
        {
            if (Mode == ElementMode.Vertex && !FacesKeptInEveryMode) return;
            if (_current && _vertices.ChangeCounter == _flushedCounter) return;
            DeriveFromVertices(Mode);
            _flushedCounter = _vertices.ChangeCounter;
            _current = true;
        }

        public bool IsEdgeSelected(int edge) { Sync(); return Test(_edgeWords, edge); }
        public bool IsTriangleSelected(int triangle) { Sync(); return Test(_triangleWords, triangle); }

        /// <summary>The selected edges as bit words (bit e of word e / 32), for the overlay. Valid in edge and face mode.</summary>
        internal uint[] EdgeWords { get { Sync(); return _edgeWords; } }

        /// <summary>The selected triangles as bit words, for the overlay. Valid in face mode, and in every mode while polygons are known.</summary>
        internal uint[] TriangleWords { get { Sync(); return _triangleWords; } }

        /// <summary>An edge may be selected when it is not a diagonal and both its ends may be.</summary>
        public bool CanSelectEdge(int edge) => !_topology.IsDiagonal(edge) && (_hidden == null || !_hidden.IsEdgeHidden(edge))
            && _canSelectVertex(_topology.EdgeV0[edge]) && _canSelectVertex(_topology.EdgeV1[edge]);

        /// <summary>A triangle may be selected when its whole face may be: every corner of it.</summary>
        public bool CanSelectTriangle(int triangle) => CanSelectFace(FaceOf(triangle));

        public bool CanSelectFace(int face)
        {
            int[] corner = _topology.CornerVertex;
            FaceRange(face, out int start, out int end);
            for (int i = start; i < end; i++)
            {
                int t = TriangleAt(i);
                if (_hidden != null && _hidden.IsTriangleHidden(t)) return false;
                int c = t * 3;
                if (!_canSelectVertex(corner[c]) || !_canSelectVertex(corner[c + 1]) || !_canSelectVertex(corner[c + 2])) return false;
            }
            return end > start;
        }

        // ── The mode ──

        /// <summary>Switch the select mode by Blender's rules (see the class summary). An undo step is recorded when the selection can shrink.</summary>
        public void SetMode(ElementMode mode, bool pushUndo = true)
        {
            if (mode == Mode) return;
            ElementMode from = Mode;
            if (mode == ElementMode.Vertex)
            {
                Mode = mode;
                _current = false;   // in vertex mode the faces, if kept, follow the vertices
                Version++;
                return;
            }
            if (pushUndo && _vertices.HasSelection && mode > from) _vertices.PushUndo();
            Sync();
            if (from == ElementMode.Vertex)
            {
                // From vertices: complete elements only.
                Mode = mode;
                DeriveFromVertices(mode);
            }
            else if (from == ElementMode.Face)
            {
                // Face to edge: the faces' sides, which the edge set already holds.
                Mode = mode;
                if (FacesKeptInEveryMode) FacesFromEdges();
                else ClearTriangles();
                ActiveTriangle = -1;
            }
            else
            {
                // Edge to face: a face is selected when all its sides are.
                Mode = mode;
                FacesFromEdges();
                EdgesFromTriangles();
            }
            FlushDown(-1);
        }

        // ── Changing the selection ──

        /// <summary>Apply <paramref name="op"/> to <paramref name="edges"/> (edge mode). The vertex set follows. Call <see cref="VertexSelection.PushUndo"/> first.</summary>
        public void ApplyEdges(IReadOnlyList<int> edges, SelectionMode op)
        {
            Sync();
            if (op == SelectionMode.Replace) ClearWords();
            int active = -1;
            foreach (int e in edges)
            {
                if ((uint)e >= (uint)_topology.EdgeCount || !CanSelectEdge(e)) continue;
                if (op == SelectionMode.Subtract) Clear(_edgeWords, e);
                else { Set(_edgeWords, e); active = e; }
            }
            if (active >= 0) ActiveEdge = active;
            else if (ActiveEdge >= 0 && !Test(_edgeWords, ActiveEdge)) ActiveEdge = -1;
            SelectedEdgeCount = Count(_edgeWords);
            if (FacesKeptInEveryMode) FacesFromEdges();
            FlushDown(active >= 0 ? _topology.EdgeV1[active] : -1);
        }

        /// <summary>
        /// Apply <paramref name="op"/> to the faces of <paramref name="triangles"/> (face mode): each
        /// triangle stands for its whole face. The edges and the vertex set follow. Call
        /// <see cref="VertexSelection.PushUndo"/> first.
        /// </summary>
        public void ApplyTriangles(IReadOnlyList<int> triangles, SelectionMode op)
        {
            Sync();
            if (op == SelectionMode.Replace) ClearWords();
            int active = -1;
            foreach (int t in triangles)
            {
                if ((uint)t >= (uint)_topology.TriangleCount) continue;
                int face = FaceOf(t);
                if (!CanSelectFace(face)) continue;
                SetFace(face, op != SelectionMode.Subtract);
                if (op != SelectionMode.Subtract) active = t;
            }
            if (active >= 0) ActiveTriangle = active;
            else if (ActiveTriangle >= 0 && !Test(_triangleWords, ActiveTriangle)) ActiveTriangle = -1;
            SelectedTriangleCount = Count(_triangleWords);
            EdgesFromTriangles();
            FlushDown(active >= 0 ? _topology.CornerVertex[active * 3] : -1);
        }

        /// <summary>Select every selectable element of the mode that is not selected, and deselect the rest. Pushes its own undo step.</summary>
        public void Invert()
        {
            Sync();
            _vertices.PushUndo();
            if (Mode == ElementMode.Vertex) { _vertices.InvertSelectionNoUndo(); return; }
            var flipped = new List<int>();
            if (Mode == ElementMode.Edge)
            {
                for (int e = 0; e < _topology.EdgeCount; e++) if (!Test(_edgeWords, e) && CanSelectEdge(e)) flipped.Add(e);
                ApplyEdges(flipped, SelectionMode.Replace);
            }
            else
            {
                for (int f = 0; f < FaceCount; f++)
                {
                    FaceRange(f, out int start, out int end);
                    if (end > start && !Test(_triangleWords, TriangleAt(start)) && CanSelectFace(f)) flipped.Add(TriangleAt(start));
                }
                ApplyTriangles(flipped, SelectionMode.Replace);
            }
        }

        /// <summary>
        /// The selection a topology operation carried into this session (Docs/24, "What is carried",
        /// row 9), already in this topology's ids: the primary set of <paramref name="mode"/> as it
        /// was where it survived, the vertex set following it as everywhere (flush down; in vertex
        /// mode the vertices are the primary set), and the active elements. Records no undo step: a
        /// new session starts with an empty history.
        /// </summary>
        internal void LoadCarried(ElementMode mode, IReadOnlyCollection<int> vertices, int activeVertex,
            IReadOnlyList<int> edges, int activeEdge, IReadOnlyList<int> triangles, int activeTriangle)
        {
            if (mode != Mode) SetMode(mode, pushUndo: false);
            ClearWords();
            ActiveEdge = -1;
            ActiveTriangle = -1;
            if (Mode == ElementMode.Vertex)
            {
                var selectable = new List<int>(vertices.Count);
                foreach (int w in vertices) if ((uint)w < (uint)_topology.WeldedCount && _canSelectVertex(w)) selectable.Add(w);
                _vertices.ReplaceAll(selectable, selectable.Contains(activeVertex) ? activeVertex : -1);
                _current = false;
                Version++;
                return;
            }
            if (Mode == ElementMode.Edge)
            {
                foreach (int e in edges) if ((uint)e < (uint)_topology.EdgeCount && CanSelectEdge(e)) Set(_edgeWords, e);
                SelectedEdgeCount = Count(_edgeWords);
                if (FacesKeptInEveryMode) FacesFromEdges();
                if (activeEdge >= 0 && Test(_edgeWords, activeEdge)) ActiveEdge = activeEdge;
            }
            else
            {
                foreach (int t in triangles) if ((uint)t < (uint)_topology.TriangleCount && CanSelectFace(FaceOf(t))) Set(_triangleWords, t);
                SelectedTriangleCount = Count(_triangleWords);
                EdgesFromTriangles();
                if (activeTriangle >= 0 && Test(_triangleWords, activeTriangle)) ActiveTriangle = activeTriangle;
            }
            // The vertex set becomes the primary set's vertices; the carried active vertex stays
            // active when it is one of them.
            FlushDown(activeVertex);
        }

        // ── Undo ──

        sealed class Recorded
        {
            public ElementMode Mode;
            public uint[] Edges, Triangles;
            public int ActiveEdge, ActiveTriangle;
            public object Hidden;
        }

        /// <summary>
        /// What an undo step keeps beside the vertices: the primary set exactly, in edge and face
        /// mode, and what was hidden (Docs/30). Null in vertex mode with nothing hidden.
        /// </summary>
        object CaptureState()
        {
            object hidden = _hidden?.Capture();
            if (Mode == ElementMode.Vertex)
                return hidden == null ? null : new Recorded { Mode = Mode, ActiveEdge = -1, ActiveTriangle = -1, Hidden = hidden };
            Sync();
            return new Recorded
            {
                Mode = Mode,
                Edges = (uint[])_edgeWords.Clone(),
                Triangles = (uint[])_triangleWords.Clone(),
                ActiveEdge = ActiveEdge,
                ActiveTriangle = ActiveTriangle,
                Hidden = hidden,
            };
        }

        /// <summary>
        /// Before an undo or redo restores the vertices: take back what was hidden with the step, so
        /// the vertices it selected are selectable again when they are filtered.
        /// </summary>
        void PrepareRestore(object state) => _hidden?.Restore((state as Recorded)?.Hidden);

        /// <summary>
        /// After an undo or redo restored the vertices: take back the edges and faces recorded with
        /// the step when it was taken in this mode; otherwise derive them from the vertices.
        /// Elements that can no longer be selected (a mesh's box was unticked) are left out.
        /// </summary>
        void RestoreState(object state)
        {
            if (!(state is Recorded r) || r.Mode != Mode || Mode == ElementMode.Vertex || r.Edges == null
                || r.Edges.Length != _edgeWords.Length || r.Triangles.Length != _triangleWords.Length)
            {
                _current = false;
                Version++;
                return;
            }
            ClearWords();
            if (Mode == ElementMode.Edge)
            {
                ForEachSet(r.Edges, e => { if (CanSelectEdge(e)) Set(_edgeWords, e); });
                SelectedEdgeCount = Count(_edgeWords);
                if (FacesKeptInEveryMode) FacesFromEdges();
            }
            else
            {
                ForEachSet(r.Triangles, t => { if (CanSelectFace(FaceOf(t))) Set(_triangleWords, t); });
                SelectedTriangleCount = Count(_triangleWords);
                EdgesFromTriangles();
            }
            ActiveEdge = r.ActiveEdge >= 0 && Test(_edgeWords, r.ActiveEdge) ? r.ActiveEdge : -1;
            ActiveTriangle = r.ActiveTriangle >= 0 && Test(_triangleWords, r.ActiveTriangle) ? r.ActiveTriangle : -1;
            FlushDown(_vertices.ActiveVertex);
        }

        // ── Flushing ──

        void DeriveFromVertices(ElementMode mode)
        {
            bool[] selected = VertexMask();
            ClearWords();
            if (mode == ElementMode.Edge)
            {
                int[] v0 = _topology.EdgeV0, v1 = _topology.EdgeV1;
                for (int e = 0; e < _topology.EdgeCount; e++)
                    if (selected[v0[e]] && selected[v1[e]] && !_topology.IsDiagonal(e) && (_hidden == null || !_hidden.IsEdgeHidden(e))) Set(_edgeWords, e);
                SelectedEdgeCount = Count(_edgeWords);
                if (FacesKeptInEveryMode) FacesFromEdges();
            }
            else
            {
                // Face mode, and vertex mode while polygons are known: a face whose corners are all selected.
                int[] corner = _topology.CornerVertex;
                for (int f = 0; f < FaceCount; f++)
                {
                    FaceRange(f, out int start, out int end);
                    if (end == start) continue;
                    bool all = true;
                    for (int i = start; i < end && all; i++)
                    {
                        int t = TriangleAt(i);
                        int c = t * 3;
                        all = selected[corner[c]] && selected[corner[c + 1]] && selected[corner[c + 2]]
                            && (_hidden == null || !_hidden.IsTriangleHidden(t));
                    }
                    if (all) for (int i = start; i < end; i++) Set(_triangleWords, TriangleAt(i));
                }
                SelectedTriangleCount = Count(_triangleWords);
                if (mode == ElementMode.Face) EdgesFromTriangles();
            }
            if (ActiveEdge >= 0 && !Test(_edgeWords, ActiveEdge)) ActiveEdge = -1;
            if (ActiveTriangle >= 0 && !Test(_triangleWords, ActiveTriangle)) ActiveTriangle = -1;
            Version++;
        }

        /// <summary>The faces whose sides (their edges that are not diagonals) are all selected.</summary>
        void FacesFromEdges()
        {
            ClearTriangles();
            int[] cornerEdge = _topology.CornerEdge;
            for (int f = 0; f < FaceCount; f++)
            {
                FaceRange(f, out int start, out int end);
                bool all = true, any = false;
                for (int i = start; i < end && all; i++)
                {
                    int t = TriangleAt(i);
                    for (int k = 0; k < 3 && all; k++)
                    {
                        int e = cornerEdge[t * 3 + k];
                        if (e < 0 || _topology.IsDiagonal(e)) continue;   // a collapsed side, or inside the polygon
                        any = true;
                        all = Test(_edgeWords, e);
                    }
                }
                if (all && any && (_hidden == null || !_hidden.IsTriangleHidden(TriangleAt(start))))
                    for (int i = start; i < end; i++) Set(_triangleWords, TriangleAt(i));
            }
            SelectedTriangleCount = Count(_triangleWords);
        }

        /// <summary>Face mode: the selected edges are the sides of the selected faces.</summary>
        void EdgesFromTriangles()
        {
            Array.Clear(_edgeWords, 0, _edgeWords.Length);
            int[] cornerEdge = _topology.CornerEdge;
            for (int w = 0; w < _triangleWords.Length; w++)
            {
                uint bits = _triangleWords[w];
                while (bits != 0)
                {
                    int t = w * 32 + TrailingZeros(bits);
                    bits &= bits - 1;
                    for (int k = 0; k < 3; k++)
                    {
                        int e = cornerEdge[t * 3 + k];
                        if (e >= 0 && !_topology.IsDiagonal(e)) Set(_edgeWords, e);
                    }
                }
            }
            SelectedEdgeCount = Count(_edgeWords);
        }

        /// <summary>The vertex set becomes the vertices of the primary set (flush down).</summary>
        void FlushDown(int preferredActive)
        {
            var vertices = new HashSet<int>();
            if (Mode == ElementMode.Edge)
            {
                ForEachSet(_edgeWords, e => { vertices.Add(_topology.EdgeV0[e]); vertices.Add(_topology.EdgeV1[e]); });
            }
            else if (Mode == ElementMode.Face)
            {
                int[] corner = _topology.CornerVertex;
                ForEachSet(_triangleWords, t => { vertices.Add(corner[t * 3]); vertices.Add(corner[t * 3 + 1]); vertices.Add(corner[t * 3 + 2]); });
            }
            int active = preferredActive >= 0 && vertices.Contains(preferredActive) ? preferredActive
                : vertices.Contains(_vertices.ActiveVertex) ? _vertices.ActiveVertex : -1;
            _vertices.ReplaceAll(vertices, active);
            _flushedCounter = _vertices.ChangeCounter;
            _current = true;
            Version++;
        }

        // ── Faces ──

        int FaceCount => _faces?.FaceCount ?? _topology.TriangleCount;
        int FaceOf(int triangle) => _faces?.FaceOfTriangle(triangle) ?? triangle;
        int TriangleAt(int index) => _faces?.FaceTriangleAt(index) ?? index;

        void FaceRange(int face, out int start, out int end)
        {
            if (_faces == null) { start = face; end = face + 1; return; }
            start = _faces.FaceTriangleStart(face);
            end = _faces.FaceTriangleEnd(face);
        }

        void SetFace(int face, bool on)
        {
            FaceRange(face, out int start, out int end);
            for (int i = start; i < end; i++)
            {
                if (on) Set(_triangleWords, TriangleAt(i));
                else Clear(_triangleWords, TriangleAt(i));
            }
        }

        bool[] VertexMask()
        {
            int count = _topology.WeldedCount;
            if (_vertexMask == null || _vertexMask.Length != count) _vertexMask = new bool[count];
            else Array.Clear(_vertexMask, 0, count);
            foreach (int w in _vertices.Selected) if ((uint)w < (uint)count) _vertexMask[w] = true;
            return _vertexMask;
        }

        void ClearWords()
        {
            Array.Clear(_edgeWords, 0, _edgeWords.Length);
            ClearTriangles();
            SelectedEdgeCount = 0;
        }

        void ClearTriangles()
        {
            Array.Clear(_triangleWords, 0, _triangleWords.Length);
            SelectedTriangleCount = 0;
        }

        static bool Test(uint[] words, int i) => (words[i >> 5] & (1u << (i & 31))) != 0;
        static void Set(uint[] words, int i) => words[i >> 5] |= 1u << (i & 31);
        static void Clear(uint[] words, int i) => words[i >> 5] &= ~(1u << (i & 31));

        static void ForEachSet(uint[] words, Action<int> action)
        {
            for (int w = 0; w < words.Length; w++)
            {
                uint bits = words[w];
                while (bits != 0)
                {
                    action(w * 32 + TrailingZeros(bits));
                    bits &= bits - 1;
                }
            }
        }

        static int Count(uint[] words)
        {
            int n = 0;
            foreach (uint word in words)
            {
                uint v = word - ((word >> 1) & 0x55555555u);
                v = (v & 0x33333333u) + ((v >> 2) & 0x33333333u);
                n += (int)((((v + (v >> 4)) & 0x0F0F0F0Fu) * 0x01010101u) >> 24);
            }
            return n;
        }

        static int TrailingZeros(uint v)
        {
            int n = 0;
            while ((v & 1u) == 0) { v >>= 1; n++; }
            return n;
        }
    }
}
