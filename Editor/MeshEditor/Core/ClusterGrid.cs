using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// ONE MESH'S VERTICES IN SMALL GROUPS (2.0.87, Docs/35 C): Shape Smooth's kernel on a dense
    /// mesh or under a large brush. A fine grid of cubic cells over one mesh's welded range; each
    /// occupied cell is a group with its vertex count, the centre of its vertices and their list.
    /// A kernel then weighs each group once, at its centre, by its count, instead of each vertex:
    /// a few hundred groups whatever the density, where the vertices were thousands.
    ///
    /// | Part | How |
    /// |---|---|
    /// | Groups | One per occupied fine cell (side <see cref="Cell"/>), numbered in the fine table's slot order |
    /// | A group's centre | The mean of its vertices' positions, summed in ascending index |
    /// | Finding groups near a point | A coarse grid of cells six fine cells wide; a query of radius up to six fine cells reads the 27 coarse cells around the point |
    ///
    /// Plain arrays, reused from build to build; nothing is allocated per group.
    /// </summary>
    internal sealed class ClusterGrid
    {
        /// <summary>How many fine cells make one coarse cell along each axis.</summary>
        internal const int CoarseFactor = 6;

        int _start, _count;
        float _cell, _inv;
        long[] _keys = Array.Empty<long>();
        int[] _fx = Array.Empty<int>(), _fy = Array.Empty<int>(), _fz = Array.Empty<int>();
        CellGrid _fine, _coarse;
        int[] _slotScratch = Array.Empty<int>(), _coarseScratch = Array.Empty<int>();

        /// <summary>The fine cell's side.</summary>
        internal float Cell => _cell;

        /// <summary>How many groups.</summary>
        internal int Count { get; private set; }

        /// <summary>Per group: its vertex count, its centre, and where its vertices start in <see cref="Members"/>.</summary>
        internal int[] Size = Array.Empty<int>();
        internal Vector3[] Centre = Array.Empty<Vector3>();
        internal int[] MemberStart = Array.Empty<int>();

        /// <summary>Every vertex, grouped (welded indices into the whole array), ascending within a group.</summary>
        internal int[] Members = Array.Empty<int>();

        /// <summary>Per vertex of the range (index less the range's start): its group.</summary>
        internal int[] GroupOf = Array.Empty<int>();

        long[] _groupCoarseKey = Array.Empty<long>();
        int[] _coarseTotalAt = Array.Empty<int>();   // per coarse cell, at its first entry's index: its vertices

        internal void Drop()
        {
            _keys = Array.Empty<long>();
            _fx = _fy = _fz = Array.Empty<int>();
            _fine = default;
            _coarse = default;
            _slotScratch = _coarseScratch = Array.Empty<int>();
            Size = MemberStart = Members = GroupOf = Array.Empty<int>();
            Centre = Array.Empty<Vector3>();
            _groupCoarseKey = Array.Empty<long>();
            _coarseTotalAt = Array.Empty<int>();
            Count = 0;
        }

        static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

        /// <summary>Group <paramref name="count"/> of <paramref name="positions"/> from <paramref name="start"/> into fine cells of side <paramref name="cell"/>.</summary>
        internal void Build(Vector3[] positions, int start, int count, float cell)
        {
            _start = start;
            _count = count;
            _cell = Mathf.Max(cell, 1e-6f);
            _inv = 1f / _cell;
            if (_keys.Length < count)
            {
                _keys = new long[count];
                _fx = new int[count]; _fy = new int[count]; _fz = new int[count];
                GroupOf = new int[count];
                Members = new int[count];
            }
            for (int i = 0; i < count; i++)
            {
                Vector3 p = positions[start + i];
                int x = Mathf.FloorToInt(p.x * _inv), y = Mathf.FloorToInt(p.y * _inv), z = Mathf.FloorToInt(p.z * _inv);
                _fx[i] = x; _fy[i] = y; _fz[i] = z;
                _keys[i] = CellGrid.Pack(x, y, z);
            }
            CellGrid.Rebuild(ref _fine, _keys, count, count, ref _slotScratch);

            // The groups: the fine table's occupied slots, in slot order.
            int groups = 0;
            CellSlot[] slots = _fine.Slots;
            for (int s = 0; s < slots.Length; s++) if (slots[s].Count > 0) groups++;
            if (Size.Length < groups)
            {
                int n = Math.Max(groups, 64);
                Size = new int[n]; MemberStart = new int[n]; Centre = new Vector3[n]; _groupCoarseKey = new long[n];
            }
            int[] entries = _fine.Entries;
            int g = 0, written = 0;
            for (int s = 0; s < slots.Length; s++)
            {
                int n = slots[s].Count;
                if (n == 0) continue;
                int first = slots[s].Start;
                Vector3 sum = Vector3.zero;
                MemberStart[g] = written;
                for (int k = first; k < first + n; k++)
                {
                    int local = entries[k];
                    sum += positions[start + local];
                    Members[written++] = start + local;
                    GroupOf[local] = g;
                }
                Size[g] = n;
                Centre[g] = sum / n;
                int any = entries[first];
                _groupCoarseKey[g] = CellGrid.Pack(FloorDiv(_fx[any], CoarseFactor), FloorDiv(_fy[any], CoarseFactor), FloorDiv(_fz[any], CoarseFactor));
                g++;
            }
            Count = groups;
            CellGrid.Rebuild(ref _coarse, _groupCoarseKey, groups, groups, ref _coarseScratch);
            if (_coarseTotalAt.Length < groups) _coarseTotalAt = new int[Math.Max(groups, 64)];
            CellSlot[] coarseSlots = _coarse.Slots;
            int[] coarseEntries = _coarse.Entries;
            for (int s = 0; s < coarseSlots.Length; s++)
            {
                int n = coarseSlots[s].Count;
                if (n == 0) continue;
                int first = coarseSlots[s].Start, total = 0;
                for (int k = first; k < first + n; k++) total += Size[coarseEntries[k]];
                _coarseTotalAt[first] = total;
            }
        }

        /// <summary>How many vertices the 27 coarse cells around <paramref name="point"/> hold: what <see cref="Near"/>'s groups stand for, without listing them.</summary>
        internal int VerticesNear(Vector3 point)
        {
            if (Count == 0) return 0;
            int cx = FloorDiv(Mathf.FloorToInt(point.x * _inv), CoarseFactor);
            int cy = FloorDiv(Mathf.FloorToInt(point.y * _inv), CoarseFactor);
            int cz = FloorDiv(Mathf.FloorToInt(point.z * _inv), CoarseFactor);
            int total = 0;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (_coarse.TryGetCell(CellGrid.Pack(cx + dx, cy + dy, cz + dz), out int start, out int _))
                            total += _coarseTotalAt[start];
            return total;
        }

        /// <summary>
        /// Every group in the 27 coarse cells around <paramref name="point"/>: all groups whose centre
        /// can lie within <see cref="CoarseFactor"/> fine cells of it. The caller tests the distance.
        /// </summary>
        internal void Near(Vector3 point, List<int> into)
        {
            into.Clear();
            if (Count == 0) return;
            int cx = FloorDiv(Mathf.FloorToInt(point.x * _inv), CoarseFactor);
            int cy = FloorDiv(Mathf.FloorToInt(point.y * _inv), CoarseFactor);
            int cz = FloorDiv(Mathf.FloorToInt(point.z * _inv), CoarseFactor);
            int[] entries = _coarse.Entries;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (!_coarse.TryGetCell(CellGrid.Pack(cx + dx, cy + dy, cz + dz), out int start, out int n)) continue;
                        for (int i = start; i < start + n; i++) into.Add(entries[i]);
                    }
        }
    }
}
