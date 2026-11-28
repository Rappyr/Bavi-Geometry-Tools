using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// The tree as plain arrays, for a copy on the graphics card (2026-11-19, <see cref="ClippingGpu"/>): its nodes in this
    /// tree's order (a node's children after it), each leaf's triangles, and each node's box after a refit.
    /// </summary>
    public partial class BVHTree
    {
        internal int NodeCount => _nodeCount;

        /// <summary>The order of the triangles the leaves point into (a leaf holds <c>LeafTriangles[start .. start + count]</c>).</summary>
        internal int[] LeafTriangles => _triIndices;

        /// <summary>Node <paramref name="n"/>: its children (−1 for a leaf) and, for a leaf, its range in <see cref="LeafTriangles"/>.</summary>
        internal void NodeAt(int n, out int left, out int right, out int triStart, out int triCount)
        {
            left = _nodes[n].Left;
            right = _nodes[n].Right;
            triStart = _nodes[n].TriStart;
            triCount = _nodes[n].TriCount;
        }

        /// <summary>Node <paramref name="n"/>'s box now (after <see cref="Refit()"/>).</summary>
        internal void BoxAt(int n, out Vector3 min, out Vector3 max)
        {
            Bounds b = _nodes[n].Bounds;
            min = b.min;
            max = b.max;
        }
    }
}
