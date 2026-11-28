using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// Finds the source triangles whose UV area contains a UV. Used for target vertices that have
    /// no source vertex at their UV but lie inside a source UV triangle (an added edge or face
    /// point, a slightly moved UV).
    /// </summary>
    public sealed class UvTriangleIndex
    {
        readonly Vector2[] _uvs;
        readonly int[] _triangles;
        readonly float _cell;
        readonly Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();

        /// <summary>The mesh's own UVs (channel 0), as the matcher reads them.</summary>
        public UvTriangleIndex(MatchMesh mesh) : this(mesh.Uvs, mesh.Triangles) { }

        /// <summary>Any set of UVs over the same triangle list, for example another UV channel.</summary>
        public UvTriangleIndex(Vector2[] uvs, int[] triangleList)
        {
            _uvs = uvs;
            _triangles = triangleList;
            int triangles = _triangles.Length / 3;
            // Cells about the size of an average triangle's UV box.
            double area = 0;
            for (int t = 0; t < triangles; t++)
            {
                Box(t, out var lo, out var hi);
                area += (hi.x - lo.x) * (hi.y - lo.y);
            }
            _cell = triangles > 0 ? Mathf.Clamp((float)System.Math.Sqrt(area / triangles), 1e-4f, 0.25f) : 0.05f;
            for (int t = 0; t < triangles; t++)
            {
                Box(t, out var lo, out var hi);
                int x0 = Mathf.FloorToInt(lo.x / _cell), x1 = Mathf.FloorToInt(hi.x / _cell);
                int y0 = Mathf.FloorToInt(lo.y / _cell), y1 = Mathf.FloorToInt(hi.y / _cell);
                if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > 4096) continue; // a UV triangle spanning the whole sheet: skip
                for (int x = x0; x <= x1; x++)
                    for (int y = y0; y <= y1; y++)
                    {
                        long key = Key(x, y);
                        if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = new List<int>(4);
                        list.Add(t);
                    }
            }
        }

        static long Key(int x, int y) => ((long)x << 32) ^ (uint)y;

        void Box(int t, out Vector2 lo, out Vector2 hi)
        {
            var uv = _uvs;
            var tri = _triangles;
            Vector2 a = uv[tri[t * 3]], b = uv[tri[t * 3 + 1]], c = uv[tri[t * 3 + 2]];
            lo = Vector2.Min(a, Vector2.Min(b, c));
            hi = Vector2.Max(a, Vector2.Max(b, c));
        }

        /// <summary>
        /// Clears <paramref name="result"/> and adds every triangle containing <paramref name="uv"/>
        /// (within <paramref name="tolerance"/> of its edges), with the UV barycentric coordinates.
        /// </summary>
        public void Query(Vector2 uv, float tolerance, List<(int triangle, Vector3 weights)> result)
        {
            result.Clear();
            if (!_cells.TryGetValue(Key(Mathf.FloorToInt(uv.x / _cell), Mathf.FloorToInt(uv.y / _cell)), out var list)) return;
            var uvs = _uvs;
            var tri = _triangles;
            foreach (int t in list)
            {
                Vector2 a = uvs[tri[t * 3]], b = uvs[tri[t * 3 + 1]], c = uvs[tri[t * 3 + 2]];
                if (!Barycentric(uv, a, b, c, out Vector3 w)) continue;
                float edge = Mathf.Max((b - a).magnitude, Mathf.Max((c - b).magnitude, (a - c).magnitude));
                float slack = edge > 0f ? tolerance / edge : 0f;
                if (w.x < -slack || w.y < -slack || w.z < -slack) continue;
                // Clamp onto the triangle and renormalise, so points just outside blend its nearest edge.
                w = Vector3.Max(w, Vector3.zero);
                float sum = w.x + w.y + w.z;
                if (sum <= 0f) continue;
                result.Add((t, w / sum));
            }
        }

        static bool Barycentric(Vector2 p, Vector2 a, Vector2 b, Vector2 c, out Vector3 weights)
        {
            Vector2 v0 = b - a, v1 = c - a, v2 = p - a;
            float d00 = Vector2.Dot(v0, v0), d01 = Vector2.Dot(v0, v1), d11 = Vector2.Dot(v1, v1);
            float d20 = Vector2.Dot(v2, v0), d21 = Vector2.Dot(v2, v1);
            float denominator = d00 * d11 - d01 * d01;
            if (Mathf.Abs(denominator) < 1e-14f) { weights = default; return false; }
            float v = (d11 * d20 - d01 * d21) / denominator;
            float w = (d00 * d21 - d01 * d20) / denominator;
            weights = new Vector3(1f - v - w, v, w);
            return true;
        }
    }
}
