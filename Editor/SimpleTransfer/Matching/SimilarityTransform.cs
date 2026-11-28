using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// Uniform scale, then rotation, then offset. The matcher uses it to carry target positions
    /// into source space (<see cref="Apply"/>) and source deltas back into target space
    /// (<see cref="InverseRotate"/>).
    /// </summary>
    public struct SimilarityTransform
    {
        public Quaternion Rotation;
        public float Scale;
        public Vector3 Offset;

        public static SimilarityTransform Identity => new SimilarityTransform
        {
            Rotation = Quaternion.identity, Scale = 1f, Offset = Vector3.zero
        };

        public Vector3 Apply(Vector3 point) => Rotation * (point * Scale) + Offset;

        public Vector3 Rotate(Vector3 direction) => Rotation * direction;

        public Vector3 InverseApply(Vector3 point) =>
            Scale != 0f ? (Quaternion.Inverse(Rotation) * (point - Offset)) / Scale : point;

        public Vector3 InverseRotate(Vector3 direction) => Quaternion.Inverse(Rotation) * direction;

        public float AngleDegrees => Quaternion.Angle(Quaternion.identity, Rotation);

        static Quaternion[] _rightAngles;

        /// <summary>The 24 rotations that map the axes onto the axes (a model imported turned by 90° steps).</summary>
        public static Quaternion[] RightAngles
        {
            get
            {
                if (_rightAngles != null) return _rightAngles;
                var list = new System.Collections.Generic.List<Quaternion>();
                for (int x = 0; x < 4; x++)
                    for (int y = 0; y < 4; y++)
                        for (int z = 0; z < 4; z++)
                        {
                            var q = Quaternion.Euler(x * 90f, y * 90f, z * 90f);
                            bool known = false;
                            foreach (var other in list) if (Quaternion.Angle(q, other) < 1f) { known = true; break; }
                            if (!known) list.Add(q);
                        }
                return _rightAngles = list.ToArray();
            }
        }

        /// <summary>
        /// The nearest right-angle rotation when <paramref name="rotation"/> is within
        /// <paramref name="maxDegrees"/> of one, else the rotation itself. A refit leaves a small
        /// fitted turn that is not real; an import turned by 90° should turn by exactly 90°.
        /// </summary>
        public static Quaternion SnapToRightAngle(Quaternion rotation, float maxDegrees)
        {
            Quaternion best = rotation;
            float bestAngle = maxDegrees;
            foreach (var q in RightAngles)
            {
                float angle = Quaternion.Angle(rotation, q);
                if (angle <= bestAngle) { bestAngle = angle; best = q; }
            }
            return best;
        }

        public Matrix4x4 ToMatrix() => Matrix4x4.TRS(Offset, Rotation, Vector3.one * Scale);

        public override string ToString() =>
            $"scale {Scale:0.####}, rotation {AngleDegrees:0.##}°, offset ({Offset.x:0.####}, {Offset.y:0.####}, {Offset.z:0.####})";
    }
}
