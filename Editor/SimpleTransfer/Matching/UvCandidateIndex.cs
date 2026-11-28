using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>Finds the vertices whose UV lies within a radius of a given UV (a grid in UV space).</summary>
    public sealed class UvCandidateIndex
    {
        readonly Vector2[] _uvs;
        readonly float _cell;
        readonly Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();

        public UvCandidateIndex(Vector2[] uvs, float cellSize)
        {
            _uvs = uvs;
            _cell = Mathf.Max(cellSize, 1e-6f);
            for (int i = 0; i < uvs.Length; i++)
            {
                long key = Key(Mathf.FloorToInt(uvs[i].x / _cell), Mathf.FloorToInt(uvs[i].y / _cell));
                if (!_cells.TryGetValue(key, out var list)) { list = new List<int>(4); _cells[key] = list; }
                list.Add(i);
            }
        }

        static long Key(int x, int y) => ((long)x << 32) ^ (uint)y;

        /// <summary>Clears <paramref name="result"/> and fills it with every vertex within <paramref name="radius"/>.</summary>
        public void Query(Vector2 uv, float radius, List<int> result)
        {
            result.Clear();
            int reach = Mathf.CeilToInt(radius / _cell);
            int cx = Mathf.FloorToInt(uv.x / _cell), cy = Mathf.FloorToInt(uv.y / _cell);
            float radiusSq = radius * radius;
            for (int dx = -reach; dx <= reach; dx++)
                for (int dy = -reach; dy <= reach; dy++)
                {
                    if (!_cells.TryGetValue(Key(cx + dx, cy + dy), out var list)) continue;
                    foreach (int i in list)
                        if ((_uvs[i] - uv).sqrMagnitude <= radiusSq) result.Add(i);
                }
        }
    }
}
