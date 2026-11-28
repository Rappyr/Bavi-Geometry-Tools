using System;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Points in cubic cells, for "which points are within r of here" asked many times — a tick
    /// brush's footprint on every mouse-move, and Spatial Smooth's averaging kernel. Erase,
    /// Spatial Smooth and the weight brushes each built one for themselves as a
    /// Dictionary&lt;long, List&lt;int&gt;&gt;, until stages 3 and 5 (page 21's stages 2 to 4)
    /// moved their reach to the press's snapshot, whose grid this is. Proportional editing does not use it: its field
    /// is measured when the selection, radius or picture changes, not per tick
    /// (FootprintMeasure.FromSources, or Walk with Connected Only). This one is <see cref="CellGrid"/>'s
    /// flat arrays, reused from stroke to stroke and sized by the cells the points actually occupy,
    /// not by the number of points (a brush-sized cell on an 80k mesh is a few thousand cells).
    ///
    /// The query visits cells in x, then y, then z order, from -span to +span, and each cell's
    /// points in ascending index — the order the dictionaries were read in — so a tool that sums
    /// in visit order sums in the same order it did.
    /// </summary>
    internal sealed class PointGrid
    {
        Vector3[] _positions = Array.Empty<Vector3>();
        int _start, _count;
        float _cell = -1f, _inv;
        long[] _keys = Array.Empty<long>();
        CellGrid _grid;
        int[] _slotScratch = Array.Empty<int>();

        internal float Cell => _cell;

        /// <summary>Give the arrays back (a tool's buffers at a cancel or the session's end). The next Build allocates.</summary>
        internal void Drop()
        {
            _positions = Array.Empty<Vector3>();
            _start = 0;
            _count = 0;
            _cell = -1f;
            _keys = Array.Empty<long>();
            _grid = default;
            _slotScratch = Array.Empty<int>();
        }

        /// <summary>Index the first <paramref name="count"/> of <paramref name="positions"/> in cells of <paramref name="cell"/>.</summary>
        internal void Build(Vector3[] positions, int count, float cell) => Build(positions, 0, count, cell);

        /// <summary>
        /// Index <paramref name="count"/> of <paramref name="positions"/> from <paramref name="start"/>
        /// (2.0.87: one mesh's welded range, Shape Smooth's kernel per mesh). The cells are the same
        /// absolute cells as for the whole array, and the queries give indices into the whole array,
        /// in the same order as a grid of the whole array would give this range's points.
        /// </summary>
        internal void Build(Vector3[] positions, int start, int count, float cell)
        {
            _positions = positions;
            _start = start;
            _count = count;
            _cell = Mathf.Max(cell, 1e-6f);
            _inv = 1f / _cell;
            if (_keys.Length < count) _keys = new long[count];

            int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue;
            int maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
            for (int w = 0; w < count; w++)
            {
                Vector3 p = positions[start + w];
                int x = Mathf.FloorToInt(p.x * _inv), y = Mathf.FloorToInt(p.y * _inv), z = Mathf.FloorToInt(p.z * _inv);
                _keys[w] = CellGrid.Pack(x, y, z);
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
                if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
            }
            // Distinct cells cannot outnumber the points, nor the cells of the points' bounds.
            double boxCells = count == 0 ? 1 : ((double)maxX - minX + 1) * ((double)maxY - minY + 1) * ((double)maxZ - minZ + 1);
            int distinctBound = (int)Math.Min(count, Math.Max(1d, boxCells));
            CellGrid.Rebuild(ref _grid, _keys, count, distinctBound, ref _slotScratch);
        }

        /// <summary>
        /// Every point in the cells a ball of <paramref name="radius"/> around
        /// <paramref name="centre"/> touches, in <see cref="Ball"/>'s visit order, unfiltered: the
        /// caller tests the distance itself. For a query run once per reached vertex on every
        /// tick (Spatial Smooth's kernel), where a footprint's square root and four writes per
        /// point were measured at +15% of a 5 × 80k tick.
        /// </summary>
        internal void Candidates(Vector3 centre, float radius, System.Collections.Generic.List<int> into)
        {
            into.Clear();
            if (_count == 0) return;
            int span = Mathf.Max(1, Mathf.CeilToInt(radius * _inv));
            int cx = Mathf.FloorToInt(centre.x * _inv), cy = Mathf.FloorToInt(centre.y * _inv), cz = Mathf.FloorToInt(centre.z * _inv);
            int[] entries = _grid.Entries;
            for (int dx = -span; dx <= span; dx++)
                for (int dy = -span; dy <= span; dy++)
                    for (int dz = -span; dz <= span; dz++)
                    {
                        if (!_grid.TryGetCell(CellGrid.Pack(cx + dx, cy + dy, cz + dz), out int start, out int n)) continue;
                        for (int i = start; i < start + n; i++) into.Add(_start + entries[i]);
                    }
        }

        /// <summary>Every point within <paramref name="radius"/> of <paramref name="centre"/>, with its distance; Source -1.</summary>
        internal void Ball(Vector3 centre, float radius, Footprint into)
        {
            into.Clear();
            if (_count == 0) return;
            int span = Mathf.Max(1, Mathf.CeilToInt(radius * _inv));
            int cx = Mathf.FloorToInt(centre.x * _inv), cy = Mathf.FloorToInt(centre.y * _inv), cz = Mathf.FloorToInt(centre.z * _inv);
            float radiusSq = radius * radius;
            int[] entries = _grid.Entries;
            for (int dx = -span; dx <= span; dx++)
                for (int dy = -span; dy <= span; dy++)
                    for (int dz = -span; dz <= span; dz++)
                    {
                        if (!_grid.TryGetCell(CellGrid.Pack(cx + dx, cy + dy, cz + dz), out int start, out int n)) continue;
                        for (int i = start; i < start + n; i++)
                        {
                            int w = _start + entries[i];
                            Vector3 p = _positions[w];
                            float ex = p.x - centre.x, ey = p.y - centre.y, ez = p.z - centre.z;
                            float sq = ex * ex + ey * ey + ez * ez;
                            if (sq <= radiusSq) into.Add(w, Mathf.Sqrt(sq), -1);
                        }
                    }
        }
    }
}
