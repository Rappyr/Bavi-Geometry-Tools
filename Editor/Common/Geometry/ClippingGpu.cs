using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE FIRST WAY'S MEASURE ON THE GRAPHICS CARD (2026-11-19; the owner: "let's try implementing it", the route picked in
    /// `_research/clipping-detection-review.md`, step 1). For each clothing point and the body bone it follows, the signed
    /// distance to the body (below zero: inside), by the steps, rules and tie-breaks of <see cref="ClippingBody.Measure"/>, so
    /// the two can be compared point for point (`Common/Shaders/BaviClipMeasure.compute`).
    ///
    /// | Made | When | Where |
    /// |---|---|---|
    /// | The body's triangles, each corner's bone as a part bit, each edge's two faces, each vertex's faces, the border, each bone's part (levels 1 and 2) as bits, each tree node's part bits | Once per body | The graphics card |
    /// | The body's tree | Built once at the first positions, refitted at each <see cref="SetBody"/> | The CPU (uploaded) |
    /// | The face normals, each corner's angle, the angle-weighted vertex normals | At each <see cref="SetBody"/> | The graphics card |
    /// | Each other part's box | At each <see cref="SetBody"/> | The CPU (uploaded) |
    ///
    /// A part bit is a bone some body triangle's corner follows; a part is the bones within 1 (level 1) or 2 (level 2) steps
    /// in the bone tree (<see cref="ClippingParts.BonesWithin"/>), and a part with no triangle is the whole body.
    /// </summary>
    public sealed class ClippingGpu : IDisposable
    {
        public const string ComputeName = "BaviClipMeasure";

        [StructLayout(LayoutKind.Sequential)]
        // A node with its children's boxes (filled on the card by RefitLevel); a leaf: A = −1 − first slot, B = the count.
        struct GpuNode { public Vector3 LoA; public int A; public Vector3 HiA; public int B; public Vector3 LoB; public int Pad0; public Vector3 HiB; public int Pad1; }

        [StructLayout(LayoutKind.Sequential)]
        struct GpuOther { public Vector3 Lo; public int Bone; public Vector3 Hi; public int Pad; }

        static ComputeShader _shader;

        /// <summary>Whether this editor's graphics can run it (compute shaders, and the shader found).</summary>
        public static bool Supported
        {
            get
            {
                if (!SystemInfo.supportsComputeShaders) return false;
                ComputeShader cs = Shader();
                if (cs == null) return false;
                foreach (string k in new[] { "FaceNormals", "VertexNormals", "Measure", "LeafPositions", "RefitLevel", "Skin", "BitBoxes", "OtherBoxes", "SceneLeafPositions", "Fronts", "Seen" })
                    if (!cs.HasKernel(k) || !cs.IsSupported(cs.FindKernel(k))) return false;   // a kernel that did not compile
                return true;
            }
        }

        static ComputeShader Shader()
        {
            if (_shader != null) return _shader;
            foreach (string guid in AssetDatabase.FindAssets(ComputeName + " t:ComputeShader"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.EndsWith(ComputeName + ".compute")) return _shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            }
            return null;
        }

        readonly ClippingParts _parts;
        readonly ComputeShader _cs;
        readonly int _kFaces, _kVerts, _kMeasure, _kLeaf, _kRefit, _kSkin, _kBitBoxes, _kOtherBoxes, _kSceneLeaf, _kFronts, _kSeen;
        readonly int _triCount, _vertCount, _words, _boneCount;
        readonly BVHTree _tree;               // its shape only: the boxes are refitted on the card
        readonly int _leafSlots;
        readonly int[] _levelStart, _levelCount;   // the nodes by depth, deepest first
        readonly int[] _triPartBone;          // per triangle corner: its part bit (−1: none)
        readonly int[] _otherBones;           // the bones whose level-1 part is asked as another part
        readonly int[][] _otherBits;          // each other part's bits (to make its box from the bits' boxes)
        readonly int _partBits;
        readonly GpuOther[] _others;
        readonly Vector3[] _bitMin, _bitMax;
        readonly int[][] _bitVertices;        // each part bit's vertices: the corners of the triangles with a corner of that bone

        readonly ComputeBuffer _bodyPos, _tris, _triBones, _edgePairs, _vfOffset, _vfList, _border, _nodeBuf, _nodeMask, _leafTris,
            _rootBox, _leafPos, _parentBuf, _levelNodes, _bitVOffset, _bitVList, _bitBox, _otherBitOffset, _otherBitList, _hitCount, _hits,
            _setMask, _setWhole, _otherBuf, _faceN, _angles, _vertN;
        ComputeBuffer _points, _pointBone, _signed, _order, _lastTri, _hitNormal, _wholeDist;
        int _capacity, _orderCount;
        int[] _bonesSent;

        /// <summary>Where the time goes: the body's refit, boxes and uploads; the measure on the card with its read back.</summary>
        public readonly System.Diagnostics.Stopwatch BodyTime = new System.Diagnostics.Stopwatch(), MeasureTime = new System.Diagnostics.Stopwatch();
        /// <summary>The body's parts: the tree's refit, its boxes copied and sent, the other parts' boxes.</summary>
        public readonly System.Diagnostics.Stopwatch RefitTime = new System.Diagnostics.Stopwatch(), NodesTime = new System.Diagnostics.Stopwatch(),
            BoxesTime = new System.Diagnostics.Stopwatch();

        /// <summary>For profiling only: 1 measures against the whole body alone, 2 leaves out the other parts, 0 (the default) everything.</summary>
        public int Stages;

        /// <summary>The body's tree's depth, and how many other parts a point can be asked of (for the run log).</summary>
        public int TreeDepth { get; private set; }
        public int OtherParts => _otherBones.Length;

        /// <summary>For the body of <paramref name="parts"/>, its tree built at <paramref name="bodyWelded"/>.</summary>
        public ClippingGpu(ClippingParts parts, Vector3[] bodyWelded)
        {
            _parts = parts;
            ComputeShader shader = Shader();
            if (shader == null) throw new InvalidOperationException("The compute shader " + ComputeName + " was not found.");
            // A copy of its own: the buffers are set on the shader, and two of these may be alive at once.
            _cs = UnityEngine.Object.Instantiate(shader);
            _cs.hideFlags = HideFlags.HideAndDontSave;
            _kFaces = _cs.FindKernel("FaceNormals");
            _kVerts = _cs.FindKernel("VertexNormals");
            _kMeasure = _cs.FindKernel("Measure");
            _kLeaf = _cs.FindKernel("LeafPositions");
            _kRefit = _cs.FindKernel("RefitLevel");
            _kSkin = _cs.FindKernel("Skin");
            _kBitBoxes = _cs.FindKernel("BitBoxes");
            _kOtherBoxes = _cs.FindKernel("OtherBoxes");
            _kSceneLeaf = _cs.FindKernel("SceneLeafPositions");
            _kFronts = _cs.FindKernel("Fronts");
            _kSeen = _cs.FindKernel("Seen");
            int[] tris = parts.Triangles;
            _triCount = tris.Length / 3;
            _vertCount = parts.VertexCount;
            _boneCount = parts.BoneCount;

            // Part bits: the bones some triangle's corner follows.
            var bitOf = new Dictionary<int, int>();
            _triPartBone = new int[tris.Length];
            for (int i = 0; i < tris.Length; i++)
            {
                int bone = parts.VertexBone[tris[i]];
                if (bone < 0) { _triPartBone[i] = -1; continue; }
                if (!bitOf.TryGetValue(bone, out int bit)) bitOf[bone] = bit = bitOf.Count;
                _triPartBone[i] = bit;
            }
            _partBits = bitOf.Count;
            _words = Mathf.Max(1, (_partBits + 31) / 32);

            // Each bone's part at levels 1 and 2, as bits; whole when no triangle is in it.
            var setMask = new uint[Mathf.Max(1, _boneCount * 2 * _words)];
            var setWhole = new uint[Mathf.Max(1, _boneCount * 2)];
            for (int bone = 0; bone < _boneCount; bone++)
                for (int level = 1; level <= 2; level++)
                {
                    bool any = false;
                    foreach (int b in parts.BonesWithin(bone, level))
                        if (bitOf.TryGetValue(b, out int bit))
                        {
                            setMask[(bone * 2 + level - 1) * _words + (bit >> 5)] |= 1u << (bit & 31);
                            any = true;
                        }
                    setWhole[bone * 2 + level - 1] = any ? 0u : 1u;
                }

            // The other parts (ClippingBody.PrepareAllParts): each bone with a body vertex whose level-1 part has a triangle.
            var otherBones = new List<int>();
            var otherBits = new List<int[]>();
            foreach (int bone in parts.BonesWithVertices())
            {
                if (bone >= _boneCount || setWhole[bone * 2] != 0) continue;
                var bits = new List<int>();
                foreach (int b in parts.BonesWithin(bone, 1))
                    if (bitOf.TryGetValue(b, out int bit)) bits.Add(bit);
                otherBones.Add(bone);
                otherBits.Add(bits.ToArray());
            }
            _otherBones = otherBones.ToArray();
            _otherBits = otherBits.ToArray();
            _others = new GpuOther[Mathf.Max(1, _otherBones.Length)];
            _bitMin = new Vector3[Mathf.Max(1, _partBits)];
            _bitMax = new Vector3[Mathf.Max(1, _partBits)];
            var bitVerts = new HashSet<int>[_partBits];
            for (int b = 0; b < _partBits; b++) bitVerts[b] = new HashSet<int>();
            for (int t = 0; t < tris.Length / 3; t++)
                for (int k = 0; k < 3; k++)
                {
                    int bit = _triPartBone[t * 3 + k];
                    if (bit < 0) continue;
                    bitVerts[bit].Add(tris[t * 3]);
                    bitVerts[bit].Add(tris[t * 3 + 1]);
                    bitVerts[bit].Add(tris[t * 3 + 2]);
                }
            _bitVertices = new int[_partBits][];
            for (int b = 0; b < _partBits; b++) _bitVertices[b] = new List<int>(bitVerts[b]).ToArray();

            // Each triangle edge's two faces, as ClippingParts.EdgeFaces keeps them (by the zero barycentric: b-c, a-c, a-b).
            var edgePairs = new int[_triCount * 3 * 2];
            for (int t = 0; t < _triCount; t++)
            {
                int a = tris[t * 3], b = tris[t * 3 + 1], c = tris[t * 3 + 2];
                (int, int)[] edges = { (b, c), (a, c), (a, b) };
                for (int k = 0; k < 3; k++)
                {
                    var faces = parts.EdgeFaces.TryGetValue(ClippingParts.EdgeKey(edges[k].Item1, edges[k].Item2), out var f) ? f : (t, -1);
                    edgePairs[(t * 3 + k) * 2] = faces.Item1;
                    edgePairs[(t * 3 + k) * 2 + 1] = faces.Item2;
                }
            }
            var vfOffset = new uint[_vertCount + 1];
            var vfList = new List<uint>();
            for (int v = 0; v < _vertCount; v++)
            {
                vfOffset[v] = (uint)vfList.Count;
                foreach (int f in parts.VertexFaces[v]) vfList.Add((uint)f);
            }
            vfOffset[_vertCount] = (uint)vfList.Count;
            var border = new uint[Mathf.Max(1, _vertCount)];
            for (int v = 0; v < _vertCount; v++) border[v] = parts.BorderVertex[v] ? 1u : 0u;

            // The tree, built once; its nodes' part bits.
            _tree = BVHTree.ForPicking((Vector3[])bodyWelded.Clone(), tris);
            int nodeCount = Mathf.Max(1, _tree.NodeCount);
            var nodes = new GpuNode[nodeCount];
            var parent = new int[nodeCount * 2];
            var depth = new int[nodeCount];
            parent[0] = -1;
            var nodeMask = new uint[nodeCount * _words];
            int[] leafTris = _tree.LeafTriangles;
            MarkNode(0, nodeMask, leafTris);
            // Each node's children (or leaf range), its parent and side, its depth (a child is numbered after its parent).
            var stack = new Stack<int>();
            if (_tree.NodeCount > 0) stack.Push(0);
            int deepest = 0;
            while (stack.Count > 0)
            {
                int n = stack.Pop();
                _tree.NodeAt(n, out int left, out int right, out int start, out int count);
                nodes[n].A = left >= 0 ? left : -1 - start;
                nodes[n].B = left >= 0 ? right : count;
                if (left < 0) continue;
                foreach (var (child, side) in new[] { (left, 0), (right, 1) })
                {
                    parent[child * 2] = n;
                    parent[child * 2 + 1] = side;
                    depth[child] = depth[n] + 1;
                    deepest = Mathf.Max(deepest, depth[child]);
                    stack.Push(child);
                }
            }
            // The search's stack on the card holds 20 entries: a depth-first walk needs the depth + 2 (2026-11-19: 64, 32, 24 and 16 measured; each smaller one let more groups run at once; 20 keeps bodies of millions of triangles).
            if (deepest + 2 > 20) throw new InvalidOperationException($"The body's tree is {deepest} levels deep; the card's search goes 18 deep at most.");
            TreeDepth = deepest;
            var byLevel = new List<int>[deepest + 1];
            for (int d = 0; d <= deepest; d++) byLevel[d] = new List<int>();
            for (int n = 0; n < _tree.NodeCount; n++) byLevel[depth[n]].Add(n);
            var levelNodes = new List<int>();
            _levelStart = new int[deepest + 1];
            _levelCount = new int[deepest + 1];
            for (int d = deepest, k = 0; d >= 0; d--, k++)
            {
                _levelStart[k] = levelNodes.Count;
                _levelCount[k] = byLevel[d].Count;
                levelNodes.AddRange(byLevel[d]);
            }
            _leafSlots = leafTris.Length;

            _bodyPos = new ComputeBuffer(Mathf.Max(1, _vertCount), 12);
            _tris = Buffer(tris.Length > 0 ? tris : new int[3], 12, tris.Length > 0 ? _triCount : 1);
            _triBones = Buffer(_triPartBone.Length > 0 ? _triPartBone : new[] { -1, -1, -1 }, 12, Mathf.Max(1, _triCount));
            _edgePairs = Buffer(edgePairs.Length > 0 ? edgePairs : new int[2], 8, Mathf.Max(1, _triCount * 3));
            _vfOffset = Buffer(vfOffset, 4, vfOffset.Length);
            _vfList = Buffer(vfList.Count > 0 ? vfList.ToArray() : new uint[1], 4, Mathf.Max(1, vfList.Count));
            _border = Buffer(border, 4, border.Length);
            _nodeBuf = new ComputeBuffer(nodeCount, Marshal.SizeOf<GpuNode>());
            _nodeBuf.SetData(nodes);
            _rootBox = new ComputeBuffer(1, 32);
            _leafPos = new ComputeBuffer(Mathf.Max(1, _leafSlots * 3), 12);
            _parentBuf = Buffer(parent, 8, nodeCount);
            _levelNodes = Buffer(levelNodes.Count > 0 ? levelNodes.ToArray() : new int[1], 4, Mathf.Max(1, levelNodes.Count));
            // The other parts' boxes on the card: each part bit's vertices, each other part's bits (as lists).
            var bitOffset = new uint[_partBits + 1];
            var bitList = new List<uint>();
            for (int b = 0; b < _partBits; b++)
            {
                bitOffset[b] = (uint)bitList.Count;
                foreach (int v in _bitVertices[b]) bitList.Add((uint)v);
            }
            bitOffset[_partBits] = (uint)bitList.Count;
            _bitVOffset = Buffer(bitOffset, 4, bitOffset.Length);
            _bitVList = Buffer(bitList.Count > 0 ? bitList.ToArray() : new uint[1], 4, Mathf.Max(1, bitList.Count));
            _bitBox = new ComputeBuffer(Mathf.Max(1, _partBits), 32);
            var otherOffset = new uint[_otherBones.Length + 1];
            var otherList = new List<uint>();
            for (int i = 0; i < _otherBones.Length; i++)
            {
                otherOffset[i] = (uint)otherList.Count;
                foreach (int b in _otherBits[i]) otherList.Add((uint)b);
            }
            otherOffset[_otherBones.Length] = (uint)otherList.Count;
            _otherBitOffset = Buffer(otherOffset, 4, otherOffset.Length);
            _otherBitList = Buffer(otherList.Count > 0 ? otherList.ToArray() : new uint[1], 4, Mathf.Max(1, otherList.Count));
            _hitCount = new ComputeBuffer(1, 4);
            _hits = new ComputeBuffer(HitCapacity, 16);
            _hitCounts = new[] { _hitCount, new ComputeBuffer(1, 4) };
            _hitLists = new[] { _hits, new ComputeBuffer(HitCapacity, 16) };
            _hitNormal = new ComputeBuffer(HitCapacity, 16);
            _nodeMask = Buffer(nodeMask, 4, nodeMask.Length);
            _leafTris = Buffer(leafTris.Length > 0 ? leafTris : new int[1], 4, Mathf.Max(1, leafTris.Length));
            _setMask = Buffer(setMask, 4, setMask.Length);
            _setWhole = Buffer(setWhole, 4, setWhole.Length);
            _otherBuf = new ComputeBuffer(_others.Length, Marshal.SizeOf<GpuOther>());
            _faceN = new ComputeBuffer(Mathf.Max(1, _triCount), 12);
            _angles = new ComputeBuffer(Mathf.Max(1, _triCount), 12);
            _vertN = new ComputeBuffer(Mathf.Max(1, _vertCount), 12);

            foreach (int k in new[] { _kFaces, _kVerts, _kMeasure })
            {
                _cs.SetBuffer(k, "_BodyPos", _bodyPos);
                _cs.SetBuffer(k, "_Tris", _tris);
                _cs.SetBuffer(k, "_FaceN", _faceN);
                _cs.SetBuffer(k, "_Angles", _angles);
                _cs.SetBuffer(k, "_VertN", _vertN);
                _cs.SetBuffer(k, "_VFOffset", _vfOffset);
                _cs.SetBuffer(k, "_VFList", _vfList);
            }
            _cs.SetBuffer(_kFaces, "_FaceNOut", _faceN);
            _cs.SetBuffer(_kFaces, "_AnglesOut", _angles);
            _cs.SetBuffer(_kVerts, "_VertNOut", _vertN);
            _cs.SetBuffer(_kMeasure, "_TriBones", _triBones);
            _cs.SetBuffer(_kMeasure, "_EdgePairs", _edgePairs);
            _cs.SetBuffer(_kMeasure, "_Border", _border);
            _cs.SetBuffer(_kMeasure, "_Nodes", _nodeBuf);
            _cs.SetBuffer(_kMeasure, "_RootBox", _rootBox);
            _cs.SetBuffer(_kMeasure, "_LeafPos", _leafPos);
            _cs.SetBuffer(_kLeaf, "_BodyPos", _bodyPos);
            _cs.SetBuffer(_kLeaf, "_Tris", _tris);
            _cs.SetBuffer(_kLeaf, "_LeafTris", _leafTris);
            _cs.SetBuffer(_kLeaf, "_LeafPosOut", _leafPos);
            _cs.SetBuffer(_kRefit, "_NodesOut", _nodeBuf);
            _cs.SetBuffer(_kRefit, "_RootBoxOut", _rootBox);
            _cs.SetBuffer(_kRefit, "_LeafPos", _leafPos);
            _cs.SetBuffer(_kRefit, "_Parent", _parentBuf);
            _cs.SetBuffer(_kRefit, "_LevelNodes", _levelNodes);
            _cs.SetBuffer(_kBitBoxes, "_BodyPos", _bodyPos);
            _cs.SetBuffer(_kBitBoxes, "_BitVOffset", _bitVOffset);
            _cs.SetBuffer(_kBitBoxes, "_BitVList", _bitVList);
            _cs.SetBuffer(_kBitBoxes, "_BitBox", _bitBox);
            _cs.SetBuffer(_kOtherBoxes, "_BitBoxIn", _bitBox);
            _cs.SetBuffer(_kOtherBoxes, "_OtherBitOffset", _otherBitOffset);
            _cs.SetBuffer(_kOtherBoxes, "_OtherBitList", _otherBitList);
            _cs.SetBuffer(_kOtherBoxes, "_OthersOut", _otherBuf);
            _cs.SetBuffer(_kMeasure, "_HitCount", _hitCount);
            _cs.SetBuffer(_kMeasure, "_Hits", _hits);
            _cs.SetBuffer(_kMeasure, "_HitNormal", _hitNormal);
            // The other parts' bones, once; their boxes are written on the card each moment.
            for (int i = 0; i < _otherBones.Length; i++) _others[i] = new GpuOther { Bone = _otherBones[i] };
            _otherBuf.SetData(_others);
            _cs.SetBuffer(_kMeasure, "_NodeMask", _nodeMask);
            _cs.SetBuffer(_kMeasure, "_LeafTris", _leafTris);
            _cs.SetBuffer(_kMeasure, "_SetMask", _setMask);
            _cs.SetBuffer(_kMeasure, "_SetWhole", _setWhole);
            _cs.SetBuffer(_kMeasure, "_Others", _otherBuf);
            SetBody(bodyWelded);
        }

        static ComputeBuffer Buffer(Array data, int stride, int count)
        {
            var b = new ComputeBuffer(Mathf.Max(1, count), stride);
            b.SetData(data);
            return b;
        }

        // A node's part bits: the bits of its triangles' corners (ClippingBody's branches, for every part at once).
        void MarkNode(int n, uint[] mask, int[] leafTris)
        {
            if (n < 0 || n >= _tree.NodeCount) return;
            _tree.NodeAt(n, out int left, out int right, out int start, out int count);
            if (left < 0)
            {
                for (int i = start; i < start + count; i++)
                    for (int k = 0; k < 3; k++)
                    {
                        int bit = _triPartBone[leafTris[i] * 3 + k];
                        if (bit >= 0) mask[n * _words + (bit >> 5)] |= 1u << (bit & 31);
                    }
                return;
            }
            MarkNode(left, mask, leafTris);
            MarkNode(right, mask, leafTris);
            for (int w = 0; w < _words; w++) mask[n * _words + w] = mask[left * _words + w] | mask[right * _words + w];
        }

        /// <summary>
        /// The body at <paramref name="bodyWelded"/> (as many positions as at the start): the tree refitted, the other parts'
        /// boxes, the normals made on the card.
        /// </summary>
        public void SetBody(Vector3[] bodyWelded)
        {
            BodyTime.Start();
            NodesTime.Start();
            _bodyPos.SetData(bodyWelded);
            NodesTime.Stop();
            BodyTime.Stop();
            BodyMoment();
        }

        /// <summary>The body's positions on the card are this moment's: its normals, its tree's boxes, the other parts' boxes.</summary>
        void BodyMoment()
        {
            _cs.SetInt("_TriCount", _triCount);
            _cs.SetInt("_VertCount", _vertCount);
            if (_triCount > 0) _cs.Dispatch(_kFaces, (_triCount + 63) / 64, 1, 1);
            if (_vertCount > 0) _cs.Dispatch(_kVerts, (_vertCount + 63) / 64, 1, 1);
            // The tree on the card (2026-11-19: the CPU's refit and the boxes sent were 2.6 ms a moment): each leaf slot's
            // corners, then each depth's boxes, deepest first.
            RefitTime.Start();
            if (_leafSlots > 0)
            {
                _cs.SetInt("_LeafSlots", _leafSlots);
                _cs.Dispatch(_kLeaf, (_leafSlots + 63) / 64, 1, 1);
                for (int k = 0; k < _levelStart.Length; k++)
                {
                    _cs.SetInt("_LevelStart", _levelStart[k]);
                    _cs.SetInt("_LevelCount", _levelCount[k]);
                    _cs.Dispatch(_kRefit, (_levelCount[k] + 63) / 64, 1, 1);
                }
            }
            RefitTime.Stop();
            // The other parts' boxes (ClippingBody.BoxOf), from each bone's vertices.
            BoxesTime.Start();
            _cs.SetInt("_BitCount", _partBits);
            _cs.SetInt("_OthersCount", _otherBones.Length);
            if (_partBits > 0) _cs.Dispatch(_kBitBoxes, (_partBits + 63) / 64, 1, 1);
            if (_otherBones.Length > 0) _cs.Dispatch(_kOtherBoxes, (_otherBones.Length + 63) / 64, 1, 1);
            BoxesTime.Stop();
        }

        // ── Posing on the card (2026-11-19: the CPU's posing was 16 ms a moment, and its 4.5 MB of positions were sent) ──

        /// <summary>
        /// What posing one mesh reads (as <see cref="SkeletonCopy.BakeQuick(SkinnedMeshRenderer, Mesh, float[])"/>), per welded
        /// vertex: its first split vertex's shaped position (mesh space), four bones and weights. <see cref="BoneCount"/>
        /// matrices are its bones' skinning matrices; the one after them, a vertex with no weight's.
        /// </summary>
        public sealed class SkinData
        {
            public readonly Vector3[] Base;
            public readonly int[] Bones;
            public readonly float[] Weights;
            public readonly int BoneCount;

            public SkinData(Vector3[] shapedSplit, BoneWeight[] weightsSplit, WeldMap weld, int boneCount)
            {
                int n = weld.WeldedCount;
                Base = new Vector3[n];
                Bones = new int[n * 4];
                Weights = new float[n * 4];
                BoneCount = boneCount;
                for (int w = 0; w < n; w++)
                {
                    int v = weld.WeldedToOriginal[w][0];
                    Base[w] = shapedSplit[v];
                    BoneWeight bw = weightsSplit[v];
                    int[] b = { bw.boneIndex0, bw.boneIndex1, bw.boneIndex2, bw.boneIndex3 };
                    float[] x = { bw.weight0, bw.weight1, bw.weight2, bw.weight3 };
                    for (int k = 0; k < 4; k++)
                    {
                        Bones[w * 4 + k] = b[k] >= 0 && b[k] < boneCount ? b[k] : -1;
                        Weights[w * 4 + k] = x[k];
                    }
                }
            }
        }

        SkinData _bodySkin;
        SkinData[] _pointSkins;
        int _pointCount, _matrixCount;
        int _sampleCount, _sampleSplit, _split;   // the faces' points (after the vertices), the first block's share, the vertices' split
        int _signedNeed;                          // the points and the faces' points: _signed's length at least
        int Total => _pointCount + (UseFaces ? _sampleCount : 0);
        int[] _pointBones;
        ComputeBuffer _bodyBase, _bodyBones, _bodyWeights, _bodyFallback, _ptBase, _ptBones, _ptWeights, _ptFallback, _mats;
        Vector4[] _matRows;

        /// <summary>The body's skin and the points' (each mesh and set of weights, in order), and each point's body bone: once a Check.</summary>
        public void SetSkins(SkinData body, IReadOnlyList<SkinData> points, int[] pointBones)
        {
            _bodySkin = body;
            _pointSkins = new SkinData[points.Count];
            for (int i = 0; i < points.Count; i++) _pointSkins[i] = points[i];
            _matrixCount = body.BoneCount + 1;
            foreach (SkinData d in points) _matrixCount += d.BoneCount + 1;
            _matRows = new Vector4[_matrixCount * 3];
            _mats?.Release();
            _mats = new ComputeBuffer(Mathf.Max(1, _matrixCount * 3), 16);
            int matBase = 0;
            (ComputeBuffer b, ComputeBuffer bones, ComputeBuffer w, ComputeBuffer f) Upload(IReadOnlyList<SkinData> skins, int count)
            {
                var bases = new Vector3[Mathf.Max(1, count)];
                var bones = new int[Mathf.Max(1, count) * 4];
                var weights = new float[Mathf.Max(1, count) * 4];
                var fallback = new int[Mathf.Max(1, count)];
                int at = 0;
                foreach (SkinData d in skins)
                {
                    for (int v = 0; v < d.Base.Length; v++, at++)
                    {
                        bases[at] = d.Base[v];
                        for (int k = 0; k < 4; k++)
                        {
                            int bone = d.Bones[v * 4 + k];
                            bones[at * 4 + k] = bone >= 0 ? matBase + bone : -1;
                            weights[at * 4 + k] = d.Weights[v * 4 + k];
                        }
                        fallback[at] = matBase + d.BoneCount;
                    }
                    matBase += d.BoneCount + 1;
                }
                return (Buffer(bases, 12, bases.Length), Buffer(bones, 16, bases.Length), Buffer(weights, 16, bases.Length), Buffer(fallback, 4, bases.Length));
            }
            foreach (ComputeBuffer old in new[] { _bodyBase, _bodyBones, _bodyWeights, _bodyFallback, _ptBase, _ptBones, _ptWeights, _ptFallback }) old?.Release();
            (_bodyBase, _bodyBones, _bodyWeights, _bodyFallback) = Upload(new[] { body }, body.Base.Length);
            _pointCount = 0;
            foreach (SkinData d in points) _pointCount += d.Base.Length;
            (_ptBase, _ptBones, _ptWeights, _ptFallback) = Upload(points, _pointCount);
            _pointBones = pointBones;
            Ensure(_pointCount);
            _pointBone.SetData(pointBones, 0, 0, _pointCount);
            _bonesSent = pointBones;
            ForgetHints();
        }

        /// <summary>
        /// One moment: each skin's matrices (<see cref="SkeletonCopy.PoseMatrices"/>: its bones', then its fallback), body first,
        /// then the points' skins in order. The body and the points are posed on the card, and the body's moment made there.
        /// </summary>
        public void Pose(IReadOnlyList<Matrix4x4[]> matrices)
        {
            BodyTime.Start();
            int row = 0;
            foreach (Matrix4x4[] m in matrices)
                foreach (Matrix4x4 x in m)
                {
                    if (row + 3 > _matRows.Length) break;
                    _matRows[row++] = new Vector4(x.m00, x.m01, x.m02, x.m03);
                    _matRows[row++] = new Vector4(x.m10, x.m11, x.m12, x.m13);
                    _matRows[row++] = new Vector4(x.m20, x.m21, x.m22, x.m23);
                }
            _mats.SetData(_matRows);
            BodyTime.Stop();
            foreach (int k in new[] { _kSkin }) _cs.SetBuffer(k, "_Mats", _mats);
            Skin(_bodyBase, _bodyBones, _bodyWeights, _bodyFallback, _bodyPos, _bodySkin.Base.Length);
            BodyMoment();
            Skin(_ptBase, _ptBones, _ptWeights, _ptFallback, _points, _pointCount);
            if (FilterSeen) RefitScene();
        }

        void Skin(ComputeBuffer bases, ComputeBuffer bones, ComputeBuffer weights, ComputeBuffer fallback, ComputeBuffer into, int count)
        {
            if (count == 0) return;
            _cs.SetBuffer(_kSkin, "_SkinBase", bases);
            _cs.SetBuffer(_kSkin, "_SkinBones", bones);
            _cs.SetBuffer(_kSkin, "_SkinWeights", weights);
            _cs.SetBuffer(_kSkin, "_SkinFallback", fallback);
            _cs.SetBuffer(_kSkin, "_SkinOut", into);
            _cs.SetInt("_SkinCount", count);
            _cs.Dispatch(_kSkin, (count + 63) / 64, 1, 1);
        }

        /// <summary>The posed body's positions (welded; it reads them back).</summary>
        public Vector3[] PosedBody()
        {
            var p = new Vector3[_vertCount];
            if (_vertCount > 0) _bodyPos.GetData(p, 0, 0, _vertCount);
            return p;
        }

        /// <summary>Every posed point's signed distance (<see cref="Pose"/> first), read back whole: the matching pose's, once a Check.</summary>
        public float[] MeasurePosedAll()
        {
            int total = Total;
            var result = new float[total];
            if (total == 0) return result;
            MeasureTime.Start();
            SetMeasureConstants(total);
            _cs.SetInt("_Compact", 0);
            _cs.SetInt("_Gate", 0);   // the matching pose: every face's point measured
            DispatchMeasure(0, total);
            _signed.GetData(result, 0, 0, total);
            MeasureTime.Stop();
            return result;
        }

        /// <summary>The posed points' positions (for checks and tests; it reads them back).</summary>
        public Vector3[] PosedPoints()
        {
            var p = new Vector3[_pointCount];
            if (_pointCount > 0) _points.GetData(p, 0, 0, _pointCount);
            return p;
        }

        /// <summary>The most points inside one measure reads back (<see cref="MeasureInside"/>).</summary>
        public const int HitCapacity = 1 << 20;

        /// <summary>
        /// The posed points (<see cref="Pose"/>) measured; only those inside (signed below −<see cref="ClippingCheck.InsideBelow"/>)
        /// read back, each with its signed distance, in no order.
        /// </summary>
        public int MeasureInside(out int[] index, out float[] signed)
        {
            MeasureInsideStart(0);
            return MeasureInsideEnd(0, out index, out signed);
        }

        // Two slots, so the next moment is posed and measured while this one's answers come back (2026-11-19).
        ComputeBuffer[] _hitCounts, _hitLists;
        readonly AsyncGPUReadbackRequest[] _countRequest = new AsyncGPUReadbackRequest[2], _hitsRequest = new AsyncGPUReadbackRequest[2];
        static readonly uint[] Zero = { 0 };

        /// <summary>How many of the points inside are asked for with the count, in one read (more are read after).</summary>
        public const int ReadAhead = 1 << 16;

        /// <summary>
        /// The posed points measured into <paramref name="slot"/> (0 or 1), their read back asked for at once: the card does it
        /// right after this measure, so <see cref="MeasureInsideEnd"/> waits for this moment only, not for one sent after it.
        /// </summary>
        public void MeasureInsideStart(int slot) => MeasureInsideStart(slot, false);

        /// <summary>
        /// As above; <paramref name="generatedOnly"/>: the second block alone (the points after <see cref="SetOrder(Vector3[], int)"/>'s
        /// split, and their faces' points), when the first block's answers are kept. The vertices are measured first, then the
        /// faces' points, whose test reads their corners'.
        /// </summary>
        public void MeasureInsideStart(int slot, bool generatedOnly)
        {
            MeasureTime.Start();
            _hitCounts[slot].SetData(Zero);
            SetMeasureConstants(Total);
            _cs.SetBuffer(_kMeasure, "_HitCount", _hitCounts[slot]);
            _cs.SetBuffer(_kMeasure, "_Hits", _hitLists[slot]);
            _cs.SetInt("_Compact", 1);
            _cs.SetInt("_HitCapacity", HitCapacity);
            _cs.SetInt("_Gate", 0);
            DispatchMeasure(generatedOnly ? _split : 0, _pointCount);
            if (UseFaces && _sampleCount > 0)
            {
                _cs.SetInt("_Gate", 1);
                DispatchMeasure(_pointCount + (generatedOnly ? _sampleSplit : 0), _pointCount + _sampleCount);
            }
            _cs.SetInt("_Compact", 0);
            RunFilters(slot);
            _countRequest[slot] = AsyncGPUReadback.Request(_hitCounts[slot]);
            _hitsRequest[slot] = AsyncGPUReadback.Request(_hitLists[slot], ReadAhead * 16, 0);
            MeasureTime.Stop();
        }

        /// <summary>The points inside of the measure in <paramref name="slot"/> (waits for it), each with its signed distance, in no order.</summary>
        public int MeasureInsideEnd(int slot, out int[] index, out float[] signed) => MeasureInsideEnd(slot, out index, out signed, out _);

        /// <summary>As above, with why each was left out by the filters on the card (<see cref="ClippingResult.LeftOutNone"/>: counted).</summary>
        public int MeasureInsideEnd(int slot, out int[] index, out float[] signed, out byte[] leftOut)
        {
            MeasureTime.Start();
            _countRequest[slot].WaitForCompletion();
            int n = _countRequest[slot].hasError ? 0 : (int)Math.Min(_countRequest[slot].GetData<uint>()[0], (uint)HitCapacity);
            var hits = new Vector4[n];
            _hitsRequest[slot].WaitForCompletion();
            if (n > 0 && !_hitsRequest[slot].hasError)
            {
                var ahead = _hitsRequest[slot].GetData<Vector4>();
                int first = Math.Min(n, ReadAhead);
                for (int i = 0; i < first; i++) hits[i] = ahead[i];
                if (n > ReadAhead)
                {
                    var rest = new Vector4[n - ReadAhead];
                    _hitLists[slot].GetData(rest, 0, ReadAhead, rest.Length);
                    Array.Copy(rest, 0, hits, ReadAhead, rest.Length);
                }
            }
            index = new int[n];
            signed = new float[n];
            leftOut = new byte[n];
            for (int i = 0; i < n; i++)
            {
                index[i] = BitConverter.SingleToInt32Bits(hits[i].x);
                signed[i] = hits[i].y;
                leftOut[i] = (byte)Mathf.RoundToInt(hits[i].z);   // 1 the matching pose, 2 front faces, 3 cannot be seen (ClippingResult's)
            }
            MeasureTime.Stop();
            return n;
        }

        // ── The filters on the card (2026-11-19, the owner: back faces and what can be seen) ──

        /// <summary>Leave Out Clipping of the Matching Pose (with <see cref="SetStill"/>), Count Only Clipping Through Back Faces, Count Only Clipping That Can Be Seen (with <see cref="SetFilterMeshes"/>).</summary>
        public bool FilterStill, FilterFront, FilterSeen;

        /// <summary>Count Clipping Inside Faces: the faces' points measured too (<see cref="SetFacePoints"/> first).</summary>
        public bool UseFaces;

        ComputeBuffer _faceStart;
        int[] _faceStartCpu, _trisCpu, _skinFirstFace;
        int[][] _skinTriangles;
        IReadOnlyList<int> _skinTestScene;

        /// <summary>How many points are vertices (a hit at or past this is a face's point, <see cref="SampleCorners"/>).</summary>
        public int RealPoints => _pointCount;
        public int FacePointCount => _sampleCount;

        /// <summary>The corners (as points) of face point <paramref name="sample"/>'s face.</summary>
        public void SampleCorners(int sample, out int a, out int b, out int c)
        {
            // The last face whose first point is at or before it (as the card's FaceOf).
            int lo = 0, hi = _faceStartCpu.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (_faceStartCpu[mid] <= sample) lo = mid;
                else hi = mid;
            }
            a = _trisCpu[lo * 3];
            b = _trisCpu[lo * 3 + 1];
            c = _trisCpu[lo * 3 + 2];
        }

        void SetFaceBuffers(int kernel)
        {
            _cs.SetBuffer(kernel, "_PtTris", _ptTris ?? NoTris);
            _cs.SetBuffer(kernel, "_FaceStart", _faceStart ?? _hitCount);
            _cs.SetInt("_FaceCount", _faceStartCpu != null ? _faceStartCpu.Length - 1 : 0);
            _cs.SetInt("_RealPoints", _pointCount);
        }

        /// <summary>
        /// The faces' points (2026-11-19, step 2 of the route): inside each face whose longest edge is over 2 spacings, a
        /// grid <paramref name="spacing"/> apart (by the positions now), off its edges; each takes the bone and the last
        /// triangle of its nearest corner and its face's occluders. Only each face's count is kept: the card makes each point
        /// from its corners where it is used (2026-11-19: 3.9 million points kept were 280 MB). Made once a session, after
        /// <see cref="SetFilterMeshes"/>; the first block's (the weights now) first.
        /// </summary>
        public void SetFacePoints(float spacing)
        {
            Vector3[] at = PosedPoints();
            int faces = _trisCpu.Length / 3;
            var start = new int[faces + 1];
            long total = 0;
            for (int f = 0; f < faces; f++)
            {
                start[f] = (int)total;
                int a = _trisCpu[f * 3], b = _trisCpu[f * 3 + 1], c = _trisCpu[f * 3 + 2];
                if (a == b || b == c || a == c) continue;
                float longest = Mathf.Max((at[a] - at[b]).magnitude, Mathf.Max((at[b] - at[c]).magnitude, (at[c] - at[a]).magnitude));
                if (!(longest < 1e3f)) continue;
                int m = Mathf.Min(Mathf.CeilToInt(longest / Mathf.Max(spacing, 1e-5f)), 64);
                if (m >= 3) total += (m - 1) * (m - 2) / 2;
            }
            if (total + _pointCount > int.MaxValue / 2) throw new InvalidOperationException("too many faces' points");
            start[faces] = (int)total;
            _faceStartCpu = start;
            _sampleCount = (int)total;
            // The first block's share: up to the first face of the first skin looked at through the generated weights.
            _sampleSplit = _sampleCount;
            for (int k = 0; k < _skinFirstFace.Length - 1; k++)
                if (_skinTestScene != null && k < _skinTestScene.Count && _skinTestScene[k] != 0) { _sampleSplit = start[_skinFirstFace[k]]; break; }
            _faceStart?.Release();
            _faceStart = Buffer(start, 4, start.Length);
            // Each point's distance in the matching pose has a place.
            _signedNeed = _pointCount + _sampleCount;
            if (_signed != null && _signed.count < _signedNeed)
            {
                _signed.Release();
                _signed = new ComputeBuffer(_signedNeed, 4);
                _cs.SetBuffer(_kMeasure, "_Signed", _signed);
            }
        }

        ComputeBuffer _stillBuf, _ptTris, _ptVFOffset, _ptVFList, _ptScene, _sceneTris, _sceneLeafTris, _sceneNodes, _sceneRoot, _sceneRootNode,
            _sceneLeafPos, _sceneParent, _sceneLevelNodes, _seenFrom;
        int _sceneSlots;
        int[] _sceneLevelStart, _sceneLevelCount;
        bool _haveMeshes;

        /// <summary>Each point's signed distance in the matching pose (Leave Out Clipping of the Matching Pose).</summary>
        public void SetStill(float[] still)
        {
            _stillBuf?.Release();
            _stillBuf = Buffer(still.Length > 0 ? still : new float[1], 4, Mathf.Max(1, still.Length));
        }

        /// <summary>
        /// The meshes' triangles (each skin's, welded), for the back faces' fronts and the occluders, made after the first
        /// <see cref="Pose"/>: <paramref name="sceneMask"/> per skin, which occluders hold it (bit 0 those of the weights now, bit 1
        /// the generated's); <paramref name="testScene"/> per skin, which its skin is looked at through. As the viewer's
        /// occluders: the body and each shown mesh, with the generated weights where it has them.
        /// </summary>
        public void SetFilterMeshes(IReadOnlyList<int[]> skinTriangles, IReadOnlyList<int> sceneMask, IReadOnlyList<int> testScene)
        {
            int skins = _pointSkins.Length;
            _skinTriangles = new int[skins][];
            for (int k = 0; k < skins; k++) _skinTriangles[k] = skinTriangles[k];
            _skinTestScene = testScene;
            _skinFirstFace = new int[skins + 1];
            var offset = new int[skins + 1];
            for (int k = 0; k < skins; k++) offset[k + 1] = offset[k] + _pointSkins[k].Base.Length;
            // The points' triangles and each point's triangles (the fronts).
            var tris = new List<int>();
            var vf = new List<int>[_pointCount];
            for (int k = 0; k < skins; k++)
            {
                int[] t = skinTriangles[k];
                _skinFirstFace[k] = tris.Count / 3;
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    int ti = tris.Count / 3;
                    for (int c = 0; c < 3; c++)
                    {
                        int pnt = offset[k] + t[i + c];
                        tris.Add(pnt);
                        (vf[pnt] ??= new List<int>(6)).Add(ti);
                    }
                }
            }
            var vfOffset = new uint[_pointCount + 1];
            var vfList = new List<uint>();
            for (int i = 0; i < _pointCount; i++)
            {
                vfOffset[i] = (uint)vfList.Count;
                if (vf[i] != null) foreach (int t in vf[i]) vfList.Add((uint)t);
            }
            vfOffset[_pointCount] = (uint)vfList.Count;
            _skinFirstFace[skins] = tris.Count / 3;
            _trisCpu = tris.ToArray();
            var scene = new uint[Mathf.Max(1, _pointCount)];
            for (int k = 0; k < skins; k++) for (int i = offset[k]; i < offset[k + 1]; i++) scene[i] = (uint)testScene[k];
            foreach (ComputeBuffer b in new[] { _ptTris, _ptVFOffset, _ptVFList, _ptScene }) b?.Release();
            _ptTris = Buffer(tris.Count > 0 ? tris.ToArray() : new int[3], 12, Mathf.Max(1, tris.Count / 3));
            _ptVFOffset = Buffer(vfOffset, 4, vfOffset.Length);
            _ptVFList = Buffer(vfList.Count > 0 ? vfList.ToArray() : new uint[1], 4, Mathf.Max(1, vfList.Count));
            _ptScene = Buffer(scene, 4, scene.Length);

            // The occluders: two trees (the weights now, the generated), the body's triangles and each skin's, built at the positions now.
            Vector3[] bodyAt = PosedBody(), pointsAt = PosedPoints();
            var all = new Vector3[_vertCount + _pointCount];
            Array.Copy(bodyAt, all, _vertCount);
            Array.Copy(pointsAt, 0, all, _vertCount, _pointCount);
            int[] bodyTris = _parts.Triangles;
            var sceneTris = new List<int>();
            var leafTris = new List<int>();
            var nodes = new List<GpuNode>();
            var parent = new List<int>();
            var depthOf = new List<int>();
            var rootNode = new uint[2];
            int deepest = 0;
            for (int sc = 0; sc < 2; sc++)
            {
                var own = new List<int>(bodyTris);
                for (int k = 0; k < skins; k++)
                {
                    if ((sceneMask[k] & (1 << sc)) == 0) continue;
                    int[] t = skinTriangles[k];
                    foreach (int c in t) own.Add(_vertCount + offset[k] + c);
                }
                int triBase = sceneTris.Count / 3, slotBase = leafTris.Count, nodeBase = nodes.Count;
                sceneTris.AddRange(own);
                BVHTree tree = BVHTree.ForPicking(all, own.ToArray());
                foreach (int lt in tree.LeafTriangles) leafTris.Add(triBase + lt);
                rootNode[sc] = (uint)nodeBase;
                var d = new int[Math.Max(1, tree.NodeCount)];
                for (int n = 0; n < tree.NodeCount; n++)
                {
                    tree.NodeAt(n, out int left, out int right, out int start, out int count);
                    nodes.Add(new GpuNode { A = left >= 0 ? nodeBase + left : -1 - (slotBase + start), B = left >= 0 ? nodeBase + right : count });
                    parent.Add(-1);
                    parent.Add(sc);
                    depthOf.Add(0);
                }
                for (int n = 0; n < tree.NodeCount; n++)
                {
                    tree.NodeAt(n, out int left, out int right, out _, out _);
                    if (left < 0) continue;
                    foreach (var (child, side) in new[] { (left, 0), (right, 1) })
                    {
                        parent[(nodeBase + child) * 2] = nodeBase + n;
                        parent[(nodeBase + child) * 2 + 1] = side;
                    }
                }
                // Each node's depth, walked down from the root.
                var walk = new Stack<int>();
                if (tree.NodeCount > 0) walk.Push(0);
                while (walk.Count > 0)
                {
                    int n = walk.Pop();
                    tree.NodeAt(n, out int left, out int right, out _, out _);
                    deepest = Math.Max(deepest, depthOf[nodeBase + n]);
                    if (left < 0) continue;
                    depthOf[nodeBase + left] = depthOf[nodeBase + right] = depthOf[nodeBase + n] + 1;
                    walk.Push(left);
                    walk.Push(right);
                }
            }
            if (deepest + 2 > 20) throw new InvalidOperationException($"The occluders' tree is {deepest} levels deep; the card's search goes 18 deep at most.");
            var levelNodes = new List<int>();
            _sceneLevelStart = new int[deepest + 1];
            _sceneLevelCount = new int[deepest + 1];
            for (int dd = deepest, k = 0; dd >= 0; dd--, k++)
            {
                _sceneLevelStart[k] = levelNodes.Count;
                for (int n = 0; n < nodes.Count; n++) if (depthOf[n] == dd) levelNodes.Add(n);
                _sceneLevelCount[k] = levelNodes.Count - _sceneLevelStart[k];
            }
            _sceneSlots = leafTris.Count;
            foreach (ComputeBuffer b in new[] { _sceneTris, _sceneLeafTris, _sceneNodes, _sceneRoot, _sceneRootNode, _sceneLeafPos, _sceneParent, _sceneLevelNodes, _seenFrom }) b?.Release();
            _sceneTris = Buffer(sceneTris.ToArray(), 12, sceneTris.Count / 3);
            _sceneLeafTris = Buffer(leafTris.ToArray(), 4, leafTris.Count);
            _sceneNodes = new ComputeBuffer(Math.Max(1, nodes.Count), Marshal.SizeOf<GpuNode>());
            _sceneNodes.SetData(nodes);
            _sceneRoot = new ComputeBuffer(2, 32);
            _sceneRootNode = Buffer(rootNode, 4, 2);
            _sceneLeafPos = new ComputeBuffer(Math.Max(1, _sceneSlots * 3), 12);
            _sceneParent = Buffer(parent.ToArray(), 8, Math.Max(1, nodes.Count));
            _sceneLevelNodes = Buffer(levelNodes.Count > 0 ? levelNodes.ToArray() : new int[1], 4, Math.Max(1, levelNodes.Count));
            // The directions round the sphere a skin is looked at from (ClippingCheck's, the same order).
            var dirs = new Vector4[ClippingFilters.SeenDirections];
            float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
            for (int i = 0; i < dirs.Length; i++)
            {
                float y = 1f - (i + 0.5f) * 2f / dirs.Length, r = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)), a = i * golden;
                dirs[i] = new Vector4(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r, 0f);
            }
            _seenFrom = Buffer(dirs, 16, dirs.Length);
            _haveMeshes = true;
            RefitScene();
        }

        /// <summary>The occluders' trees moved to the positions now (after each <see cref="Pose"/>, while Can Be Seen is on).</summary>
        void RefitScene()
        {
            if (!_haveMeshes || _sceneSlots == 0) return;
            _cs.SetBuffer(_kSceneLeaf, "_SceneTris", _sceneTris);
            _cs.SetBuffer(_kSceneLeaf, "_SceneLeafTris", _sceneLeafTris);
            _cs.SetBuffer(_kSceneLeaf, "_BodyPos", _bodyPos);
            _cs.SetBuffer(_kSceneLeaf, "_Points", _points);
            _cs.SetBuffer(_kSceneLeaf, "_LeafPosOut", _sceneLeafPos);
            _cs.SetInt("_SceneSlots", _sceneSlots);
            _cs.SetInt("_VertCount", _vertCount);
            _cs.Dispatch(_kSceneLeaf, (_sceneSlots + 63) / 64, 1, 1);
            _cs.SetBuffer(_kRefit, "_NodesOut", _sceneNodes);
            _cs.SetBuffer(_kRefit, "_RootBoxOut", _sceneRoot);
            _cs.SetBuffer(_kRefit, "_LeafPos", _sceneLeafPos);
            _cs.SetBuffer(_kRefit, "_Parent", _sceneParent);
            _cs.SetBuffer(_kRefit, "_LevelNodes", _sceneLevelNodes);
            for (int k = 0; k < _sceneLevelStart.Length; k++)
            {
                _cs.SetInt("_LevelStart", _sceneLevelStart[k]);
                _cs.SetInt("_LevelCount", _sceneLevelCount[k]);
                _cs.Dispatch(_kRefit, (_sceneLevelCount[k] + 63) / 64, 1, 1);
            }
            // The body's tree is refitted with these names too: bound back.
            _cs.SetBuffer(_kRefit, "_NodesOut", _nodeBuf);
            _cs.SetBuffer(_kRefit, "_RootBoxOut", _rootBox);
            _cs.SetBuffer(_kRefit, "_LeafPos", _leafPos);
            _cs.SetBuffer(_kRefit, "_Parent", _parentBuf);
            _cs.SetBuffer(_kRefit, "_LevelNodes", _levelNodes);
        }

        /// <summary>The filters on the points the measure in <paramref name="slot"/> found inside, in ClippingCheck.Run's order.</summary>
        void RunFilters(int slot)
        {
            int most = Math.Min(HitCapacity, Total);
            _cs.SetInt("_HitsMax", most);
            if ((FilterStill && _stillBuf != null) || (FilterFront && _haveMeshes))
            {
                _cs.SetInt("_UseStill", FilterStill && _stillBuf != null ? 1 : 0);
                _cs.SetInt("_UseFront", FilterFront && _haveMeshes ? 1 : 0);
                _cs.SetFloat("_StillTolerance", ClippingFilters.StillTolerance);
                _cs.SetFloat("_OneSided", ClippingFilters.OneSidedAtLeast);
                _cs.SetBuffer(_kFronts, "_HitCount", _hitCounts[slot]);
                _cs.SetBuffer(_kFronts, "_HitsOut", _hitLists[slot]);
                _cs.SetBuffer(_kFronts, "_Still", _stillBuf ?? _signed);
                _cs.SetBuffer(_kFronts, "_PtTris", _ptTris ?? NoTris);
                _cs.SetBuffer(_kFronts, "_PtVFOffset", _ptVFOffset ?? _hitCount);
                _cs.SetBuffer(_kFronts, "_PtVFList", _ptVFList ?? _hitCount);
                _cs.SetBuffer(_kFronts, "_Points", _points);
                _cs.SetBuffer(_kFronts, "_Nodes", _nodeBuf);
                _cs.SetBuffer(_kFronts, "_RootBox", _rootBox);
                _cs.SetBuffer(_kFronts, "_LeafPos", _leafPos);
                SetFaceBuffers(_kFronts);
                _cs.Dispatch(_kFronts, (most + 63) / 64, 1, 1);
            }
            if (FilterSeen && _haveMeshes)
            {
                _cs.SetBuffer(_kSeen, "_HitCount", _hitCounts[slot]);
                _cs.SetBuffer(_kSeen, "_HitsOut", _hitLists[slot]);
                _cs.SetBuffer(_kSeen, "_HitNormal", _hitNormal);
                _cs.SetBuffer(_kSeen, "_Points", _points);
                _cs.SetBuffer(_kSeen, "_PtScene", _ptScene);
                SetFaceBuffers(_kSeen);
                _cs.SetBuffer(_kSeen, "_SceneNodes", _sceneNodes);
                _cs.SetBuffer(_kSeen, "_SceneRoot", _sceneRoot);
                _cs.SetBuffer(_kSeen, "_SceneRootNode", _sceneRootNode);
                _cs.SetBuffer(_kSeen, "_SceneLeafPos", _sceneLeafPos);
                _cs.SetBuffer(_kSeen, "_SeenFrom", _seenFrom);
                _cs.Dispatch(_kSeen, (most + 63) / 64, 1, 1);
            }
        }

        /// <summary>
        /// The points' last closest triangles forgotten (each search starts from its point's last one: 2026-11-19). Done when the
        /// points change (another set of meshes); a stale one only makes a search slower, never wrong.
        /// </summary>
        public void ForgetHints()
        {
            if (_lastTri == null) return;
            var none = new int[_capacity];
            for (int i = 0; i < none.Length; i++) none[i] = -1;
            _lastTri.SetData(none);
        }

        /// <summary>Whether each search starts from its point's last closest triangle (on; off for profiling).</summary>
        public bool UseHints = true;

        /// <summary>
        /// The measure of the points from <paramref name="first"/> to before <paramref name="end"/>, in pieces of at most 65,535
        /// groups (Direct3D 11's most; a dispatch over it is dropped without a word: the faces' points, 2026-11-19).
        /// </summary>
        void DispatchMeasure(int first, int end)
        {
            const int most = 65535 * 64;
            for (int at = first; at < end; at += most)
            {
                int stop = Math.Min(end, at + most);
                _cs.SetInt("_First", at);
                _cs.SetInt("_MeasureEnd", stop);
                _cs.Dispatch(_kMeasure, (stop - at + 63) / 64, 1, 1);
            }
        }

        ComputeBuffer NoTris => _noTris ??= new ComputeBuffer(1, 12);
        ComputeBuffer _noTris;

        void SetMeasureConstants(int n)
        {
            _cs.SetInt("_First", 0);
            _cs.SetInt("_MeasureEnd", n);
            _cs.SetInt("_RealPoints", _pointCount);
            _cs.SetInt("_Gate", 0);
            SetFaceBuffers(_kMeasure);
            _cs.SetBuffer(_kMeasure, "_WholeDist", _wholeDist);
            _cs.SetInt("_UseHint", UseHints ? 1 : 0);
            _cs.SetInt("_PointCount", n);
            _cs.SetInt("_W", _words);
            _cs.SetInt("_BoneCount", _boneCount);
            _cs.SetInt("_OthersCount", _otherBones.Length);
            _cs.SetInt("_Stages", Stages);
            _cs.SetInt("_Ordered", _orderCount == _pointCount ? 1 : 0);
            _cs.SetFloat("_Below", ClippingCheck.InsideBelow);
            _cs.SetFloat("_OwnReach", ClippingBody.OwnPartReach);
            _cs.SetFloat("_OtherReach", ClippingBody.OtherPartReach);
            _cs.SetFloat("_OnEdge", ClippingParts.OnEdge);
        }

        /// <summary>
        /// The order the card takes the next measures' points in (2026-11-19): near points together, along a Z curve through
        /// <paramref name="points"/>' box, so the threads of a group walk the same branches of the tree. Made once a Check, from the
        /// matching pose; any later positions of the same points keep it. Answers come back in the points' own order.
        /// </summary>
        public void SetOrder(Vector3[] points) => SetOrder(points, 0);

        /// <summary>
        /// As above, the points before <paramref name="split"/> and those after it ordered apart, so the block of either is one
        /// range of the order (<see cref="MeasureInsideStart(int, bool)"/>: the generated weights' alone).
        /// </summary>
        public void SetOrder(Vector3[] points, int split)
        {
            int n = points.Length;
            if (n == 0) { _orderCount = 0; return; }
            Vector3 lo = points[0], hi = points[0];
            foreach (Vector3 q in points) { lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); }
            Vector3 size = Vector3.Max(hi - lo, Vector3.one * 1e-6f);
            var keys = new ulong[n];
            var order = new int[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 c = points[i] - lo;
                keys[i] = Spread((uint)(1023f * c.x / size.x)) | Spread((uint)(1023f * c.y / size.y)) << 1 | Spread((uint)(1023f * c.z / size.z)) << 2;
                order[i] = i;
            }
            split = Mathf.Clamp(split, 0, n);
            _split = split;
            if (split > 0 && split < n)
            {
                Array.Sort(keys, order, 0, split);
                Array.Sort(keys, order, split, n - split);
            }
            else Array.Sort(keys, order);
            Ensure(n);
            _order.SetData(order, 0, 0, n);
            _orderCount = n;
        }

        static ulong Spread(uint v)
        {
            ulong x = Math.Min(v, 1023u);
            x = (x | x << 16) & 0x030000FFUL;
            x = (x | x << 8) & 0x0300F00FUL;
            x = (x | x << 4) & 0x030C30C3UL;
            x = (x | x << 2) & 0x09249249UL;
            return x;
        }

        void Ensure(int n)
        {
            if (n <= _capacity) return;
            _points?.Release();
            _pointBone?.Release();
            _signed?.Release();
            _order?.Release();
            _lastTri?.Release();
            _capacity = Mathf.NextPowerOfTwo(n);
            _points = new ComputeBuffer(_capacity, 12);
            _pointBone = new ComputeBuffer(_capacity, 4);
            _signed = new ComputeBuffer(Math.Max(_capacity, _signedNeed), 4);
            _order = new ComputeBuffer(_capacity, 4);
            _lastTri = new ComputeBuffer(_capacity, 4);
            _wholeDist?.Release();
            _wholeDist = new ComputeBuffer(_capacity, 4);
            _cs.SetBuffer(_kMeasure, "_Points", _points);
            _cs.SetBuffer(_kMeasure, "_PointBone", _pointBone);
            _cs.SetBuffer(_kMeasure, "_Signed", _signed);
            _cs.SetBuffer(_kMeasure, "_Order", _order);
            _cs.SetBuffer(_kMeasure, "_LastTri", _lastTri);
            _cs.SetBuffer(_kMeasure, "_WholeDist", _wholeDist);
            ForgetHints();
            _bonesSent = null;
            _orderCount = 0;
        }

        /// <summary>
        /// The signed distance of each point (welded clothing positions) to the body as last set, measured against the body bone
        /// in <paramref name="bones"/> (−1: none), as <see cref="ClippingBody.Measure"/> with <see cref="ClippingCheck.InsideBelow"/>;
        /// float.MaxValue where nothing answers.
        /// </summary>
        public float[] Measure(Vector3[] points, int[] bones)
        {
            int n = points.Length;
            var result = new float[n];
            if (n == 0) return result;
            MeasureTime.Start();
            Ensure(n);
            _points.SetData(points, 0, 0, n);
            // The bones change only with the meshes: sent again only for another array.
            if (!ReferenceEquals(bones, _bonesSent))
            {
                _pointBone.SetData(bones, 0, 0, n);
                _bonesSent = bones;
            }
            _cs.SetInt("_Ordered", _orderCount == n ? 1 : 0);
            _cs.SetInt("_UseHint", UseHints ? 1 : 0);
            _cs.SetInt("_First", 0);
            _cs.SetInt("_MeasureEnd", n);
            SetFaceBuffers(_kMeasure);
            _cs.SetInt("_RealPoints", n);   // no faces' points here
            _cs.SetInt("_Gate", 0);
            _cs.SetInt("_PointCount", n);
            _cs.SetInt("_W", _words);
            _cs.SetInt("_BoneCount", _boneCount);
            _cs.SetInt("_OthersCount", _otherBones.Length);
            _cs.SetInt("_Stages", Stages);
            _cs.SetFloat("_Below", ClippingCheck.InsideBelow);
            _cs.SetFloat("_OwnReach", ClippingBody.OwnPartReach);
            _cs.SetFloat("_OtherReach", ClippingBody.OtherPartReach);
            _cs.SetFloat("_OnEdge", ClippingParts.OnEdge);
            _cs.Dispatch(_kMeasure, (n + 63) / 64, 1, 1);
            _signed.GetData(result, 0, 0, n);
            MeasureTime.Stop();
            return result;
        }

        public void Dispose()
        {
            foreach (ComputeBuffer b in new[] { _bodyPos, _tris, _triBones, _edgePairs, _vfOffset, _vfList, _border, _nodeBuf, _nodeMask,
                         _rootBox, _leafPos, _parentBuf, _levelNodes, _bitVOffset, _bitVList, _bitBox, _otherBitOffset, _otherBitList, _hitCount, _hits,
                         _hitCounts?[1], _hitLists?[1], _hitNormal, _stillBuf, _ptTris, _ptVFOffset, _ptVFList, _ptScene, _sceneTris, _sceneLeafTris,
                         _sceneNodes, _sceneRoot, _sceneRootNode, _sceneLeafPos, _sceneParent, _sceneLevelNodes, _seenFrom, _wholeDist, _faceStart, _noTris,
                         _bodyBase, _bodyBones, _bodyWeights, _bodyFallback, _ptBase, _ptBones, _ptWeights, _ptFallback, _mats, _lastTri,
                         _leafTris, _setMask, _setWhole, _otherBuf, _faceN, _angles, _vertN, _points, _pointBone, _signed })
                b?.Release();
            if (_cs != null) UnityEngine.Object.DestroyImmediate(_cs);
        }
    }
}
