using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>Carries per-vertex source deltas to the target through a <see cref="Correspondence"/>.</summary>
    public static class ShapeDeltaMapper
    {
        /// <summary>
        /// Fills the target arrays. A vertex matched to a source vertex copies its delta; a vertex
        /// matched to a surface point blends the three corners. Position deltas are turned by
        /// <paramref name="rotation"/> and multiplied by <paramref name="scale"/>; normal and tangent
        /// deltas are only turned. Unmatched and excluded vertices get zero.
        /// </summary>
        public static void Map(Correspondence map, MatchMesh source,
            Vector3[] sourceDeltas, Vector3[] sourceNormals, Vector3[] sourceTangents,
            Quaternion rotation, float scale,
            Vector3[] targetDeltas, Vector3[] targetNormals, Vector3[] targetTangents)
        {
            bool turn = Quaternion.Angle(Quaternion.identity, rotation) > 1e-4f;
            for (int t = 0; t < map.TargetVertexCount; t++)
            {
                if (!map.IsMatched(t))
                {
                    targetDeltas[t] = Vector3.zero;
                    if (targetNormals != null) targetNormals[t] = Vector3.zero;
                    if (targetTangents != null) targetTangents[t] = Vector3.zero;
                    continue;
                }
                Vector3 d = Sample(map, source, sourceDeltas, t);
                targetDeltas[t] = (turn ? rotation * d : d) * scale;
                if (targetNormals != null)
                {
                    Vector3 nd = Sample(map, source, sourceNormals, t);
                    targetNormals[t] = turn ? rotation * nd : nd;
                }
                if (targetTangents != null)
                {
                    Vector3 td = Sample(map, source, sourceTangents, t);
                    targetTangents[t] = turn ? rotation * td : td;
                }
            }
            if (map.Fill != null)
            {
                map.Fill.Apply(targetDeltas);
                if (targetNormals != null && sourceNormals != null) map.Fill.Apply(targetNormals);
                if (targetTangents != null && sourceTangents != null) map.Fill.Apply(targetTangents);
            }
            // After the neighbour fill, and reading matched vertices only, so the two never mix.
            if (map.Nearby != null)
            {
                map.Nearby.Apply(targetDeltas);
                if (targetNormals != null && sourceNormals != null) map.Nearby.Apply(targetNormals);
                if (targetTangents != null && sourceTangents != null) map.Nearby.Apply(targetTangents);
            }
        }

        static Vector3 Sample(Correspondence map, MatchMesh source, Vector3[] values, int t)
        {
            if (values == null) return Vector3.zero;
            int s = map.SourceVertex[t];
            if (s >= 0) return values[s];
            int tri = map.SourceTriangle[t];
            if (tri < 0) return Vector3.zero;
            Vector3 w = map.SourceBarycentric[t];
            return values[source.Triangles[tri * 3]] * w.x
                 + values[source.Triangles[tri * 3 + 1]] * w.y
                 + values[source.Triangles[tri * 3 + 2]] * w.z;
        }

        /// <summary>
        /// Per target vertex, the move that puts it where its source point is, measured after the
        /// alignment (so an overall offset, scale or turn between the meshes is left out).
        /// </summary>
        public static Vector3[] BasisDifference(Correspondence map, MatchMesh source, MatchMesh target)
        {
            var result = new Vector3[map.TargetVertexCount];
            for (int t = 0; t < result.Length; t++)
            {
                if (!map.IsMatched(t)) continue;
                result[t] = map.Alignment.InverseApply(map.SourcePoint(source, t)) - target.PositionsSplit[t];
            }
            map.Fill?.Apply(result);
            map.Nearby?.Apply(result);
            return result;
        }
    }
}
