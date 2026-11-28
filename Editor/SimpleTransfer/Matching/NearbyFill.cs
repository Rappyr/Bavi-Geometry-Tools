using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// Gives target vertices without a source a value from the matched vertices nearest them in
    /// space, weighted by 1/distance². Unlike <see cref="NeighbourFill"/> it does not follow the
    /// mesh's edges, so it reaches a piece that is joined to nothing matched — a loose island, an
    /// added accessory. Nothing further away than the reach takes a value.
    /// </summary>
    /// <remarks>
    /// Values are read from matched vertices only, never from another fill, so turning a fill off
    /// never changes what the other one produces. The plan depends only on positions and on which
    /// vertices are matched, so it is built once and applied to every shape.
    /// </remarks>
    public sealed class NearbyFill
    {
        /// <summary>How many matched vertices a value is blended from.</summary>
        public const int Sources = 8;

        readonly MatchMesh _target;
        readonly bool[] _fills;            // per target vertex
        readonly int[] _points;            // filled points
        readonly int[][] _sources;         // per filled point: matched target vertices
        readonly float[][] _weights;       // per filled point: shares that add up to 1

        public int FilledPointCount => _points.Length;

        /// <summary>
        /// <paramref name="knownVertex"/>: target vertices with a value of their own.
        /// <paramref name="openVertex"/>: vertices to fill (what earlier steps left).
        /// <paramref name="reach"/>: how far a value may travel, in target units.
        /// </summary>
        public NearbyFill(MatchMesh target, bool[] knownVertex, bool[] openVertex, float reach)
        {
            _target = target;
            _fills = new bool[target.VertexCount];
            var known = new List<int>();
            for (int v = 0; v < target.VertexCount; v++) if (knownVertex[v]) known.Add(v);

            var points = new List<int>();
            var sources = new List<int[]>();
            var weights = new List<float[]>();
            if (known.Count > 0 && reach > 0f)
            {
                var grid = new PointGrid(target.PositionsSplit, known);
                var found = new List<int>(Sources);
                var wanted = new List<int>();
                var seen = new bool[target.PointCount];
                for (int v = 0; v < target.VertexCount; v++)
                {
                    if (!openVertex[v] || knownVertex[v]) continue;
                    int p = target.PointOf[v];
                    if (seen[p]) continue;
                    seen[p] = true;
                    wanted.Add(p);
                }
                foreach (int p in wanted)
                {
                    Vector3 at = target.PositionsSplit[target.PointVertices[p][0]];
                    grid.NearestWithin(at, Sources, reach, found);
                    if (found.Count == 0) continue;
                    Vector3 facing = target.NormalsSplit[target.PointVertices[p][0]];
                    var picks = new int[found.Count];
                    var shares = new float[found.Count];
                    float total = 0f;
                    for (int i = 0; i < found.Count; i++)
                    {
                        float distance = Mathf.Max((target.PositionsSplit[found[i]] - at).magnitude, target.Size * 1e-6f);
                        picks[i] = found[i];
                        // Nearness decides, but a vertex facing the other way (the inner skin of the
                        // same cloth, the far side of a fold) counts for less.
                        float agrees = AgreementWeight(facing, target.NormalsSplit[found[i]]);
                        shares[i] = agrees / (distance * distance);
                        total += shares[i];
                    }
                    if (total <= 0f)
                    {
                        for (int i = 0; i < shares.Length; i++) shares[i] = 1f;
                        total = shares.Length;
                    }
                    for (int i = 0; i < shares.Length; i++) shares[i] /= total;
                    points.Add(p);
                    sources.Add(picks);
                    weights.Add(shares);
                    foreach (int v in target.PointVertices[p]) if (openVertex[v] && !knownVertex[v]) _fills[v] = true;
                }
            }
            _points = points.ToArray();
            _sources = sources.ToArray();
            _weights = weights.ToArray();
        }

        /// <summary>
        /// How much a source facing <paramref name="other"/> counts for a vertex facing
        /// <paramref name="facing"/>: full agreement 1, a right angle 0.25, the other way 0.05.
        /// Never zero, so a vertex surrounded only by disagreeing sources still takes a value.
        /// </summary>
        internal static float AgreementWeight(Vector3 facing, Vector3 other)
        {
            if (facing.sqrMagnitude < 1e-12f || other.sqrMagnitude < 1e-12f) return 1f;
            float dot = Vector3.Dot(facing.normalized, other.normalized);
            return dot >= 0f ? Mathf.Lerp(0.25f, 1f, dot) : Mathf.Lerp(0.25f, 0.05f, -dot);
        }

        /// <summary>True when the vertex gets its value from this fill.</summary>
        public bool Fills(int vertex) => _fills[vertex];

        /// <summary>Fills <paramref name="values"/> (per target vertex) in place; other vertices keep theirs.</summary>
        public void Apply(Vector3[] values)
        {
            if (values == null) return;
            var value = new Vector3[_points.Length];
            for (int i = 0; i < _points.Length; i++)
            {
                Vector3 sum = Vector3.zero;
                var sources = _sources[i];
                var weights = _weights[i];
                for (int k = 0; k < sources.Length; k++) sum += values[sources[k]] * weights[k];
                value[i] = sum;
            }
            for (int i = 0; i < _points.Length; i++)
                foreach (int v in _target.PointVertices[_points[i]])
                    if (_fills[v]) values[v] = value[i];
        }
    }
}
