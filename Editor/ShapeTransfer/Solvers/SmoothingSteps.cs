using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// WHAT EACH SMOOTHING STEP MOVED, for a preview (2.1.0; the owner: the viewer should show what was "filled/Inpainted,
    /// Smoothed", as Weight Transfer's does). A run that writes never makes one. It reads the offsets between the steps and
    /// adds up, per welded vertex, how far each step moved it, in metres:
    ///
    /// | Index | Step |
    /// |---|---|
    /// | <see cref="All"/> | Every step together: the offset after the limits less the offset before Limit to |
    /// | <see cref="Spatial"/> | Spatial smoothing |
    /// | <see cref="Far"/> | Smooth far from the source |
    /// | <see cref="Limits"/> | Limit to, Fade far from the source, the centre plane |
    ///
    /// Correct penetration is the viewer's Correction view, apart.
    /// </summary>
    internal sealed class SmoothingSteps
    {
        public const int All = 0, Spatial = 1, Far = 2, Limits = 3, Count = 4;

        readonly Vector3[] _start;
        readonly Vector3[] _before;
        readonly float[][] _moved = new float[Count][];
        readonly bool[] _ran = new bool[Count];

        /// <param name="worldOffsets">The offsets before the first step, in world space.</param>
        public SmoothingSteps(Vector3[] worldOffsets)
        {
            _start = (Vector3[])worldOffsets.Clone();
            _before = (Vector3[])worldOffsets.Clone();
        }

        /// <summary>After a step: how far it moved each vertex (<paramref name="offsets"/> to world by <paramref name="toWorld"/>).</summary>
        public void Mark(int step, Vector3[] offsets, Matrix4x4 toWorld)
        {
            float[] moved = _moved[step] ??= new float[_start.Length];
            _ran[step] = true;
            for (int i = 0; i < offsets.Length; i++)
            {
                Vector3 now = toWorld.MultiplyVector(offsets[i]);
                moved[i] += (now - _before[i]).magnitude;
                _before[i] = now;
            }
        }

        /// <summary>
        /// Per split vertex of <paramref name="weld"/> (its first <paramref name="splitCount"/>), each step's amount times
        /// <paramref name="scale"/> (the delta scale and the shape's multiplier, as the offsets); null for a step that did not run.
        /// </summary>
        public float[][] ToSplit(WeldMap weld, int splitCount, float scale)
        {
            var all = new float[_start.Length];
            for (int i = 0; i < all.Length; i++) all[i] = (_before[i] - _start[i]).magnitude;
            _moved[All] = all;
            _ran[All] = true;
            var split = new float[Count][];
            for (int s = 0; s < Count; s++)
            {
                if (!_ran[s]) continue;
                var a = new float[splitCount];
                for (int v = 0; v < splitCount; v++) a[v] = _moved[s][weld.OriginalToWelded[v]] * Mathf.Abs(scale);
                split[s] = a;
            }
            return split;
        }
    }
}
