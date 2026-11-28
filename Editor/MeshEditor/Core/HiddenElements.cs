using System;
using System.Collections.Generic;
using BaviGeometry.Common;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// The session's hidden vertices, edges and faces: Blender's Hide in edit mode (H hides the
    /// selection, Shift+H the rest, Ctrl+H reveals; Docs/30). A hidden element is not drawn, cannot
    /// be picked or selected, and no tool moves it. Session only: nothing of it is saved.
    ///
    /// | Mode | What is hidden (Blender's rules) |
    /// |---|---|
    /// | Vertex | The chosen vertices, every edge with a hidden end, every face with a hidden corner |
    /// | Edge | The chosen edges, every face with a hidden side, every vertex whose edges are all hidden |
    /// | Face | The chosen faces, every edge whose faces are all hidden, every vertex whose edges are all hidden |
    ///
    /// The invariant, as Blender keeps it: an element on a hidden vertex is hidden, and a face with a
    /// hidden side is hidden. Faces hide whole (all their triangles). Ids are the session's
    /// <see cref="SurfaceTopology"/> ids.
    /// </summary>
    internal sealed class HiddenElements
    {
        readonly SurfaceTopology _topology;
        readonly uint[] _vertexWords, _edgeWords, _triangleWords;
        SessionFaces _faces;

        /// <summary>Bumped on every change: the overlay, the tool mask and the session follow it.</summary>
        public int Version { get; private set; }
        public bool Any { get; private set; }

        /// <summary>
        /// Set by Hide Unselected (isolating the selection): while it holds and anything is hidden,
        /// the scene's other objects are not drawn either (the owner's choice, 2.0.48). Reveal clears it.
        /// </summary>
        public bool Isolating { get; private set; }

        public int HiddenVertexCount { get; private set; }
        public int HiddenFaceCount { get; private set; }

        internal uint[] VertexWords => _vertexWords;
        internal uint[] EdgeWords => _edgeWords;
        internal uint[] TriangleWords => _triangleWords;

        public HiddenElements(SurfaceTopology topology, SessionFaces faces)
        {
            _topology = topology ?? throw new ArgumentNullException(nameof(topology));
            _vertexWords = new uint[(topology.WeldedCount + 31) / 32];
            _edgeWords = new uint[(topology.EdgeCount + 31) / 32];
            _triangleWords = new uint[(topology.TriangleCount + 31) / 32];
            _faces = faces;
        }

        public bool IsVertexHidden(int w) => Any && (uint)w < (uint)_topology.WeldedCount && Test(_vertexWords, w);
        public bool IsEdgeHidden(int e) => Any && (uint)e < (uint)_topology.EdgeCount && Test(_edgeWords, e);
        public bool IsTriangleHidden(int t) => Any && (uint)t < (uint)_topology.TriangleCount && Test(_triangleWords, t);

        /// <summary>
        /// Use <paramref name="faces"/> (the polygons changed: Use Triangles, Guess Quads). A face
        /// partly hidden under the new faces is hidden whole, so a face is never half drawn.
        /// </summary>
        internal void SetFaces(SessionFaces faces)
        {
            if (faces != null && faces.TriangleCount != _topology.TriangleCount)
                throw new ArgumentException("The faces cover another set of triangles.", nameof(faces));
            _faces = faces;
            if (!Any) return;
            for (int f = 0; f < FaceCount; f++)
            {
                FaceRange(f, out int start, out int end);
                bool some = false;
                for (int i = start; i < end && !some; i++) some = Test(_triangleWords, TriangleAt(i));
                if (some) for (int i = start; i < end; i++) Set(_triangleWords, TriangleAt(i));
            }
            Close(ElementMode.Face);
        }

        // ── Hiding ──

        /// <summary>Hide <paramref name="vertices"/> (vertex mode). True when anything new was hidden.</summary>
        internal bool HideVertices(IEnumerable<int> vertices, bool isolating)
        {
            bool changed = false;
            foreach (int w in vertices)
                if ((uint)w < (uint)_topology.WeldedCount && !Test(_vertexWords, w)) { Set(_vertexWords, w); changed = true; }
            return Finish(changed, ElementMode.Vertex, isolating);
        }

        /// <summary>Hide <paramref name="edges"/> (edge mode; diagonals inside a polygon are skipped). True when anything new was hidden.</summary>
        internal bool HideEdges(IEnumerable<int> edges, bool isolating)
        {
            bool changed = false;
            foreach (int e in edges)
                if ((uint)e < (uint)_topology.EdgeCount && !_topology.IsDiagonal(e) && !Test(_edgeWords, e)) { Set(_edgeWords, e); changed = true; }
            return Finish(changed, ElementMode.Edge, isolating);
        }

        /// <summary>Hide the faces of <paramref name="triangles"/> (face mode; each triangle stands for its whole face). True when anything new was hidden.</summary>
        internal bool HideFaces(IEnumerable<int> triangles, bool isolating)
        {
            bool changed = false;
            foreach (int t in triangles)
            {
                if ((uint)t >= (uint)_topology.TriangleCount || Test(_triangleWords, t)) continue;
                FaceRange(FaceOf(t), out int start, out int end);
                for (int i = start; i < end; i++) Set(_triangleWords, TriangleAt(i));
                changed = true;
            }
            return Finish(changed, ElementMode.Face, isolating);
        }

        bool Finish(bool changed, ElementMode mode, bool isolating)
        {
            if (!changed) return false;
            Isolating |= isolating;
            Close(mode);
            return true;
        }

        /// <summary>
        /// Reveal everything (Ctrl+H). Returns what was hidden, as the primary set of
        /// <paramref name="mode"/> (vertices, edges that are not diagonals, or one triangle per
        /// face), for Blender's Reveal to select; empty when nothing was hidden.
        /// </summary>
        internal List<int> RevealAll(ElementMode mode)
        {
            var revealed = new List<int>();
            if (!Any) return revealed;
            if (mode == ElementMode.Vertex) ForEachSet(_vertexWords, revealed.Add);
            else if (mode == ElementMode.Edge) ForEachSet(_edgeWords, e => { if (!_topology.IsDiagonal(e)) revealed.Add(e); });
            else
            {
                for (int f = 0; f < FaceCount; f++)
                {
                    FaceRange(f, out int start, out int end);
                    if (end > start && Test(_triangleWords, TriangleAt(start))) revealed.Add(TriangleAt(start));
                }
            }
            Clear();
            return revealed;
        }

        void Clear()
        {
            Array.Clear(_vertexWords, 0, _vertexWords.Length);
            Array.Clear(_edgeWords, 0, _edgeWords.Length);
            Array.Clear(_triangleWords, 0, _triangleWords.Length);
            Isolating = false;
            Recount();
        }

        // ── The rules ──

        /// <summary>Bring the three sets to Blender's invariant after a hide in <paramref name="mode"/> (see the class summary).</summary>
        void Close(ElementMode mode)
        {
            int[] v0 = _topology.EdgeV0, v1 = _topology.EdgeV1, corner = _topology.CornerVertex, cornerEdge = _topology.CornerEdge;
            int edges = _topology.EdgeCount, triangles = _topology.TriangleCount, vertices = _topology.WeldedCount;

            // Up from the vertices: an edge with a hidden end is hidden.
            for (int e = 0; e < edges; e++)
                if (Test(_vertexWords, v0[e]) || Test(_vertexWords, v1[e])) Set(_edgeWords, e);

            // Up to the faces: a face with a hidden corner or a hidden side is hidden, whole.
            for (int f = 0; f < FaceCount; f++)
            {
                FaceRange(f, out int start, out int end);
                bool hide = false;
                for (int i = start; i < end && !hide; i++)
                {
                    int t = TriangleAt(i);
                    if (Test(_triangleWords, t)) { hide = true; break; }
                    for (int k = 0; k < 3 && !hide; k++)
                    {
                        int c = t * 3 + k;
                        int e = cornerEdge[c];
                        hide = Test(_vertexWords, corner[c]) || (e >= 0 && !_topology.IsDiagonal(e) && Test(_edgeWords, e));
                    }
                }
                if (hide) for (int i = start; i < end; i++) Set(_triangleWords, TriangleAt(i));
            }

            // Down, by mode. Face mode: an edge whose faces are all hidden is hidden. Edge mode: only
            // a diagonal (inside one polygon, not an edge Blender has) follows its faces.
            if (mode != ElementMode.Vertex)
            {
                var total = new int[edges];
                var hidden = new int[edges];
                for (int c = 0; c < triangles * 3; c++)
                {
                    int e = cornerEdge[c];
                    if (e < 0) continue;
                    total[e]++;
                    if (Test(_triangleWords, c / 3)) hidden[e]++;
                }
                for (int e = 0; e < edges; e++)
                    if (total[e] > 0 && hidden[e] == total[e] && (mode == ElementMode.Face || _topology.IsDiagonal(e)))
                        Set(_edgeWords, e);

                // A vertex whose edges are all hidden is hidden.
                var edgeCount = new int[vertices];
                var hiddenCount = new int[vertices];
                for (int e = 0; e < edges; e++)
                {
                    edgeCount[v0[e]]++;
                    edgeCount[v1[e]]++;
                    if (!Test(_edgeWords, e)) continue;
                    hiddenCount[v0[e]]++;
                    hiddenCount[v1[e]]++;
                }
                for (int w = 0; w < vertices; w++)
                    if (edgeCount[w] > 0 && hiddenCount[w] == edgeCount[w]) Set(_vertexWords, w);
            }
            Recount();
        }

        void Recount()
        {
            HiddenVertexCount = Count(_vertexWords);
            int faces = 0;
            for (int f = 0; f < FaceCount; f++)
            {
                FaceRange(f, out int start, out int end);
                if (end > start && Test(_triangleWords, TriangleAt(start))) faces++;
            }
            HiddenFaceCount = faces;
            Any = HiddenVertexCount > 0 || faces > 0 || Count(_edgeWords) > 0;
            if (!Any) Isolating = false;
            Version++;
        }

        // ── Undo ──

        sealed class Recorded
        {
            public uint[] Vertices, Edges, Triangles;
            public bool Isolating;
        }

        /// <summary>The state for an undo step, or null when nothing is hidden.</summary>
        internal object Capture()
        {
            if (!Any) return null;
            return new Recorded
            {
                Vertices = (uint[])_vertexWords.Clone(),
                Edges = (uint[])_edgeWords.Clone(),
                Triangles = (uint[])_triangleWords.Clone(),
                Isolating = Isolating,
            };
        }

        /// <summary>Take back a state <see cref="Capture"/> returned (null: nothing hidden). Bumps the version only when it differs.</summary>
        internal void Restore(object state)
        {
            if (!(state is Recorded r) || r.Vertices.Length != _vertexWords.Length
                || r.Edges.Length != _edgeWords.Length || r.Triangles.Length != _triangleWords.Length)
            {
                if (Any) Clear();
                return;
            }
            if (Same(r.Vertices, _vertexWords) && Same(r.Edges, _edgeWords) && Same(r.Triangles, _triangleWords) && r.Isolating == Isolating) return;
            Array.Copy(r.Vertices, _vertexWords, _vertexWords.Length);
            Array.Copy(r.Edges, _edgeWords, _edgeWords.Length);
            Array.Copy(r.Triangles, _triangleWords, _triangleWords.Length);
            Isolating = r.Isolating;
            Recount();
        }

        /// <summary>
        /// Load hidden sets a topology operation carried (Docs/30), already in this topology's ids,
        /// and close them by Blender's rules. Records no undo step.
        /// </summary>
        internal void LoadCarried(IEnumerable<int> vertices, IEnumerable<int> edges, IEnumerable<int> triangles, bool isolating)
        {
            Array.Clear(_vertexWords, 0, _vertexWords.Length);
            Array.Clear(_edgeWords, 0, _edgeWords.Length);
            Array.Clear(_triangleWords, 0, _triangleWords.Length);
            if (vertices != null) foreach (int w in vertices) if ((uint)w < (uint)_topology.WeldedCount) Set(_vertexWords, w);
            if (edges != null) foreach (int e in edges) if ((uint)e < (uint)_topology.EdgeCount) Set(_edgeWords, e);
            if (triangles != null) foreach (int t in triangles) if ((uint)t < (uint)_topology.TriangleCount) Set(_triangleWords, t);
            Isolating = isolating;
            Close(ElementMode.Face);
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

        // ── Bits ──

        static bool Test(uint[] words, int i) => (words[i >> 5] & (1u << (i & 31))) != 0;
        static void Set(uint[] words, int i) => words[i >> 5] |= 1u << (i & 31);

        static bool Same(uint[] a, uint[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static int Count(uint[] words)
        {
            int n = 0;
            foreach (uint w in words) { uint x = w; while (x != 0) { x &= x - 1; n++; } }
            return n;
        }

        internal static void ForEachSet(uint[] words, Action<int> action)
        {
            for (int w = 0; w < words.Length; w++)
            {
                uint bits = words[w];
                while (bits != 0)
                {
                    int low = 0;
                    while ((bits & (1u << low)) == 0) low++;
                    action(w * 32 + low);
                    bits &= bits - 1;
                }
            }
        }
    }
}
