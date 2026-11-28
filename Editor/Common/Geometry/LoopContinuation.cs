using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// CONTINUE PAST POLES (Docs/27, C; not Blender's). An option of the edge loop: where Blender's
    /// straight step stops (a pole, a triangle fan, a point with 3, 5 or more edges), the loop goes on
    /// along the edge that turns least from the one it came in on, measured on the surface. Then the
    /// walk takes Blender's straight step again where it can. Off, nothing changes.
    ///
    /// | Test, at the point the loop stopped at | Why |
    /// |---|---|
    /// | Only inner edges (2 polygons) are candidates | Blender's straight step crosses inner edges only |
    /// | Directions are flattened onto the surface's plane at the point (the normal is the sum of its polygons' normals) | On a curved surface the 3D angle would read a bend as a turn |
    /// | The turn is at most <see cref="MaxTurnDegrees"/> | A loop never takes a corner |
    /// | The edge's face angle differs from the incoming edge's by at most <see cref="CreaseGuardDegrees"/> | A loop along a crease stays on it, and a loop across smooth faces does not step onto a crease |
    /// | The best turn beats every other candidate by more than <see cref="TieDegrees"/> | Two edges nearly as straight (a symmetric 5-edge pole) are a guess; the loop stops instead |
    ///
    /// Positions are per walk point (<see cref="PolygonMesh"/> points). Normals are read lazily, per
    /// point the loop stops at, so a walk costs nothing extra where Blender's step goes on.
    /// </summary>
    public sealed class LoopContinuation
    {
        /// <summary>Two candidates closer than this (degrees) are a tie, and the loop stops.</summary>
        public const float TieDegrees = 5f;

        readonly Vector3[] _points;
        readonly Dictionary<int, Vector3> _polygonNormals = new Dictionary<int, Vector3>();

        /// <summary>The largest turn taken, in degrees (default 30).</summary>
        public float MaxTurnDegrees { get; }

        /// <summary>The largest change in face angle from the incoming edge to the next, in degrees; 180 turns the guard off.</summary>
        public float CreaseGuardDegrees { get; }

        /// <param name="points">Each walk point's position; the array is not copied.</param>
        public LoopContinuation(Vector3[] points, float maxTurnDegrees, float creaseGuardDegrees)
        {
            _points = points ?? throw new ArgumentNullException(nameof(points));
            MaxTurnDegrees = maxTurnDegrees;
            CreaseGuardDegrees = creaseGuardDegrees;
        }

        /// <summary>
        /// The edge after <paramref name="current"/> through <paramref name="point"/>, or -1 when no
        /// edge passes the tests in the class summary.
        /// </summary>
        public int Next(PolygonMesh mesh, int current, int point)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            Vector3 normal = PointNormal(mesh, point);
            Vector3 incoming = Flatten(_points[point] - _points[mesh.OtherEnd(current, point)], normal);
            if (incoming == Vector3.zero) return -1;
            float currentAngle = FaceAngle(mesh, current);

            int best = -1;
            float bestTurn = float.MaxValue, secondTurn = float.MaxValue;
            for (int i = 0; i < mesh.PointEdgeCount(point); i++)
            {
                int edge = mesh.PointEdge(point, i);
                if (edge == current || mesh.EdgePolygonCount(edge) != 2) continue;
                Vector3 outgoing = Flatten(_points[mesh.OtherEnd(edge, point)] - _points[point], normal);
                if (outgoing == Vector3.zero) continue;
                if (Mathf.Abs(FaceAngle(mesh, edge) - currentAngle) > CreaseGuardDegrees) continue;
                float turn = Vector3.Angle(incoming, outgoing);
                if (turn < bestTurn) { secondTurn = bestTurn; bestTurn = turn; best = edge; }
                else if (turn < secondTurn) secondTurn = turn;
            }
            if (best < 0 || bestTurn > MaxTurnDegrees) return -1;
            return secondTurn - bestTurn <= TieDegrees ? -1 : best;
        }

        /// <summary>The angle between an inner edge's two polygons, in degrees; 0 for any other edge.</summary>
        float FaceAngle(PolygonMesh mesh, int edge)
        {
            if (mesh.EdgePolygonCount(edge) != 2) return 0f;
            Vector3 a = PolygonNormal(mesh, mesh.EdgePolygon(edge, 0)), b = PolygonNormal(mesh, mesh.EdgePolygon(edge, 1));
            return a == Vector3.zero || b == Vector3.zero ? 0f : Vector3.Angle(a, b);
        }

        /// <summary>The sum of the normals of the polygons at the point, each weighted by its area.</summary>
        Vector3 PointNormal(PolygonMesh mesh, int point)
        {
            var seen = new HashSet<int>();
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < mesh.PointEdgeCount(point); i++)
            {
                int edge = mesh.PointEdge(point, i);
                for (int k = 0; k < mesh.EdgePolygonCount(edge); k++)
                {
                    int polygon = mesh.EdgePolygon(edge, k);
                    if (seen.Add(polygon)) sum += AreaNormal(mesh, polygon);
                }
            }
            return Unit(sum);
        }

        Vector3 PolygonNormal(PolygonMesh mesh, int polygon)
        {
            if (!_polygonNormals.TryGetValue(polygon, out Vector3 normal))
                _polygonNormals[polygon] = normal = Unit(AreaNormal(mesh, polygon));
            return normal;
        }

        /// <summary>Newell's sum over the polygon's corners: its normal, as long as twice its area.</summary>
        Vector3 AreaNormal(PolygonMesh mesh, int polygon)
        {
            int first = mesh.FirstCorner(polygon), size = mesh.PolygonSize(polygon);
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < size; i++)
            {
                Vector3 a = _points[mesh.CornerPoint(first + i)], b = _points[mesh.CornerPoint(first + (i + 1) % size)];
                sum.x += (a.y - b.y) * (a.z + b.z);
                sum.y += (a.z - b.z) * (a.x + b.x);
                sum.z += (a.x - b.x) * (a.y + b.y);
            }
            return sum;
        }

        static Vector3 Flatten(Vector3 direction, Vector3 normal)
        {
            Vector3 flat = direction - Vector3.Dot(direction, normal) * normal;
            return Unit(flat);
        }

        /// <summary>
        /// The vector at length 1, or zero. Not Unity's <c>normalized</c>, which gives zero below a
        /// length of 1e-5: a 2 mm polygon's area normal is shorter than that.
        /// </summary>
        static Vector3 Unit(Vector3 v)
        {
            float length = v.magnitude;
            return length > 1e-30f ? v / length : Vector3.zero;
        }
    }
}
