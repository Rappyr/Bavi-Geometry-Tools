using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>Nearest point among a subset of a position array, through a uniform grid.</summary>
    public sealed class PointGrid
    {
        readonly Vector3[] _positions;
        readonly Dictionary<Vector3Int, List<int>> _cells = new Dictionary<Vector3Int, List<int>>();
        readonly float _cell;
        readonly Vector3Int _min, _max;
        readonly int _count;

        public PointGrid(Vector3[] positions, IReadOnlyList<int> subset)
        {
            _positions = positions;
            _count = subset.Count;
            if (_count == 0) return;
            var bounds = new Bounds(positions[subset[0]], Vector3.zero);
            foreach (int i in subset) bounds.Encapsulate(positions[i]);
            // About two points per cell on average.
            float volume = Mathf.Max(bounds.size.x, 1e-6f) * Mathf.Max(bounds.size.y, 1e-6f) * Mathf.Max(bounds.size.z, 1e-6f);
            _cell = Mathf.Max(Mathf.Pow(volume * 2f / _count, 1f / 3f), bounds.size.magnitude * 1e-3f, 1e-6f);
            _min = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue);
            _max = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
            foreach (int i in subset)
            {
                var key = Key(positions[i]);
                _min = Vector3Int.Min(_min, key);
                _max = Vector3Int.Max(_max, key);
                if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = new List<int>(4);
                list.Add(i);
            }
        }

        Vector3Int Key(Vector3 p) => Vector3Int.FloorToInt(p / _cell);

        /// <summary>The index (into the full position array) of the nearest subset point, or -1.</summary>
        public int Nearest(Vector3 query)
        {
            if (_count == 0) return -1;
            var centre = Vector3Int.Max(_min, Vector3Int.Min(_max, Key(query)));
            // An upper bound on the query's distance to the centre cell (a corner of it), so the
            // stop test below stays safe for queries outside the grid too.
            float outside = (query - (Vector3)centre * _cell).magnitude;
            int best = -1;
            float bestSq = float.MaxValue;
            int maxRing = Mathf.Max(_max.x - _min.x, Mathf.Max(_max.y - _min.y, _max.z - _min.z)) + 1;
            for (int ring = 0; ring <= maxRing; ring++)
            {
                for (int x = -ring; x <= ring; x++)
                    for (int y = -ring; y <= ring; y++)
                        for (int z = -ring; z <= ring; z++)
                        {
                            if (Mathf.Max(Mathf.Abs(x), Mathf.Max(Mathf.Abs(y), Mathf.Abs(z))) != ring) continue;
                            if (!_cells.TryGetValue(centre + new Vector3Int(x, y, z), out var list)) continue;
                            foreach (int i in list)
                            {
                                float d = (_positions[i] - query).sqrMagnitude;
                                if (d < bestSq) { bestSq = d; best = i; }
                            }
                        }
                // Every point in a later ring is at least (ring) cells away from the centre cell,
                // so at least (ring · cell − outside) away from the query.
                if (best >= 0 && Mathf.Sqrt(bestSq) <= ring * _cell - outside) break;
            }
            return best;
        }

        /// <summary>
        /// The <paramref name="count"/> nearest subset points within <paramref name="maxDistance"/>,
        /// nearest first, in <paramref name="result"/>. Fewer when the grid holds fewer in reach.
        /// </summary>
        public void NearestWithin(Vector3 query, int count, float maxDistance, List<int> result)
        {
            result.Clear();
            if (_count == 0 || count <= 0 || maxDistance <= 0f) return;
            var centre = Vector3Int.Max(_min, Vector3Int.Min(_max, Key(query)));
            float outside = (query - (Vector3)centre * _cell).magnitude;
            float maxSq = maxDistance * maxDistance;
            var found = new List<(int index, float distanceSq)>(count * 2);
            int maxRing = Mathf.Max(_max.x - _min.x, Mathf.Max(_max.y - _min.y, _max.z - _min.z)) + 1;
            for (int ring = 0; ring <= maxRing; ring++)
            {
                // Nothing in this ring or beyond can be in reach any more.
                float reachedOut = ring * _cell - outside;
                if (ring > 0 && reachedOut > maxDistance) break;
                for (int x = -ring; x <= ring; x++)
                    for (int y = -ring; y <= ring; y++)
                        for (int z = -ring; z <= ring; z++)
                        {
                            if (Mathf.Max(Mathf.Abs(x), Mathf.Max(Mathf.Abs(y), Mathf.Abs(z))) != ring) continue;
                            if (!_cells.TryGetValue(centre + new Vector3Int(x, y, z), out var list)) continue;
                            foreach (int i in list)
                            {
                                float d = (_positions[i] - query).sqrMagnitude;
                                if (d <= maxSq) found.Add((i, d));
                            }
                        }
                if (found.Count < count) continue;
                found.Sort((a, b) => a.distanceSq.CompareTo(b.distanceSq));
                // The count-th point is settled once no later ring can beat it.
                if (Mathf.Sqrt(found[count - 1].distanceSq) <= reachedOut) break;
            }
            found.Sort((a, b) => a.distanceSq.CompareTo(b.distanceSq));
            for (int i = 0; i < found.Count && i < count; i++) result.Add(found[i].index);
        }
    }
}
