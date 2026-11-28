using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Minimal 3-D KD-tree over a subset of a positions array. Built once
    /// per structural change and queried once per non-selected vertex to
    /// produce an O(N log S) full-mesh nearest-source distance cache.
    /// Median-of-three-pivot quickselect for balanced splits; axis-aligned
    /// pruning during backtracking.
    /// </summary>
    internal sealed class KDTree
    {
        struct Node
        {
            public int PointIdx;    // Index into _positions
            public int Left, Right; // Node indices, -1 = none
            public byte Axis;       // 0=x, 1=y, 2=z
        }

        Node[] _nodes = System.Array.Empty<Node>();
        int _count;
        int _root = -1;
        Vector3[] _positions;
        int[] _buildScratch = System.Array.Empty<int>();

        /// <summary>How many array elements the tree holds, the borrowed positions included (FootprintMeasure.HeldLength).</summary>
        internal int HeldLength => _nodes.Length + _buildScratch.Length + (_positions?.Length ?? 0);

        /// <summary>Empty, and the arrays go, with the reference to the positions it was built on (FootprintMeasure.DropPools).</summary>
        internal void Drop()
        {
            _nodes = System.Array.Empty<Node>();
            _count = 0;
            _root = -1;
            _positions = null;
            _buildScratch = System.Array.Empty<int>();
        }

        public void Build(Vector3[] positions, ICollection<int> indices)
        {
            _positions = positions;
            int n = indices.Count;
            if (_nodes.Length < n) _nodes = new Node[n];
            if (_buildScratch.Length < n) _buildScratch = new int[n];
            _count = 0;
            _root = -1;
            if (n == 0) return;

            int i = 0;
            foreach (int idx in indices) _buildScratch[i++] = idx;
            _root = BuildRec(0, n, 0);
        }

        int BuildRec(int lo, int hi, int depth)
        {
            if (lo >= hi) return -1;
            int axis = depth % 3;
            int mid = lo + ((hi - lo) >> 1);
            NthElement(lo, hi, mid, axis);

            int nodeIdx = _count++;
            _nodes[nodeIdx].PointIdx = _buildScratch[mid];
            _nodes[nodeIdx].Axis = (byte)axis;
            _nodes[nodeIdx].Left = BuildRec(lo, mid, depth + 1);
            _nodes[nodeIdx].Right = BuildRec(mid + 1, hi, depth + 1);
            return nodeIdx;
        }

        // Partial-sort so element at position k holds the axis-median.
        // Uses median-of-three pivot + Lomuto partition in-place on _buildScratch.
        void NthElement(int lo, int hi, int k, int axis)
        {
            while (hi - lo > 1)
            {
                int mid = lo + ((hi - lo) >> 1);
                int pivotIdx = MedianOfThree(lo, mid, hi - 1, axis);
                Swap(pivotIdx, hi - 1);
                float pivotVal = Coord(_buildScratch[hi - 1], axis);

                int store = lo;
                for (int i = lo; i < hi - 1; i++)
                {
                    if (Coord(_buildScratch[i], axis) < pivotVal)
                    {
                        Swap(i, store);
                        store++;
                    }
                }
                Swap(store, hi - 1);

                if (store == k) return;
                if (k < store) hi = store;
                else lo = store + 1;
            }
        }

        int MedianOfThree(int a, int b, int c, int axis)
        {
            float va = Coord(_buildScratch[a], axis);
            float vb = Coord(_buildScratch[b], axis);
            float vc = Coord(_buildScratch[c], axis);
            if (va < vb)
            {
                if (vb < vc) return b;
                return va < vc ? c : a;
            }
            else
            {
                if (va < vc) return a;
                return vb < vc ? c : b;
            }
        }

        void Swap(int i, int j)
        {
            int tmp = _buildScratch[i];
            _buildScratch[i] = _buildScratch[j];
            _buildScratch[j] = tmp;
        }

        float Coord(int pointIdx, int axis)
        {
            Vector3 p = _positions[pointIdx];
            return axis == 0 ? p.x : (axis == 1 ? p.y : p.z);
        }

        public int FindNearest(Vector3 q, out float bestDistSq)
        {
            bestDistSq = float.PositiveInfinity;
            int best = -1;
            if (_root >= 0) FindRec(_root, q, ref best, ref bestDistSq);
            return best;
        }

        /// <summary>
        /// The nearest point no farther than sqrt(<paramref name="maxDistSq"/>), or -1. The bound
        /// prunes the search from the start, so a query far from every point costs a few nodes.
        /// </summary>
        public int FindNearest(Vector3 q, float maxDistSq, out float bestDistSq)
        {
            bestDistSq = maxDistSq;
            int best = -1;
            if (_root >= 0) FindRec(_root, q, ref best, ref bestDistSq);
            if (best < 0) bestDistSq = float.PositiveInfinity;
            return best;
        }

        void FindRec(int nodeIdx, Vector3 q, ref int best, ref float bestSq)
        {
            while (nodeIdx >= 0)
            {
                ref Node n = ref _nodes[nodeIdx];
                Vector3 p = _positions[n.PointIdx];
                float dx = p.x - q.x, dy = p.y - q.y, dz = p.z - q.z;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (d2 < bestSq) { bestSq = d2; best = n.PointIdx; }

                float diff = n.Axis == 0 ? (q.x - p.x) : (n.Axis == 1 ? (q.y - p.y) : (q.z - p.z));
                int near, far;
                if (diff < 0f) { near = n.Left; far = n.Right; }
                else { near = n.Right; far = n.Left; }

                // Recurse into near child; tail-loop into far only if it could beat bestSq.
                if (near >= 0) FindRec(near, q, ref best, ref bestSq);
                if (far >= 0 && diff * diff < bestSq)
                {
                    nodeIdx = far;
                    continue;
                }
                break;
            }
        }
    }
}
