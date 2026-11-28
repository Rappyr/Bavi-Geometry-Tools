using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// One blendshape's offsets, read once, evaluated at any weight the way Unity blends its frames (2.0.107, Docs/38):
    /// one frame scales with the weight; several are blended between the two frames around the weight, from zero up to the
    /// first, and on past the last along the last two. A weight change is then one multiply-add per vertex, with nothing
    /// read from the mesh again.
    /// </summary>
    public sealed class BlendShapeOffsets
    {
        readonly float[] _weights;
        readonly Vector3[][] _frames;

        public int VertexCount => _frames.Length > 0 ? _frames[0].Length : 0;

        /// <summary>Frames as given: their weights in rising order, and each frame's offsets.</summary>
        public BlendShapeOffsets(float[] frameWeights, Vector3[][] frames)
        {
            _weights = frameWeights;
            _frames = frames;
        }

        /// <summary>One frame at weight 100: <paramref name="offsets"/> at full weight.</summary>
        public BlendShapeOffsets(Vector3[] offsets) : this(new[] { 100f }, new[] { offsets }) { }

        /// <summary>
        /// The shape <paramref name="shapeIndex"/> of <paramref name="mesh"/>, its offsets turned by
        /// <paramref name="meshToSpace"/> (directions: no move) and kept for the welded vertices of
        /// <paramref name="weld"/> (each takes its first split vertex's), or for every split vertex when it is null.
        /// </summary>
        public static BlendShapeOffsets Read(Mesh mesh, int shapeIndex, Matrix4x4 meshToSpace, WeldMap weld)
        {
            int n = mesh.vertexCount;
            // A weld made from another version of the mesh (reimported with other vertices) would read the wrong vertices.
            if (weld != null && weld.OriginalToWelded.Length != n) return null;
            int frameCount = mesh.GetBlendShapeFrameCount(shapeIndex);
            var weights = new float[frameCount];
            var frames = new Vector3[frameCount][];
            var deltas = new Vector3[n];
            for (int f = 0; f < frameCount; f++)
            {
                weights[f] = mesh.GetBlendShapeFrameWeight(shapeIndex, f);
                mesh.GetBlendShapeFrameVertices(shapeIndex, f, deltas, null, null);
                int count = weld != null ? weld.WeldedCount : n;
                var frame = new Vector3[count];
                for (int i = 0; i < count; i++)
                    frame[i] = meshToSpace.MultiplyVector(deltas[weld != null ? weld.WeldedToOriginal[i][0] : i]);
                frames[f] = frame;
            }
            return new BlendShapeOffsets(weights, frames);
        }

        /// <summary>
        /// The way back from this shape at <paramref name="weight"/> to 0, as one frame at 100: the last frame × −(weight ÷ its
        /// frame weight), linear as the transfer measures an active shape (Transfer Inverted, 2026-11-21).
        /// </summary>
        public BlendShapeOffsets Inverted(float weight)
        {
            if (_frames.Length == 0) return this;
            Vector3[] last = _frames[_frames.Length - 1];
            float lastWeight = _weights[_weights.Length - 1];
            float scale = lastWeight != 0f ? -weight / lastWeight : 0f;
            var frame = new Vector3[last.Length];
            for (int i = 0; i < last.Length; i++) frame[i] = last[i] * scale;
            return new BlendShapeOffsets(frame);
        }

        /// <summary>The vertices some frame moves (by more than a micrometre): the rest never moves with this shape.</summary>
        public bool[] Moved()
        {
            var moved = new bool[VertexCount];
            foreach (Vector3[] frame in _frames)
                for (int i = 0; i < frame.Length; i++)
                    if (frame[i].sqrMagnitude > 1e-12f) moved[i] = true;
            return moved;
        }

        /// <summary><paramref name="into"/>[i] = <paramref name="rest"/>[i] + the offset at <paramref name="weight"/> (0 to 100).</summary>
        public void Apply(Vector3[] rest, float weight, Vector3[] into)
        {
            int n = rest.Length;
            if (_frames.Length == 0 || weight == 0f)
            {
                System.Array.Copy(rest, into, n);
                return;
            }
            // Which two frames, and how far between them (Unity's blending).
            Vector3[] lo = null, hi = _frames[0];
            float t;
            if (_frames.Length == 1 || weight <= _weights[0])
                t = _weights[0] != 0f ? weight / _weights[0] : 0f;
            else
            {
                int k = 1;
                while (k < _frames.Length - 1 && weight > _weights[k]) k++;
                lo = _frames[k - 1];
                hi = _frames[k];
                float span = _weights[k] - _weights[k - 1];
                t = span != 0f ? (weight - _weights[k - 1]) / span : 1f;
            }
            for (int i = 0; i < n; i++)
            {
                Vector3 offset = lo == null ? hi[i] * t : lo[i] + (hi[i] - lo[i]) * t;
                into[i] = rest[i] + offset;
            }
        }
    }
}
