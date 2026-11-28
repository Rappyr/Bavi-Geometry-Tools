using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE PARTIAL REFIT (Docs/34, stage S3; the Mesh Editor's switch SpeedPaths.PartialRefit).
    ///
    /// A drag moves a few hundred vertices, and the hover after it refitted every box of the
    /// picking tree: 9.9 ms on an 80k mesh, every frame. This refit finds the vertices that moved
    /// since the boxes were last fitted and recomputes only the leaves that hold their triangles
    /// and those leaves' ancestors.
    ///
    /// WHY THE BOXES ARE THE FULL REFIT'S, BIT FOR BIT.
    ///
    /// | Step | Argument |
    /// |---|---|
    /// | What moved | Every vertex is compared with a copy of the positions the boxes were fitted to, by its bits (<see cref="VectorBits"/>); nothing depends on a caller marking what it wrote |
    /// | A node not recomputed | None of its triangles has a vertex that moved, so its box is a function of the same inputs as at the last fit, and that fit wrote it |
    /// | A node recomputed | <see cref="FitNode"/> is the full refit's loop body, the same comparisons in the same order, over the current positions |
    /// | A parent | Recomputed after its children (nodes are numbered before their children, and this pass runs in descending order, as the full refit does), from their kept min and max |
    /// | The first time, and after a full refit that kept no copy, a build or a new vertex array of another length | A full refit, then the copy is taken |
    ///
    /// Min and max are exact operations, so no rounding can make a partial box differ from a full
    /// one. Tests/Editor/Common/BVHPartialRefitTests.cs holds the two equal node for node.
    ///
    /// COST. O(vertices) to compare (a sequential pass, about a tenth of a millisecond at 80k),
    /// plus the leaves and ancestors over what moved. Memory, built at the first partial refit and
    /// kept with the tree: the copy (12 bytes a vertex), each vertex's triangles (4 bytes per
    /// triangle corner), each triangle's leaf and each node's parent.
    /// </summary>
    public partial class BVHTree
    {
        Vector3[] _fitted;            // every vertex as the boxes were last fitted to
        bool _fittedValid;            // _fitted, _refitMin and _refitMax describe the boxes now
        int[] _vertexTriangleStart;   // vertex v's triangles: _vertexTriangles[start[v] .. start[v + 1])
        int[] _vertexTriangles;
        int[] _leafOfTriangle;
        int[] _parent;
        bool[] _stale;

        /// <summary>How many partial refits ran, across every tree (tests and benchmarks).</summary>
        internal static int PartialRefitCount;

        /// <summary>How many node boxes the partial refits recomputed, across every tree.</summary>
        internal static int PartialRefitNodes;

        /// <summary>
        /// Rebind the vertex array (same length only, as <see cref="Refit(Vector3[])"/>) and refit
        /// the boxes over the vertices that moved since the last fit. Same boxes as
        /// <see cref="Refit(Vector3[])"/>, bit for bit (the class summary).
        /// </summary>
        internal void RefitMoved(Vector3[] verts)
        {
            if (verts != null && verts.Length == _verts.Length)
                _verts = verts;
            if (!_fittedValid || _fitted == null || _fitted.Length != _verts.Length)
            {
                Refit();
                if (_nodeCount == 0) return;
                if (_fitted == null || _fitted.Length != _verts.Length) _fitted = new Vector3[_verts.Length];
                System.Array.Copy(_verts, _fitted, _verts.Length);
                _fittedValid = true;
                return;
            }

            PartialRefitCount++;
            if (_parent == null) BuildPartialMaps();
            Vector3[] now = _verts, fitted = _fitted;
            int[] start = _vertexTriangleStart, triangles = _vertexTriangles, leafOf = _leafOfTriangle;
            bool[] stale = _stale;
            bool any = false;
            for (int v = 0; v < now.Length; v++)
            {
                Vector3 p = now[v];
                if (!VectorBits.Differ(p, fitted[v])) continue;
                fitted[v] = p;
                for (int k = start[v]; k < start[v + 1]; k++)
                    stale[leafOf[triangles[k]]] = true;
                any = true;
            }
            if (!any) return;

            // Children are numbered after their parent, so one descending pass recomputes every
            // stale leaf before the parents it marks, and each parent from final children.
            int[] parent = _parent;
            int recomputed = 0;
            for (int n = _nodeCount - 1; n >= 0; n--)
            {
                if (!stale[n]) continue;
                stale[n] = false;
                FitNode(n);
                recomputed++;
                int p = parent[n];
                if (p >= 0) stale[p] = true;
            }
            PartialRefitNodes += recomputed;
        }

        /// <summary>
        /// One node's box from the current positions (a leaf) or from its children's kept min and
        /// max (an inner node): the body of <see cref="Refit()"/>'s loop, unchanged.
        /// </summary>
        void FitNode(int n)
        {
            ref BVHNode node = ref _nodes[n];
            float minX, minY, minZ, maxX, maxY, maxZ;
            if (node.Left < 0)
            {
                Vector3[] verts = _verts;
                int[] tris = _tris;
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

        /// <summary>Each vertex's triangles, each triangle's leaf, each node's parent: once per tree (its shape never changes).</summary>
        void BuildPartialMaps()
        {
            int vertexCount = _verts.Length;
            int triCount = _tris.Length / 3;
            var start = new int[vertexCount + 1];
            for (int i = 0; i < triCount * 3; i++) start[_tris[i] + 1]++;
            for (int v = 0; v < vertexCount; v++) start[v + 1] += start[v];
            var triangles = new int[triCount * 3];
            var fill = (int[])start.Clone();
            for (int t = 0; t < triCount; t++)
                for (int c = 0; c < 3; c++)
                    triangles[fill[_tris[3 * t + c]]++] = t;   // a corner used twice lists its triangle twice: harmless

            var leafOf = new int[triCount];
            var parent = new int[_nodeCount];
            parent[0] = -1;
            for (int n = 0; n < _nodeCount; n++)
            {
                BVHNode node = _nodes[n];
                if (node.Left < 0)
                {
                    int end = node.TriStart + node.TriCount;
                    for (int i = node.TriStart; i < end; i++) leafOf[_triIndices[i]] = n;
                }
                else
                {
                    parent[node.Left] = n;
                    parent[node.Right] = n;
                }
            }
            _vertexTriangleStart = start;
            _vertexTriangles = triangles;
            _leafOfTriangle = leafOf;
            _stale = new bool[_nodeCount];
            _parent = parent;
        }
    }
}
