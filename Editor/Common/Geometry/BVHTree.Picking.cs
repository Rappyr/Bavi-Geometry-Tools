using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE PICKING TREE'S BUILD (<see cref="ForPicking"/>; the experience review of 2026-10-10).
    ///
    /// | What | How | Why |
    /// |---|---|---|
    /// | The split | The sorted build's rule: the longest axis of the node's box, half the triangles each side by centroid | The same tree quality, and the same node count for every range |
    /// | Finding the half | Hoare's selection of the middle, not a sort of the range | A sort at every level costs n log² n; a selection costs n log n |
    /// | The data | One record per triangle (its centroid and its box) moved with it | Each level reads its range in order, not the vertices through the triangles |
    /// | Threads | The records are made in chunks at once; then level by level every range of 4,096 triangles or more is split at once; then every smaller range is built whole, each on one thread | Every node's number follows from its range's size, so each range writes its own nodes and its own records: the tree is the same whichever thread finishes first |
    ///
    /// Measured on the development PC (BVHBuildTests.TheBuild_Time, release code, 16 cores):
    ///
    /// | Mesh | The old sorted build | The sorted build now (the same tree) | The picking build |
    /// |---|---|---|---|
    /// | 80k vertices, 160k triangles | 1,525 ms | 273 ms | 22 ms |
    /// | 400k vertices, 800k triangles (five such meshes in one session) | 9,221 ms | 1,673 ms | 65 ms |
    ///
    /// On one thread the picking build takes 66 and 308 ms: the target machine, with fewer cores,
    /// lands between the two.
    /// </summary>
    public partial class BVHTree
    {
        /// <summary>
        /// A range of fewer triangles than this is built whole by one thread; larger ranges are split
        /// level by level, every range of a level at once.
        /// </summary>
        const int SubtreeBelow = 4096;

        /// <summary>One triangle as the picking build moves it: its centroid, its box and its index.</summary>
        struct TriangleRecord
        {
            public float Cx, Cy, Cz;
            public float MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
            public int Index;
        }

        /// <summary>A range of records and the number of the node that holds it.</summary>
        struct NodeRange
        {
            public int Start, Count, Node;
            public NodeRange(int start, int count, int node) { Start = start; Count = count; Node = node; }
        }

        const int RecordChunk = 8192;

        void BuildForPicking(int triCount)
        {
            var records = new TriangleRecord[triCount];
            Vector3[] verts = _verts;
            int[] tris = _tris;
            Parallel.For(0, (triCount + RecordChunk - 1) / RecordChunk, chunk =>
            {
                int end = Math.Min(triCount, (chunk + 1) * RecordChunk);
                for (int t = chunk * RecordChunk; t < end; t++)
                {
                    Vector3 p0 = verts[tris[3 * t]], p1 = verts[tris[3 * t + 1]], p2 = verts[tris[3 * t + 2]];
                    ref TriangleRecord r = ref records[t];
                    r.Index = t;
                    r.Cx = (p0.x + p1.x + p2.x) / 3f;
                    r.Cy = (p0.y + p1.y + p2.y) / 3f;
                    r.Cz = (p0.z + p1.z + p2.z) / 3f;
                    r.MinX = Math.Min(p0.x, Math.Min(p1.x, p2.x));
                    r.MinY = Math.Min(p0.y, Math.Min(p1.y, p2.y));
                    r.MinZ = Math.Min(p0.z, Math.Min(p1.z, p2.z));
                    r.MaxX = Math.Max(p0.x, Math.Max(p1.x, p2.x));
                    r.MaxY = Math.Max(p0.y, Math.Max(p1.y, p2.y));
                    r.MaxZ = Math.Max(p0.z, Math.Max(p1.z, p2.z));
                }
            });

            var sizes = new Dictionary<int, int>();
            _nodeCount = NodesFor(triCount, sizes);
            _nodes = new BVHNode[Math.Max(_nodeCount, 16)];

            // Level by level: every range of a level is split at once (each writes its own node and
            // its own records), until the ranges are small enough to build whole, each on one thread.
            var level = new List<NodeRange> { new NodeRange(0, triCount, 0) };
            var whole = new List<NodeRange>();
            while (level.Count > 0)
            {
                var split = new List<NodeRange>();
                foreach (NodeRange range in level)
                    (range.Count < SubtreeBelow ? whole : split).Add(range);
                if (split.Count == 0) break;
                var children = new NodeRange[split.Count * 2];
                Parallel.For(0, split.Count, k =>
                {
                    NodeRange range = split[k];
                    int mid = SplitNode(records, range.Start, range.Count, range.Node);
                    int left = range.Node + 1;
                    int right = left + (mid <= MAX_LEAF_SIZE ? 1 : sizes[mid]);
                    _nodes[range.Node].Left = left;
                    _nodes[range.Node].Right = right;
                    children[2 * k] = new NodeRange(range.Start, mid, left);
                    children[2 * k + 1] = new NodeRange(range.Start + mid, range.Count - mid, right);
                });
                level = new List<NodeRange>(children);
            }
            Parallel.For(0, whole.Count, k => BuildSubtree(records, whole[k].Start, whole[k].Count, whole[k].Node, sizes));

            for (int i = 0; i < triCount; i++) _triIndices[i] = records[i].Index;
        }

        /// <summary>How many nodes the build makes for a range of <paramref name="count"/> triangles (remembered per count).</summary>
        static int NodesFor(int count, Dictionary<int, int> memo)
        {
            if (count <= MAX_LEAF_SIZE) return 1;
            if (memo.TryGetValue(count, out int nodes)) return nodes;
            int mid = count / 2;
            nodes = 1 + NodesFor(mid, memo) + NodesFor(count - mid, memo);
            memo[count] = nodes;
            return nodes;
        }

        /// <summary>
        /// Write node <paramref name="nodeIdx"/> for the range: its box, and either its leaf or its
        /// split (the longest axis, the smallest half by centroid first, by <see cref="SelectByAxis"/>).
        /// Returns the left half's triangle count, 0 for a leaf.
        /// </summary>
        int SplitNode(TriangleRecord[] records, int start, int count, int nodeIdx)
        {
            Bounds bounds = RecordBounds(records, start, count);
            _nodes[nodeIdx].Bounds = bounds;
            if (count <= MAX_LEAF_SIZE)
            {
                _nodes[nodeIdx].TriStart = start;
                _nodes[nodeIdx].TriCount = count;
                _nodes[nodeIdx].Left = -1;
                _nodes[nodeIdx].Right = -1;
                return 0;
            }
            Vector3 size = bounds.size;
            int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            int mid = count / 2;
            SelectByAxis(records, start, count, mid, axis);
            _nodes[nodeIdx].TriStart = -1;
            _nodes[nodeIdx].TriCount = 0;
            return mid;
        }

        /// <summary>
        /// A range's whole subtree, on the calling thread, numbered as the sorted build numbers its
        /// nodes (a node, its left half, its right half). <paramref name="sizes"/> is only read.
        /// </summary>
        int BuildSubtree(TriangleRecord[] records, int start, int count, int nodeIdx, Dictionary<int, int> sizes)
        {
            int mid = SplitNode(records, start, count, nodeIdx);
            if (mid == 0) return nodeIdx;
            int left = nodeIdx + 1;
            int right = left + (mid <= MAX_LEAF_SIZE ? 1 : sizes[mid]);
            _nodes[nodeIdx].Left = BuildSubtree(records, start, mid, left, sizes);
            _nodes[nodeIdx].Right = BuildSubtree(records, start + mid, count - mid, right, sizes);
            return nodeIdx;
        }

        static Bounds RecordBounds(TriangleRecord[] records, int start, int count)
        {
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            int end = start + count;
            for (int i = start; i < end; i++)
            {
                ref TriangleRecord r = ref records[i];
                if (r.MinX < minX) minX = r.MinX;
                if (r.MinY < minY) minY = r.MinY;
                if (r.MinZ < minZ) minZ = r.MinZ;
                if (r.MaxX > maxX) maxX = r.MaxX;
                if (r.MaxY > maxY) maxY = r.MaxY;
                if (r.MaxZ > maxZ) maxZ = r.MaxZ;
            }
            var b = new Bounds();
            b.SetMinMax(new Vector3(minX, minY, minZ), new Vector3(maxX, maxY, maxZ));
            return b;
        }

        static float Key(in TriangleRecord r, int axis) => axis == 0 ? r.Cx : axis == 1 ? r.Cy : r.Cz;

        /// <summary>
        /// Put the <paramref name="mid"/> records of the range with the smallest centroid on
        /// <paramref name="axis"/> first, in no particular order, and the rest after: the split a
        /// sort gives, without sorting (Hoare's selection, the middle of three as the pivot).
        /// </summary>
        static void SelectByAxis(TriangleRecord[] r, int start, int count, int mid, int axis)
        {
            int lo = start, hi = start + count - 1, target = start + mid;
            while (lo < hi)
            {
                int m = lo + ((hi - lo) >> 1);
                if (Key(r[m], axis) < Key(r[lo], axis)) Swap(r, m, lo);
                if (Key(r[hi], axis) < Key(r[lo], axis)) Swap(r, hi, lo);
                if (Key(r[hi], axis) < Key(r[m], axis)) Swap(r, hi, m);
                float pivot = Key(r[m], axis);
                int i = lo, j = hi;
                while (i <= j)
                {
                    while (Key(r[i], axis) < pivot) i++;
                    while (Key(r[j], axis) > pivot) j--;
                    if (i <= j) { Swap(r, i, j); i++; j--; }
                }
                // [lo, j] holds keys up to the pivot, [i, hi] keys from it, and between them the pivot's own.
                if (target <= j) hi = j;
                else if (target >= i) lo = i;
                else return;
            }
        }

        static void Swap(TriangleRecord[] r, int i, int j)
        {
            TriangleRecord t = r[i];
            r[i] = r[j];
            r[j] = t;
        }
    }
}
