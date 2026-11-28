using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using BaviGeometry.ShapeTransfer;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE BODY'S PARTS, BY BONE (2.0.107, Docs/38): what a body is made of that no blendshape changes. Built once per
    /// source; read by any number of threads at once (the transfer's correction runs its shapes in parallel, each with its
    /// own <see cref="ClippingBody"/> over these parts).
    ///
    /// | What | Why |
    /// |---|---|
    /// | Welded triangles (collapsed ones dropped) | A UV seam is not an edge of the surface |
    /// | A bone per welded vertex (its strongest, by name) | Says which part of the body a vertex belongs to |
    /// | A part = the triangles of a bone's vertices and of the bones within 1 (level 1) or 2 (level 2) steps in the bone tree; level 3 the whole body | Breasts, the pelvis, trouser legs overlapping across X: the nearest surface is often another part |
    /// | Each edge's faces, each vertex's faces, the border vertices | The sign at an edge or a corner; "past an opening is outside" |
    /// </summary>
    public sealed class ClippingParts
    {
        /// <summary>A barycentric weight under this is on an edge or a corner.</summary>
        internal const float OnEdge = 1e-4f;

        public readonly int[] Triangles;
        public readonly int[] VertexBone;
        public int VertexCount { get; }
        public int TriangleCount => Triangles.Length / 3;
        /// <summary>The weld of the split mesh when built from a renderer; null from plain arrays.</summary>
        public WeldMap Weld { get; internal set; }

        readonly int[][] _boneNeighbours;
        readonly Dictionary<string, int> _boneIds = new Dictionary<string, int>();
        readonly bool[] _boneHasVertices;
        internal readonly int[][] VertexFaces;
        internal readonly bool[] BorderVertex;
        // 2.1.0, fourteenth round: a mixing comparer (a long's own hash XORs its halves, and edge keys collide).
        internal readonly Dictionary<long, (int, int)> EdgeFaces = new Dictionary<long, (int, int)>(new LongKeyComparer());

        /// <summary>A part: which triangles are in it, and the filters a search takes (made once, shared).</summary>
        internal sealed class Set
        {
            public bool[] Contains;
            /// <summary>Its triangles (the indices <see cref="Contains"/> marks): a part's box is read from them.</summary>
            public int[] List;
            public Func<int, bool> Inside, Outside;
        }
        // Lazy: two threads asking for one part at once build it once (a review found every core building it).
        readonly ConcurrentDictionary<long, Lazy<Set>> _sets = new ConcurrentDictionary<long, Lazy<Set>>();
        static readonly Set Whole = new Set();

        /// <summary>
        /// Parts from welded arrays: triangles, each vertex's bone (an index into <paramref name="boneNames"/>, or −1), the
        /// bones' names and each bone's neighbours in the bone tree (parent and children, as indices).
        /// </summary>
        public ClippingParts(int vertexCount, int[] trianglesWelded, int[] vertexBone, string[] boneNames, int[][] boneNeighbours)
        {
            VertexCount = vertexCount;
            var tris = new List<int>(trianglesWelded.Length);
            for (int i = 0; i + 2 < trianglesWelded.Length; i += 3)
            {
                int a = trianglesWelded[i], b = trianglesWelded[i + 1], c = trianglesWelded[i + 2];
                if (a == b || b == c || a == c) continue;   // collapsed by the weld
                tris.Add(a); tris.Add(b); tris.Add(c);
            }
            Triangles = tris.ToArray();
            VertexBone = vertexBone ?? Filled(vertexCount, -1);
            _boneNeighbours = boneNeighbours ?? new int[0][];
            if (boneNames != null)
                for (int i = 0; i < boneNames.Length; i++)
                    if (!string.IsNullOrEmpty(boneNames[i]) && !_boneIds.ContainsKey(boneNames[i])) _boneIds[boneNames[i]] = i;
            int most = -1;
            foreach (int b in VertexBone) most = Mathf.Max(most, b);
            _boneHasVertices = new bool[most + 1];
            foreach (int b in VertexBone) if (b >= 0) _boneHasVertices[b] = true;
            int boneCount = Mathf.Max(most + 1, Mathf.Max(boneNames?.Length ?? 0, _boneNeighbours.Length));
            _level1 = new Set[boneCount];
            _level2 = new Set[boneCount];

            var faces = new List<int>[vertexCount];
            int triCount = Triangles.Length / 3;
            for (int t = 0; t < triCount; t++)
                for (int k = 0; k < 3; k++)
                {
                    int v = Triangles[t * 3 + k];
                    (faces[v] ??= new List<int>(6)).Add(t);
                    long key = EdgeKey(v, Triangles[t * 3 + (k + 1) % 3]);
                    EdgeFaces[key] = EdgeFaces.TryGetValue(key, out var pair) ? (pair.Item1, t) : (t, -1);
                }
            VertexFaces = new int[vertexCount][];
            for (int v = 0; v < vertexCount; v++) VertexFaces[v] = faces[v]?.ToArray() ?? Array.Empty<int>();
            BorderVertex = new bool[vertexCount];
            foreach (var pair in EdgeFaces)
                if (pair.Value.Item2 < 0)
                {
                    BorderVertex[(int)(pair.Key >> 32)] = true;
                    BorderVertex[(int)(pair.Key & 0xffffffffL)] = true;
                }
        }

        static int[] Filled(int n, int value)
        {
            var a = new int[n];
            for (int i = 0; i < n; i++) a[i] = value;
            return a;
        }

        internal static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        /// <summary>
        /// A renderer's parts in the space of <paramref name="mode"/> (the transfer's), welded at
        /// <paramref name="weldDistance"/>: its strongest bone per vertex, each bone's parent and children among its bones.
        /// <paramref name="restWelded"/> receives the welded rest positions. Null with <paramref name="problem"/> when the
        /// mesh cannot be read. <paramref name="held"/>: source shapes held at their weights (2.1.0), part of the rest.
        /// </summary>
        public static ClippingParts From(SkinnedMeshRenderer renderer, VertexTransformMode mode, float weldDistance,
            out Vector3[] restWelded, out string problem, IReadOnlyList<BlendShapeActivation> held = null)
        {
            restWelded = null;
            problem = null;
            Mesh mesh = renderer != null ? renderer.sharedMesh : null;
            if (mesh == null) { problem = "The source renderer has no mesh."; return null; }
            if (!mesh.isReadable) { problem = "The source's mesh cannot be read (Read/Write is off in its import settings)."; return null; }
            Matrix4x4 m = MeshDataExtractor.MeshToWorld(renderer, mode);
            Vector3[] local = MeshDataExtractor.LocalVertices(mesh, held);
            var split = new Vector3[local.Length];
            for (int i = 0; i < local.Length; i++) split[i] = m.MultiplyPoint3x4(local[i]);
            WeldMap weld = MeshDataExtractor.ComputeWeldMap(split, Mathf.Max(weldDistance, 1e-7f));
            restWelded = new Vector3[weld.WeldedCount];
            for (int w = 0; w < restWelded.Length; w++) restWelded[w] = split[weld.WeldedToOriginal[w][0]];
            int[] tris = mesh.triangles;
            var trisWelded = new int[tris.Length];
            for (int i = 0; i < tris.Length; i++) trisWelded[i] = weld.OriginalToWelded[tris[i]];

            Transform[] bones = renderer.bones ?? Array.Empty<Transform>();
            var names = new string[bones.Length];
            var index = new Dictionary<Transform, int>();
            for (int b = 0; b < bones.Length; b++)
            {
                names[b] = bones[b] != null ? bones[b].name : null;
                if (bones[b] != null && !index.ContainsKey(bones[b])) index[bones[b]] = b;
            }
            var neighbours = new List<int>[bones.Length];
            for (int b = 0; b < bones.Length; b++) neighbours[b] = new List<int>();
            for (int b = 0; b < bones.Length; b++)
            {
                if (bones[b] == null || bones[b].parent == null || !index.TryGetValue(bones[b].parent, out int parent) || parent == b) continue;
                neighbours[b].Add(parent);
                neighbours[parent].Add(b);
            }
            var boneNeighbours = new int[bones.Length][];
            for (int b = 0; b < bones.Length; b++) boneNeighbours[b] = neighbours[b].ToArray();

            int[] vertexBone = null;
            BoneWeight[] weights = mesh.boneWeights;
            if (weights != null && weights.Length == local.Length && bones.Length > 0)
            {
                vertexBone = new int[restWelded.Length];
                for (int w = 0; w < restWelded.Length; w++)
                {
                    int bi = weights[weld.WeldedToOriginal[w][0]].boneIndex0;
                    vertexBone[w] = bi >= 0 && bi < bones.Length ? bi : -1;
                }
            }
            return new ClippingParts(restWelded.Length, trisWelded, vertexBone, names, boneNeighbours) { Weld = weld };
        }

        /// <summary>The bone index of a bone name, or −1.</summary>
        public int BoneId(string name) => name != null && _boneIds.TryGetValue(name, out int id) ? id : -1;

        /// <summary>Some body vertex follows this bone (it has a part of its own).</summary>
        public bool BoneHasVertices(int bone) => bone >= 0 && bone < _boneHasVertices.Length && _boneHasVertices[bone];

        /// <summary>The bones some body vertex follows.</summary>
        public IEnumerable<int> BonesWithVertices()
        {
            for (int b = 0; b < _boneHasVertices.Length; b++) if (_boneHasVertices[b]) yield return b;
        }

        /// <summary>
        /// The part of <paramref name="bone"/> at <paramref name="level"/> (1 or 2); the whole body (Contains null) for
        /// level 3, a bone of no vertex, or a part with no triangles. Made on first use; safe on several threads.
        /// </summary>
        internal Set Part(int bone, int level)
        {
            if (bone < 0 || level >= 3) return Whole;
            // 2026-11-18: an array read once made (every vertex of a clipping check asks; the dictionary's lookup made a closure
            // each time, on every core).
            Set[] made = level == 1 ? _level1 : _level2;
            if (bone < made.Length)
            {
                Set kept = System.Threading.Volatile.Read(ref made[bone]);
                if (kept != null) return kept;
            }
            Set set = _sets.GetOrAdd(((long)bone << 2) | (uint)level, _ => new Lazy<Set>(() => MakeSet(bone, level))).Value;
            if (bone < made.Length) System.Threading.Volatile.Write(ref made[bone], set);
            return set;
        }

        // The parts already made, by bone (levels 1 and 2).
        Set[] _level1 = Array.Empty<Set>(), _level2 = Array.Empty<Set>();

        /// <summary>How many bones the parts are made for (the renderer's bones).</summary>
        internal int BoneCount => _level1.Length;

        /// <summary>The bones of <paramref name="bone"/>'s part at <paramref name="level"/> (1 or 2): it and those within that many steps in the bone tree.</summary>
        internal HashSet<int> BonesWithin(int bone, int level)
        {
            var bones = new HashSet<int> { bone };
            var ring = new List<int> { bone };
            for (int step = 0; step < level; step++)
            {
                var next = new List<int>();
                foreach (int b in ring)
                    if (b < _boneNeighbours.Length && _boneNeighbours[b] != null)
                        foreach (int n in _boneNeighbours[b])
                            if (bones.Add(n)) next.Add(n);
                ring = next;
            }
            return bones;
        }

        Set MakeSet(int bone, int level)
        {
            var bones = new HashSet<int> { bone };
            var ring = new List<int> { bone };
            for (int step = 0; step < level; step++)
            {
                var next = new List<int>();
                foreach (int b in ring)
                    if (b < _boneNeighbours.Length && _boneNeighbours[b] != null)
                        foreach (int n in _boneNeighbours[b])
                            if (bones.Add(n)) next.Add(n);
                ring = next;
            }
            int triCount = Triangles.Length / 3;
            var contains = new bool[triCount];
            var list = new List<int>();
            for (int t = 0; t < triCount; t++)
                for (int k = 0; k < 3 && !contains[t]; k++)
                    if (bones.Contains(VertexBone[Triangles[t * 3 + k]]))
                    {
                        contains[t] = true;
                        list.Add(t);
                    }
            if (list.Count == 0) return Whole;   // a bone no body vertex near it follows: the whole body answers for it
            return new Set { Contains = contains, List = list.ToArray(), Inside = t => contains[t], Outside = t => !contains[t] };
        }

        /// <summary>
        /// The closest point lies on an edge or a corner of the part, next to a triangle outside it (the body's own border
        /// is not a part's edge).
        /// </summary>
        internal bool OnPartEdge(Set part, int tri, Vector3 bary)
        {
            if (part.Contains == null) return false;
            int a = Triangles[tri * 3], b = Triangles[tri * 3 + 1], c = Triangles[tri * 3 + 2];
            bool z0 = bary.x < OnEdge, z1 = bary.y < OnEdge, z2 = bary.z < OnEdge;
            int zeros = (z0 ? 1 : 0) + (z1 ? 1 : 0) + (z2 ? 1 : 0);
            if (zeros == 0) return false;
            if (zeros == 1)
            {
                int u = z0 ? b : a, v = z0 ? c : z1 ? c : b;
                if (!EdgeFaces.TryGetValue(EdgeKey(u, v), out var faces)) return false;
                return (faces.Item1 >= 0 && !part.Contains[faces.Item1]) || (faces.Item2 >= 0 && !part.Contains[faces.Item2]);
            }
            int corner = !z0 ? a : !z1 ? b : c;
            foreach (int f in VertexFaces[corner])
                if (!part.Contains[f]) return true;
            return false;
        }

        /// <summary>The closest point is on an edge with one face, or on a corner of the body's border.</summary>
        internal bool OnBorder(int tri, Vector3 bary)
        {
            int a = Triangles[tri * 3], b = Triangles[tri * 3 + 1], c = Triangles[tri * 3 + 2];
            bool z0 = bary.x < OnEdge, z1 = bary.y < OnEdge, z2 = bary.z < OnEdge;
            int zeros = (z0 ? 1 : 0) + (z1 ? 1 : 0) + (z2 ? 1 : 0);
            if (zeros == 0) return false;
            if (zeros == 1)
            {
                int u = z0 ? b : a, v = z0 ? c : z1 ? c : b;
                return EdgeFaces.TryGetValue(EdgeKey(u, v), out var faces) && faces.Item2 < 0;
            }
            return BorderVertex[!z0 ? a : !z1 ? b : c];
        }
    }
}
