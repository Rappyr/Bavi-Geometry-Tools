using UnityEngine;

namespace BaviGeometry.Shapes
{
    /// <summary>
    /// One blendshape frame: a weight plus split-vertex deltas measured against the
    /// document's basis. <see cref="DeltaNormals"/> and <see cref="DeltaTangents"/> are
    /// null when all zero (Unity's AddBlendShapeFrame accepts null for both, and sculpted
    /// shapes never carry them), so the common case holds one array instead of three.
    /// </summary>
    public sealed class ShapeFrame
    {
        public float Weight;
        public Vector3[] DeltaVertices;
        public Vector3[] DeltaNormals;   // null => all zero
        public Vector3[] DeltaTangents;  // null => all zero

        public ShapeFrame(float weight, Vector3[] dv, Vector3[] dn = null, Vector3[] dt = null)
        {
            Weight = weight;
            DeltaVertices = dv;
            DeltaNormals = NullIfZero(dn);
            DeltaTangents = NullIfZero(dt);
        }

        public ShapeFrame DeepCopy()
        {
            return new ShapeFrame(
                Weight,
                (Vector3[])DeltaVertices?.Clone(),
                (Vector3[])DeltaNormals?.Clone(),
                (Vector3[])DeltaTangents?.Clone());
        }

        /// <summary>Materialized normals/tangents for consumers that need non-null arrays.</summary>
        public Vector3[] DeltaNormalsOrZero(int vertexCount) => DeltaNormals ?? new Vector3[vertexCount];
        public Vector3[] DeltaTangentsOrZero(int vertexCount) => DeltaTangents ?? new Vector3[vertexCount];

        public bool IsEmpty(float sqrEpsilon = 1e-12f)
            => IsZero(DeltaVertices, sqrEpsilon) && IsZero(DeltaNormals, sqrEpsilon) && IsZero(DeltaTangents, sqrEpsilon);

        public static bool IsZero(Vector3[] deltas, float sqrEpsilon = 1e-12f)
        {
            if (deltas == null) return true;
            for (int i = 0; i < deltas.Length; i++)
            {
                if (deltas[i].sqrMagnitude > sqrEpsilon)
                    return false;
            }
            return true;
        }

        public static Vector3[] NullIfZero(Vector3[] deltas) => IsZero(deltas) ? null : deltas;
    }
}
