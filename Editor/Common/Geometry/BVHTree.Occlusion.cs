using System;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// RAYS FOR WHAT IS SEEN (2.1.0, Weight Transfer's Source Showing Through, <see cref="ShowThroughCheck"/>). Many short
    /// rays from many threads: a stack walk with its own box test (no call into Unity), and two rules for where a hit
    /// counts, so a ray that starts just under one surface does not stop on it.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | A triangle numbered under <c>firstOther</c> counts from <c>ownFrom</c> on | The ray starts a little under the source's own surface; the source counts only past it |
    /// | Every other triangle counts from 0 | A mesh lying up to the start's depth under the source's surface still covers it |
    /// </summary>
    public partial class BVHTree
    {
        const int RayStack = 128;

        /// <summary>
        /// The nearest triangle the ray hits by the rules above, or −1 (it escapes). With <paramref name="anyHit"/> the
        /// first hit found is returned, not the nearest (enough to know it is blocked).
        /// </summary>
        internal int FirstHit(Vector3 origin, Vector3 direction, int firstOther, float ownFrom, bool anyHit)
        {
            if (_nodeCount == 0) return -1;
            var ray = new Ray(origin, direction);
            Vector3 d = ray.direction;
            var inv = new Vector3(1f / NonZero(d.x), 1f / NonZero(d.y), 1f / NonZero(d.z));
            float best = float.MaxValue;
            int hit = -1;
            Span<int> stack = stackalloc int[RayStack];
            int top = 0;
            stack[top++] = 0;
            while (top > 0)
            {
                int nodeIdx = stack[--top];
                ref BVHNode node = ref _nodes[nodeIdx];
                if (!HitsBox(node.Bounds, origin, inv, best)) continue;
                if (node.Left < 0)
                {
                    for (int i = node.TriStart; i < node.TriStart + node.TriCount; i++)
                    {
                        int tri = _triIndices[i];
                        int ti = tri * 3;
                        if (!RayTriangleIntersect(ray, _verts[_tris[ti]], _verts[_tris[ti + 1]], _verts[_tris[ti + 2]], out float t, out _)) continue;
                        float from = tri < firstOther ? ownFrom : 0f;
                        if (t <= from || t >= best) continue;
                        best = t;
                        hit = tri;
                        if (anyHit) return hit;
                    }
                    continue;
                }
                // A tree deeper than the stack (never met: the build halves every range) is walked no further there.
                if (node.Right >= 0 && top < RayStack) stack[top++] = node.Right;
                if (node.Left >= 0 && top < RayStack) stack[top++] = node.Left;
            }
            return hit;
        }

        static float NonZero(float x) => Mathf.Abs(x) < 1e-12f ? (x < 0f ? -1e-12f : 1e-12f) : x;

        /// <summary>The slab test: the ray meets the box before <paramref name="before"/>.</summary>
        static bool HitsBox(Bounds box, Vector3 o, Vector3 inv, float before)
        {
            Vector3 min = box.min, max = box.max;
            float t1 = (min.x - o.x) * inv.x, t2 = (max.x - o.x) * inv.x;
            float near = Math.Min(t1, t2), far = Math.Max(t1, t2);
            t1 = (min.y - o.y) * inv.y; t2 = (max.y - o.y) * inv.y;
            near = Math.Max(near, Math.Min(t1, t2)); far = Math.Min(far, Math.Max(t1, t2));
            t1 = (min.z - o.z) * inv.z; t2 = (max.z - o.z) * inv.z;
            near = Math.Max(near, Math.Min(t1, t2)); far = Math.Min(far, Math.Max(t1, t2));
            return far >= Math.Max(near, 0f) && near < before;
        }
    }
}
