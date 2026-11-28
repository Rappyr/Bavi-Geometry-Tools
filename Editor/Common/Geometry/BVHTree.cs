using BaviGeometry.Common;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    public struct BVHHit
    {
        public bool Valid;
        public Vector3 ClosestPoint;
        public float Distance;
        public int TriangleIndex;
        public Vector3 Barycentric; // (w0, w1, w2)
        public int NearestVertexOriginal; // closest original vertex index of the hit triangle
        /// <summary>
        /// When the hit came from a display (skinned) raycast, this is the actual
        /// world-space hit point on the posed mesh. Zero otherwise.
        /// </summary>
        public Vector3 DisplayWorldPoint;
    }

    public partial class BVHTree
    {
        const int MAX_LEAF_SIZE = 4;

        struct BVHNode
        {
            public Bounds Bounds;
            public int Left, Right; // child indices, or -1
            public int TriStart, TriCount; // leaf data
        }

        BVHNode[] _nodes;
        int _nodeCount;
        int[] _triIndices; // triangle indices (each = base index into Triangles / 3)
        Vector3[] _verts;
        int[] _tris;

        public BVHTree(Vector3[] vertices, int[] triangles) : this(vertices, triangles, select: false) { }

        /// <summary>
        /// The Mesh Editor's picking tree (its raycasts, the hover, the brushes' snapshot): the same
        /// split rule as every tree (the longest axis, half the triangles each side by centroid),
        /// found by selecting the middle instead of sorting the range, on several threads
        /// (BVHTree.Picking.cs). The experience review of 2026-10-10 measured 1.5 s to build one
        /// 80k-vertex mesh's tree with the sort and 9.2 s for five, paid at the first hover after
        /// Tab, after every topology operation and after every Ctrl+Z or Ctrl+Y across one; this
        /// build takes 22 and 65 ms. A ray finds the same nearest distance and point as in the
        /// sorted tree; among triangles at exactly the same distance (a ray through a shared edge or
        /// corner) it may name another of them. The transfers keep the sorted tree, so their results
        /// stay what they were to the bit.
        /// </summary>
        internal static BVHTree ForPicking(Vector3[] vertices, int[] triangles) => new BVHTree(vertices, triangles, select: true);

        BVHTree(Vector3[] vertices, int[] triangles, bool select)
        {
            _verts = vertices;
            _tris = triangles;
            int triCount = triangles.Length / 3;

            _triIndices = new int[triCount];
            for (int i = 0; i < triCount; i++)
                _triIndices[i] = i;

            if (select)
            {
                BuildForPicking(triCount);
                return;
            }

            _nodes = new BVHNode[Mathf.Max(triCount * 2, 16)];
            _nodeCount = 0;
            BuildRecursive(0, triCount, new BuildScratch(vertices, triangles, triCount));
        }

        /// <summary>
        /// Refit all bounding boxes in-place without rebuilding the tree structure.
        /// O(N) with zero allocations. Call after vertex positions have been updated.
        /// </summary>
        public void Refit()
        {
            RefitCount++;
            // This pass does not keep the copy the partial refit compares against
            // (BVHTree.PartialRefit.cs), so a later partial refit starts with a full one.
            _fittedValid = false;
            if (_nodeCount == 0) return;

            // MEASURED, 2.0.24: the recursive refit below took 42.6 ms on an 80k-vertex mesh
            // (ReachPerformanceBenchmarks E3), and a single-mesh drag pays one per frame — the
            // hover raycast refits the BVH every apply marks dirty. The cost was the shape of the
            // code, not the work: Vector3.Min/Max calls per corner, and every parent rebuilding its
            // children's min/max out of Bounds' centre and extents. This pass is the same tree
            // walked once in reverse — BuildRecursive numbers a node before its children, so every
            // child is refitted before its parent — with plain float compares and the min/max kept
            // as min/max until each node's Bounds is written once.
            if (_refitMin == null || _refitMin.Length < _nodeCount)
            {
                _refitMin = new Vector3[_nodeCount];
                _refitMax = new Vector3[_nodeCount];
            }
            Vector3[] verts = _verts;
            int[] tris = _tris;
            for (int n = _nodeCount - 1; n >= 0; n--)
            {
                ref BVHNode node = ref _nodes[n];
                float minX, minY, minZ, maxX, maxY, maxZ;
                if (node.Left < 0)
                {
                    minX = minY = minZ = float.MaxValue;
                    maxX = maxY = maxZ = float.MinValue;
                    int end = node.TriStart + node.TriCount;
                    for (int i = node.TriStart; i < end; i++)
                    {
                        int ti = _triIndices[i] * 3;
                        for (int v = 0; v < 3; v++)
                        {
                            Vector3 p = verts[tris[ti + v]];
                            if (p.x < minX) minX = p.x;
                            if (p.x > maxX) maxX = p.x;
                            if (p.y < minY) minY = p.y;
                            if (p.y > maxY) maxY = p.y;
                            if (p.z < minZ) minZ = p.z;
                            if (p.z > maxZ) maxZ = p.z;
                        }
                    }
                }
                else
                {
                    Vector3 lmin = _refitMin[node.Left], lmax = _refitMax[node.Left];
                    Vector3 rmin = _refitMin[node.Right], rmax = _refitMax[node.Right];
                    minX = lmin.x < rmin.x ? lmin.x : rmin.x;
                    minY = lmin.y < rmin.y ? lmin.y : rmin.y;
                    minZ = lmin.z < rmin.z ? lmin.z : rmin.z;
                    maxX = lmax.x > rmax.x ? lmax.x : rmax.x;
                    maxY = lmax.y > rmax.y ? lmax.y : rmax.y;
                    maxZ = lmax.z > rmax.z ? lmax.z : rmax.z;
                }
                var min = new Vector3(minX, minY, minZ);
                var max = new Vector3(maxX, maxY, maxZ);
                _refitMin[n] = min;
                _refitMax[n] = max;
                node.Bounds.SetMinMax(min, max);
            }
        }

        // The refit's per-node min and max, kept so a parent merges exact corners rather than
        // corners rebuilt from Bounds' centre and extents. Sized to the nodes in use, once.
        Vector3[] _refitMin, _refitMax;

        /// <summary>
        /// How many full refits ran (every node's box recomputed), across every tree. Benchmarks
        /// and tests read it; nothing else does. A partial refit counts in
        /// <see cref="PartialRefitCount"/> instead.
        /// </summary>
        internal static int RefitCount;

        /// <summary>
        /// Rebind the vertex array and refit. Used by <see cref="EditableMeshData.GetBVH"/>
        /// so the BVH tracks <see cref="EditableMeshData.EffectivePositions"/> across
        /// composite-override toggles without rebuilding the tree topology. The new
        /// array must have the same length as the original.
        /// </summary>
        public void Refit(Vector3[] verts)
        {
            if (verts != null && verts.Length == _verts.Length)
                _verts = verts;
            Refit();
        }

        // ── The build ──
        //
        // MEASURED, 2.0.30 (the experience review of 2026-10-10): building the tree of one 80k-vertex
        // mesh took 1.63 s, and the Mesh Editor builds one at the first hover after Tab, after every
        // topology operation and after every Ctrl+Z or Ctrl+Y across one, so a Delete was felt as
        // two seconds where the Delete itself took 0.3. Most of the cost was the sort's comparer:
        // every comparison went through an interface and summed three corners again. The sorted
        // build below is the same build — the same split of the same triangles at every node, the
        // same order inside every leaf, the same boxes — with each triangle's centroid summed once
        // and sorted as plain keys (1.5 s down to 0.28 s on 80k). Tests/Editor/Common/BVHBuildTests.cs
        // keeps the old build and holds the two equal, node for node. The rest of the cost is
        // sorting at every level; the picking tree (ForPicking) selects the middle instead.

        /// <summary>The build's working arrays: each triangle's centroid on each axis, and the sort's keys.</summary>
        sealed class BuildScratch
        {
            public readonly float[][] Centroids = new float[3][];
            public readonly float[] Keys;

            public BuildScratch(Vector3[] vertices, int[] triangles, int triCount)
            {
                for (int a = 0; a < 3; a++) Centroids[a] = new float[triCount];
                Keys = new float[triCount];
                float[] cx = Centroids[0], cy = Centroids[1], cz = Centroids[2];
                for (int t = 0; t < triCount; t++)
                {
                    Vector3 p0 = vertices[triangles[3 * t]], p1 = vertices[triangles[3 * t + 1]], p2 = vertices[triangles[3 * t + 2]];
                    // The same sum in the same order as the comparer it replaces, so every key is
                    // the same float.
                    cx[t] = (p0.x + p1.x + p2.x) / 3f;
                    cy[t] = (p0.y + p1.y + p2.y) / 3f;
                    cz[t] = (p0.z + p1.z + p2.z) / 3f;
                }
            }
        }

        int BuildRecursive(int start, int count, BuildScratch scratch)
        {
            int nodeIdx = _nodeCount++;
            if (nodeIdx >= _nodes.Length)
                Array.Resize(ref _nodes, _nodes.Length * 2);

            Bounds bounds = ComputeBounds(start, count);
            _nodes[nodeIdx].Bounds = bounds;

            if (count <= MAX_LEAF_SIZE)
            {
                _nodes[nodeIdx].TriStart = start;
                _nodes[nodeIdx].TriCount = count;
                _nodes[nodeIdx].Left = -1;
                _nodes[nodeIdx].Right = -1;
                return nodeIdx;
            }

            // Split along longest axis
            Vector3 size = bounds.size;
            int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;

            SortByAxis(start, count, axis, scratch);

            int mid = count / 2;
            _nodes[nodeIdx].TriStart = -1;
            _nodes[nodeIdx].TriCount = 0;
            _nodes[nodeIdx].Left = BuildRecursive(start, mid, scratch);
            _nodes[nodeIdx].Right = BuildRecursive(start + mid, count - mid, scratch);

            return nodeIdx;
        }

        Bounds ComputeBounds(int start, int count)
        {
            // Vector3.Min and Vector3.Max, written out: the same comparisons, the same result.
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            Vector3[] verts = _verts;
            int[] tris = _tris;
            int end = start + count;
            for (int i = start; i < end; i++)
            {
                int ti = _triIndices[i] * 3;
                for (int v = 0; v < 3; v++)
                {
                    Vector3 p = verts[tris[ti + v]];
                    minX = minX < p.x ? minX : p.x;
                    minY = minY < p.y ? minY : p.y;
                    minZ = minZ < p.z ? minZ : p.z;
                    maxX = maxX > p.x ? maxX : p.x;
                    maxY = maxY > p.y ? maxY : p.y;
                    maxZ = maxZ > p.z ? maxZ : p.z;
                }
            }

            var b = new Bounds();
            b.SetMinMax(new Vector3(minX, minY, minZ), new Vector3(maxX, maxY, maxZ));
            return b;
        }

        /// <summary>Order the range by each triangle's centroid on <paramref name="axis"/>, as the old comparer did.</summary>
        void SortByAxis(int start, int count, int axis, BuildScratch scratch)
        {
            float[] centroid = scratch.Centroids[axis];
            float[] keys = scratch.Keys;
            int end = start + count;
            for (int i = start; i < end; i++) keys[i] = centroid[_triIndices[i]];
            Array.Sort(keys, _triIndices, start, count);
        }

        /// <summary>
        /// Find the closest point on the mesh surface to queryPoint (in local space).
        /// </summary>
        public BVHHit FindClosest(Vector3 queryPoint)
        {
            BVHHit best = default;
            best.Distance = float.MaxValue;
            FindClosestRecursive(0, queryPoint, ref best);
            return best;
        }

        void FindClosestRecursive(int nodeIdx, Vector3 query, ref BVHHit best)
        {
            if (nodeIdx < 0 || nodeIdx >= _nodeCount) return;

            ref BVHNode node = ref _nodes[nodeIdx];
            float distToBounds = node.Bounds.SqrDistance(query);
            if (distToBounds > best.Distance * best.Distance) return;

            if (node.Left < 0) // leaf
            {
                for (int i = node.TriStart; i < node.TriStart + node.TriCount; i++)
                {
                    int triIdx = _triIndices[i];
                    int ti = triIdx * 3;
                    Vector3 a = _verts[_tris[ti]];
                    Vector3 b = _verts[_tris[ti + 1]];
                    Vector3 c = _verts[_tris[ti + 2]];

                    Vector3 closest = ClosestPointOnTriangle(query, a, b, c, out Vector3 bary);
                    float dist = Vector3.Distance(query, closest);

                    if (dist < best.Distance)
                    {
                        best.Valid = true;
                        best.ClosestPoint = closest;
                        best.Distance = dist;
                        best.TriangleIndex = triIdx;
                        best.Barycentric = bary;

                        // Find nearest vertex of triangle
                        float d0 = (a - query).sqrMagnitude;
                        float d1 = (b - query).sqrMagnitude;
                        float d2 = (c - query).sqrMagnitude;
                        best.NearestVertexOriginal = d0 <= d1 && d0 <= d2 ? _tris[ti]
                            : d1 <= d2 ? _tris[ti + 1]
                            : _tris[ti + 2];
                    }
                }
                return;
            }

            // Traverse closer child first
            float dL = _nodes[node.Left].Bounds.SqrDistance(query);
            float dR = _nodes[node.Right].Bounds.SqrDistance(query);

            if (dL < dR)
            {
                FindClosestRecursive(node.Left, query, ref best);
                FindClosestRecursive(node.Right, query, ref best);
            }
            else
            {
                FindClosestRecursive(node.Right, query, ref best);
                FindClosestRecursive(node.Left, query, ref best);
            }
        }

        /// <summary>
        /// The closest point on a triangle <paramref name="acceptTriangle"/> accepts (null: every
        /// triangle), no farther than <paramref name="maxDistance"/>; Valid is false when there is
        /// none. The symmetry measure asks this for the nearest surface that faces the same way as
        /// a mirrored vertex (MeshEditor/Core/SymmetryMeasure.cs). Read-only: safe on several threads.
        /// </summary>
        internal BVHHit FindClosest(Vector3 queryPoint, float maxDistance, Func<int, bool> acceptTriangle) =>
            FindClosest(queryPoint, maxDistance, acceptTriangle, null);

        /// <summary>
        /// As above, skipping every branch <paramref name="nodeHolds"/> marks as holding no accepted triangle (null: none
        /// skipped; <see cref="NodesHolding"/> makes it). The same answer, faster: a search for one body part in a tree of the
        /// whole body no longer walks the other parts' branches (2026-11-18, Weight Transfer's Check Clipping).
        /// </summary>
        internal BVHHit FindClosest(Vector3 queryPoint, float maxDistance, Func<int, bool> acceptTriangle, bool[] nodeHolds)
        {
            BVHHit best = default;
            best.Distance = maxDistance;
            FindClosestAcceptedRecursive(0, queryPoint, acceptTriangle, nodeHolds, ref best);
            return best;
        }

        /// <summary>For each node of this tree, whether its branch holds a triangle <paramref name="triangleIn"/> marks.</summary>
        internal bool[] NodesHolding(bool[] triangleIn)
        {
            var holds = new bool[_nodeCount];
            bool Mark(int n)
            {
                if (n < 0 || n >= _nodeCount) return false;
                ref BVHNode node = ref _nodes[n];
                bool any = false;
                if (node.Left < 0)
                {
                    for (int i = node.TriStart; i < node.TriStart + node.TriCount && !any; i++)
                    {
                        int t = _triIndices[i];
                        any = t < triangleIn.Length && triangleIn[t];
                    }
                }
                else
                {
                    bool left = Mark(node.Left), right = Mark(node.Right);
                    any = left || right;
                }
                holds[n] = any;
                return any;
            }
            Mark(0);
            return holds;
        }

        void FindClosestAcceptedRecursive(int nodeIdx, Vector3 query, Func<int, bool> accept, bool[] holds, ref BVHHit best)
        {
            if (nodeIdx < 0 || nodeIdx >= _nodeCount) return;
            if (holds != null && !holds[nodeIdx]) return;

            ref BVHNode node = ref _nodes[nodeIdx];
            if (node.Bounds.SqrDistance(query) > best.Distance * best.Distance) return;

            if (node.Left < 0) // leaf
            {
                for (int i = node.TriStart; i < node.TriStart + node.TriCount; i++)
                {
                    int triIdx = _triIndices[i];
                    if (accept != null && !accept(triIdx)) continue;
                    int ti = triIdx * 3;
                    Vector3 a = _verts[_tris[ti]];
                    Vector3 b = _verts[_tris[ti + 1]];
                    Vector3 c = _verts[_tris[ti + 2]];

                    Vector3 closest = ClosestPointOnTriangle(query, a, b, c, out Vector3 bary);
                    float dist = Vector3.Distance(query, closest);
                    if (dist > best.Distance || (best.Valid && dist == best.Distance)) continue;

                    best.Valid = true;
                    best.ClosestPoint = closest;
                    best.Distance = dist;
                    best.TriangleIndex = triIdx;
                    best.Barycentric = bary;
                    float d0 = (a - query).sqrMagnitude;
                    float d1 = (b - query).sqrMagnitude;
                    float d2 = (c - query).sqrMagnitude;
                    best.NearestVertexOriginal = d0 <= d1 && d0 <= d2 ? _tris[ti]
                        : d1 <= d2 ? _tris[ti + 1]
                        : _tris[ti + 2];
                }
                return;
            }

            float dL = _nodes[node.Left].Bounds.SqrDistance(query);
            float dR = _nodes[node.Right].Bounds.SqrDistance(query);
            if (dL < dR)
            {
                FindClosestAcceptedRecursive(node.Left, query, accept, holds, ref best);
                FindClosestAcceptedRecursive(node.Right, query, accept, holds, ref best);
            }
            else
            {
                FindClosestAcceptedRecursive(node.Right, query, accept, holds, ref best);
                FindClosestAcceptedRecursive(node.Left, query, accept, holds, ref best);
            }
        }

        /// <summary>
        /// The k closest surface points to <paramref name="queryPoint"/>, nearest first,
        /// limited to hits within <paramref name="maxDist"/>. Used by the transfers to look at
        /// several candidate triangles instead of only the nearest one.
        /// </summary>
        public List<BVHHit> FindKClosest(Vector3 queryPoint, int k, float maxDist)
        {
            var heap = new BVHHit[k];
            int heapSize = 0;
            float worstDistSq = maxDist * maxDist;
            FindKClosestRecursive(0, queryPoint, heap, ref heapSize, k, ref worstDistSq);

            var results = new List<BVHHit>(heapSize);
            for (int i = 0; i < heapSize; i++)
                results.Add(heap[i]);
            results.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            return results;
        }

        void FindKClosestRecursive(int nodeIdx, Vector3 query, BVHHit[] heap, ref int heapSize, int k, ref float worstDistSq)
        {
            if (nodeIdx < 0 || nodeIdx >= _nodeCount) return;

            ref BVHNode node = ref _nodes[nodeIdx];
            if (node.Bounds.SqrDistance(query) > worstDistSq)
                return;

            if (node.Left < 0) // leaf
            {
                for (int i = node.TriStart; i < node.TriStart + node.TriCount; i++)
                {
                    int triIdx = _triIndices[i];
                    int ti = triIdx * 3;
                    Vector3 a = _verts[_tris[ti]];
                    Vector3 b = _verts[_tris[ti + 1]];
                    Vector3 c = _verts[_tris[ti + 2]];

                    Vector3 closest = ClosestPointOnTriangle(query, a, b, c, out Vector3 bary);
                    float dist = Vector3.Distance(query, closest);
                    float distSq = dist * dist;

                    if (distSq < worstDistSq || heapSize < k)
                    {
                        var hit = new BVHHit
                        {
                            Valid = true,
                            ClosestPoint = closest,
                            Distance = dist,
                            TriangleIndex = triIdx,
                            Barycentric = bary
                        };

                        if (heapSize < k)
                        {
                            heap[heapSize++] = hit;
                            if (heapSize == k)
                            {
                                // Full: turn the array into a max-heap keyed on distance.
                                for (int h = heapSize / 2 - 1; h >= 0; h--)
                                    SiftDown(heap, heapSize, h);
                                worstDistSq = heap[0].Distance * heap[0].Distance;
                            }
                        }
                        else
                        {
                            // Replace the worst hit (root of the max-heap).
                            heap[0] = hit;
                            SiftDown(heap, heapSize, 0);
                            worstDistSq = heap[0].Distance * heap[0].Distance;
                        }
                    }
                }
                return;
            }

            float dL = _nodes[node.Left].Bounds.SqrDistance(query);
            float dR = _nodes[node.Right].Bounds.SqrDistance(query);
            if (dL < dR)
            {
                FindKClosestRecursive(node.Left, query, heap, ref heapSize, k, ref worstDistSq);
                FindKClosestRecursive(node.Right, query, heap, ref heapSize, k, ref worstDistSq);
            }
            else
            {
                FindKClosestRecursive(node.Right, query, heap, ref heapSize, k, ref worstDistSq);
                FindKClosestRecursive(node.Left, query, heap, ref heapSize, k, ref worstDistSq);
            }
        }

        static void SiftDown(BVHHit[] heap, int size, int i)
        {
            while (true)
            {
                int left = 2 * i + 1;
                int right = left + 1;
                int largest = i;
                if (left < size && heap[left].Distance > heap[largest].Distance) largest = left;
                if (right < size && heap[right].Distance > heap[largest].Distance) largest = right;
                if (largest == i) return;
                (heap[i], heap[largest]) = (heap[largest], heap[i]);
                i = largest;
            }
        }

        /// <summary>
        /// Ray-triangle intersection test against the BVH. Returns closest hit.
        /// </summary>
        public BVHHit Raycast(Ray localRay) => Raycast(localRay, null);

        /// <summary>
        /// The closest hit on a triangle <paramref name="skipTriangle"/> does not skip (null: none
        /// skipped). The Mesh Editor skips hidden faces, so they neither catch a click nor hide
        /// what lies behind them.
        /// </summary>
        public BVHHit Raycast(Ray localRay, System.Func<int, bool> skipTriangle)
        {
            BVHHit best = default;
            best.Distance = float.MaxValue;
            RaycastRecursive(0, localRay, ref best, skipTriangle);
            return best;
        }

        void RaycastRecursive(int nodeIdx, Ray ray, ref BVHHit best, System.Func<int, bool> skipTriangle)
        {
            if (nodeIdx < 0 || nodeIdx >= _nodeCount) return;

            ref BVHNode node = ref _nodes[nodeIdx];
            if (!node.Bounds.IntersectRay(ray)) return;

            if (node.Left < 0) // leaf
            {
                for (int i = node.TriStart; i < node.TriStart + node.TriCount; i++)
                {
                    int triIdx = _triIndices[i];
                    if (skipTriangle != null && skipTriangle(triIdx)) continue;
                    int ti = triIdx * 3;
                    Vector3 a = _verts[_tris[ti]];
                    Vector3 b = _verts[_tris[ti + 1]];
                    Vector3 c = _verts[_tris[ti + 2]];

                    if (RayTriangleIntersect(ray, a, b, c, out float t, out Vector3 bary) && t > 0 && t < best.Distance)
                    {
                        best.Valid = true;
                        best.Distance = t;
                        best.ClosestPoint = ray.GetPoint(t);
                        best.TriangleIndex = triIdx;
                        best.Barycentric = bary;

                        float d0 = (a - best.ClosestPoint).sqrMagnitude;
                        float d1 = (b - best.ClosestPoint).sqrMagnitude;
                        float d2 = (c - best.ClosestPoint).sqrMagnitude;
                        best.NearestVertexOriginal = d0 <= d1 && d0 <= d2 ? _tris[ti]
                            : d1 <= d2 ? _tris[ti + 1]
                            : _tris[ti + 2];
                    }
                }
                return;
            }

            RaycastRecursive(node.Left, ray, ref best, skipTriangle);
            RaycastRecursive(node.Right, ray, ref best, skipTriangle);
        }

        /// <summary>
        /// Count ray intersections for inside/outside test (parity).
        /// </summary>
        public int CountRayIntersections(Ray localRay)
        {
            int count = 0;
            CountIntersectionsRecursive(0, localRay, ref count);
            return count;
        }

        void CountIntersectionsRecursive(int nodeIdx, Ray ray, ref int count)
        {
            if (nodeIdx < 0 || nodeIdx >= _nodeCount) return;

            ref BVHNode node = ref _nodes[nodeIdx];
            if (!node.Bounds.IntersectRay(ray)) return;

            if (node.Left < 0)
            {
                for (int i = node.TriStart; i < node.TriStart + node.TriCount; i++)
                {
                    int triIdx = _triIndices[i];
                    int ti = triIdx * 3;
                    if (RayTriangleIntersect(ray, _verts[_tris[ti]], _verts[_tris[ti + 1]], _verts[_tris[ti + 2]], out float t, out _) && t > 0)
                        count++;
                }
                return;
            }

            CountIntersectionsRecursive(node.Left, ray, ref count);
            CountIntersectionsRecursive(node.Right, ray, ref count);
        }

        // Möller–Trumbore ray-triangle intersection
        static bool RayTriangleIntersect(Ray ray, Vector3 v0, Vector3 v1, Vector3 v2, out float t, out Vector3 bary)
        {
            t = 0;
            bary = Vector3.zero;

            Vector3 e1 = v1 - v0;
            Vector3 e2 = v2 - v0;
            Vector3 h = Vector3.Cross(ray.direction, e2);
            float a = Vector3.Dot(e1, h);

            if (a > -1e-7f && a < 1e-7f) return false;

            float f = 1f / a;
            Vector3 s = ray.origin - v0;
            float u = f * Vector3.Dot(s, h);
            if (u < 0f || u > 1f) return false;

            Vector3 q = Vector3.Cross(s, e1);
            float v = f * Vector3.Dot(ray.direction, q);
            if (v < 0f || u + v > 1f) return false;

            t = f * Vector3.Dot(e2, q);
            bary = new Vector3(1f - u - v, u, v);
            return true;
        }

        // Ericson's closest point on triangle
        static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out Vector3 bary)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) { bary = new Vector3(1, 0, 0); return a; }

            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) { bary = new Vector3(0, 1, 0); return b; }

            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0)
            {
                float v0 = d1 / (d1 - d3);
                bary = new Vector3(1 - v0, v0, 0);
                return a + v0 * ab;
            }

            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) { bary = new Vector3(0, 0, 1); return c; }

            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0)
            {
                float w0 = d2 / (d2 - d6);
                bary = new Vector3(1 - w0, 0, w0);
                return a + w0 * ac;
            }

            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0)
            {
                float w0 = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                bary = new Vector3(0, 1 - w0, w0);
                return b + w0 * (c - b);
            }

            float denom = 1f / (va + vb + vc);
            float vf = vb * denom;
            float wf = vc * denom;
            bary = new Vector3(1f - vf - wf, vf, wf);
            return a + ab * vf + ac * wf;
        }
    }
}
