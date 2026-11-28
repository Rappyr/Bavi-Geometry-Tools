using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// Gives target vertices without a source a value from their matched mesh neighbours: first
    /// outward in rings from the matched area (each point takes the distance-weighted average of
    /// the neighbours already known), then a few smoothing sweeps over the filled points only.
    /// Matched vertices never change. The plan depends only on the target mesh and which vertices
    /// are known, so it is built once and applied to every shape.
    /// </summary>
    /// <remarks>
    /// The result approximates a harmonic fill (each filled point the weighted average of its
    /// neighbours) with inverse edge length weights, which stay positive on any mesh. Only the
    /// target's own edges are followed, so values never jump across a gap to a nearby surface.
    /// A split vertex without a value at a point that has one simply takes that value.
    /// </remarks>
    public sealed class NeighbourFill
    {
        public const int SmoothingSweeps = 24;

        readonly MatchMesh _target;
        readonly bool[] _knownVertex;
        readonly bool[] _blockedVertex;
        readonly bool[] _knownPoint;
        readonly bool[] _filledPoint;
        readonly int[] _order;             // filled points, in the order they are filled
        readonly int[][] _neighbours;      // per order entry: neighbouring points with a value
        readonly float[][] _weights;

        public int FilledPointCount => _order.Length;

        /// <summary>
        /// <paramref name="knownVertex"/>: target vertices that have a value.
        /// <paramref name="blockedVertex"/>: vertices that keep what they have and pass nothing on
        /// (the user's exclusions). May be null.
        /// </summary>
        public NeighbourFill(MatchMesh target, bool[] knownVertex, bool[] blockedVertex)
        {
            _target = target;
            _knownVertex = (bool[])knownVertex.Clone();
            _blockedVertex = blockedVertex != null ? (bool[])blockedVertex.Clone() : new bool[target.VertexCount];
            int points = target.PointCount;
            _knownPoint = new bool[points];
            var blockedPoint = new bool[points];
            for (int v = 0; v < target.VertexCount; v++)
            {
                int p = target.PointOf[v];
                if (_knownVertex[v]) _knownPoint[p] = true;
                if (_blockedVertex[v]) blockedPoint[p] = true;
            }
            for (int p = 0; p < points; p++) if (_knownPoint[p]) blockedPoint[p] = false;

            _filledPoint = new bool[points];
            var order = new List<int>();
            var frontier = new List<int>();
            for (int p = 0; p < points; p++)
                if (_knownPoint[p])
                    foreach (int n in target.PointNeighbours[p])
                        if (!_knownPoint[n] && !blockedPoint[n] && !_filledPoint[n]) { _filledPoint[n] = true; frontier.Add(n); }
            while (frontier.Count > 0)
            {
                order.AddRange(frontier);
                var next = new List<int>();
                foreach (int p in frontier)
                    foreach (int n in target.PointNeighbours[p])
                        if (!_knownPoint[n] && !blockedPoint[n] && !_filledPoint[n]) { _filledPoint[n] = true; next.Add(n); }
                frontier = next;
            }
            _order = order.ToArray();

            _neighbours = new int[_order.Length][];
            _weights = new float[_order.Length][];
            for (int i = 0; i < _order.Length; i++)
            {
                int p = _order[i];
                var list = new List<int>();
                var weights = new List<float>();
                Vector3 at = target.PositionsSplit[target.PointVertices[p][0]];
                foreach (int n in target.PointNeighbours[p])
                {
                    if (!_knownPoint[n] && !_filledPoint[n]) continue;
                    float length = (target.PositionsSplit[target.PointVertices[n][0]] - at).magnitude;
                    list.Add(n);
                    weights.Add(1f / Mathf.Max(length, target.Size * 1e-6f));
                }
                _neighbours[i] = list.ToArray();
                _weights[i] = weights.ToArray();
            }
        }

        /// <summary>True when the vertex gets its value from this fill.</summary>
        public bool Fills(int vertex)
        {
            if (_knownVertex[vertex] || _blockedVertex[vertex]) return false;
            int p = _target.PointOf[vertex];
            return _knownPoint[p] || _filledPoint[p];
        }

        /// <summary>Fills <paramref name="values"/> (per target vertex) in place; known vertices keep theirs.</summary>
        public void Apply(Vector3[] values)
        {
            if (values == null) return;
            int points = _target.PointCount;
            var pointValue = new Vector3[points];
            var has = new bool[points];
            for (int p = 0; p < points; p++)
            {
                if (!_knownPoint[p]) continue;
                Vector3 sum = Vector3.zero;
                int count = 0;
                foreach (int v in _target.PointVertices[p])
                    if (_knownVertex[v]) { sum += values[v]; count++; }
                pointValue[p] = sum / count;
                has[p] = true;
            }

            // Outward pass: each point from the neighbours that already have a value.
            for (int i = 0; i < _order.Length; i++)
            {
                Vector3 sum = Vector3.zero;
                float total = 0f;
                var neighbours = _neighbours[i];
                var weights = _weights[i];
                for (int k = 0; k < neighbours.Length; k++)
                {
                    if (!has[neighbours[k]]) continue;
                    sum += pointValue[neighbours[k]] * weights[k];
                    total += weights[k];
                }
                pointValue[_order[i]] = total > 0f ? sum / total : Vector3.zero;
                has[_order[i]] = true;
            }

            // Smoothing sweeps (Gauss–Seidel) over the filled points only.
            for (int sweep = 0; sweep < SmoothingSweeps; sweep++)
                for (int i = 0; i < _order.Length; i++)
                {
                    Vector3 sum = Vector3.zero;
                    float total = 0f;
                    var neighbours = _neighbours[i];
                    var weights = _weights[i];
                    for (int k = 0; k < neighbours.Length; k++)
                    {
                        sum += pointValue[neighbours[k]] * weights[k];
                        total += weights[k];
                    }
                    if (total > 0f) pointValue[_order[i]] = sum / total;
                }

            for (int v = 0; v < _target.VertexCount; v++)
                if (Fills(v)) values[v] = pointValue[_target.PointOf[v]];
        }
    }
}
