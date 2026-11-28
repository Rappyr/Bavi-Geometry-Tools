using System.Globalization;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Size numbers for a per-vertex delta array: how many vertices moved, how far at most,
    /// how far on average, and in which net direction. The transfer run logs put these in
    /// their Summary so two runs, or two versions of a tool, can be compared without opening
    /// Unity.
    /// </summary>
    public readonly struct DeltaStatistics
    {
        public const float DefaultThreshold = 1e-6f;

        /// <summary>Vertices in the array.</summary>
        public readonly int Count;
        /// <summary>Vertices whose delta is longer than the threshold.</summary>
        public readonly int Moved;
        /// <summary>Longest delta.</summary>
        public readonly float Max;
        /// <summary>Mean length over the moved vertices. 0 when nothing moved.</summary>
        public readonly float Mean;
        /// <summary>Root mean square length over every vertex.</summary>
        public readonly float Rms;
        /// <summary>Mean of the moved deltas: the net direction of the shape.</summary>
        public readonly Vector3 Centroid;

        DeltaStatistics(int count, int moved, float max, float mean, float rms, Vector3 centroid)
        {
            Count = count;
            Moved = moved;
            Max = max;
            Mean = mean;
            Rms = rms;
            Centroid = centroid;
        }

        public static DeltaStatistics Of(Vector3[] deltas, float threshold = DefaultThreshold)
        {
            if (deltas == null || deltas.Length == 0)
                return new DeltaStatistics(0, 0, 0f, 0f, 0f, Vector3.zero);

            int moved = 0;
            double sumMoved = 0, sumSquares = 0;
            float max = 0f;
            Vector3 centroid = Vector3.zero;
            for (int i = 0; i < deltas.Length; i++)
            {
                float length = deltas[i].magnitude;
                sumSquares += (double)length * length;
                if (length > max) max = length;
                if (length > threshold)
                {
                    moved++;
                    sumMoved += length;
                    centroid += deltas[i];
                }
            }
            float mean = moved > 0 ? (float)(sumMoved / moved) : 0f;
            float rms = (float)System.Math.Sqrt(sumSquares / deltas.Length);
            if (moved > 0) centroid /= moved;
            return new DeltaStatistics(deltas.Length, moved, max, mean, rms, centroid);
        }

        public string MaxText => Max.ToString("G5", CultureInfo.InvariantCulture);
        public string MeanText => Mean.ToString("G5", CultureInfo.InvariantCulture);
        public string RmsText => Rms.ToString("G5", CultureInfo.InvariantCulture);
        public string CentroidText =>
            "(" + Centroid.x.ToString("G4", CultureInfo.InvariantCulture) + ", "
                + Centroid.y.ToString("G4", CultureInfo.InvariantCulture) + ", "
                + Centroid.z.ToString("G4", CultureInfo.InvariantCulture) + ")";

        public override string ToString() =>
            "moved=" + Moved + "/" + Count + " max=" + MaxText + " mean=" + MeanText + " rms=" + RmsText;
    }
}
