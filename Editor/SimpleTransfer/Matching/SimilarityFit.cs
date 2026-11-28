using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// Fits a <see cref="SimilarityTransform"/> that carries one point set onto another, using
    /// Horn's closed-form quaternion method (no iteration, no reflection).
    /// </summary>
    public static class SimilarityFit
    {
        /// <summary>Finds <c>T</c> with <c>to[i] ≈ T.Apply(from[i])</c>. Needs at least three points.</summary>
        public static SimilarityTransform Fit(IReadOnlyList<Vector3> from, IReadOnlyList<Vector3> to)
        {
            int n = Math.Min(from.Count, to.Count);
            if (n == 0) return SimilarityTransform.Identity;
            double fx = 0, fy = 0, fz = 0, tx = 0, ty = 0, tz = 0;
            for (int i = 0; i < n; i++)
            {
                fx += from[i].x; fy += from[i].y; fz += from[i].z;
                tx += to[i].x; ty += to[i].y; tz += to[i].z;
            }
            fx /= n; fy /= n; fz /= n; tx /= n; ty /= n; tz /= n;
            var fromCentre = new Vector3((float)fx, (float)fy, (float)fz);
            var toCentre = new Vector3((float)tx, (float)ty, (float)tz);
            if (n < 3)
                return new SimilarityTransform { Rotation = Quaternion.identity, Scale = 1f, Offset = toCentre - fromCentre };

            double sxx = 0, sxy = 0, sxz = 0, syx = 0, syy = 0, syz = 0, szx = 0, szy = 0, szz = 0, spread = 0;
            for (int i = 0; i < n; i++)
            {
                double ax = from[i].x - fx, ay = from[i].y - fy, az = from[i].z - fz;
                double bx = to[i].x - tx, by = to[i].y - ty, bz = to[i].z - tz;
                sxx += ax * bx; sxy += ax * by; sxz += ax * bz;
                syx += ay * bx; syy += ay * by; syz += ay * bz;
                szx += az * bx; szy += az * by; szz += az * bz;
                spread += ax * ax + ay * ay + az * az;
            }
            if (spread <= 0)
                return new SimilarityTransform { Rotation = Quaternion.identity, Scale = 1f, Offset = toCentre - fromCentre };

            var m = new double[4, 4];
            m[0, 0] = sxx + syy + szz; m[0, 1] = syz - szy; m[0, 2] = szx - sxz; m[0, 3] = sxy - syx;
            m[1, 1] = sxx - syy - szz; m[1, 2] = sxy + syx; m[1, 3] = szx + sxz;
            m[2, 2] = -sxx + syy - szz; m[2, 3] = syz + szy;
            m[3, 3] = -sxx - syy + szz;
            for (int i = 0; i < 4; i++) for (int j = 0; j < i; j++) m[i, j] = m[j, i];
            LargestEigenvector(m, out double w, out double x, out double y, out double z);
            var rotation = new Quaternion((float)x, (float)y, (float)z, (float)w).normalized;

            double along = 0;
            for (int i = 0; i < n; i++)
            {
                Vector3 turned = rotation * new Vector3((float)(from[i].x - fx), (float)(from[i].y - fy), (float)(from[i].z - fz));
                along += turned.x * (to[i].x - tx) + turned.y * (to[i].y - ty) + turned.z * (to[i].z - tz);
            }
            float scale = (float)(along / spread);
            if (!(scale > 1e-9f)) scale = 1f;
            return new SimilarityTransform
            {
                Rotation = rotation, Scale = scale, Offset = toCentre - rotation * (fromCentre * scale)
            };
        }

        /// <summary>
        /// Fits, drops the pairs with the largest remaining distance, and fits again. Pairs that
        /// moved more than the rest (a refitted sleeve, a wrong guess) then do not tilt the result.
        /// </summary>
        public static SimilarityTransform FitTrimmed(IReadOnlyList<Vector3> from, IReadOnlyList<Vector3> to,
            float keep = 0.8f, int rounds = 2)
        {
            var fit = Fit(from, to);
            int n = Math.Min(from.Count, to.Count);
            if (n < 10) return fit;
            var residual = new float[n];
            for (int round = 0; round < rounds; round++)
            {
                for (int i = 0; i < n; i++) residual[i] = (fit.Apply(from[i]) - to[i]).sqrMagnitude;
                var sorted = (float[])residual.Clone();
                Array.Sort(sorted);
                float cut = sorted[Mathf.Clamp((int)(n * keep), 0, n - 1)];
                var a = new List<Vector3>(n);
                var b = new List<Vector3>(n);
                for (int i = 0; i < n; i++)
                    if (residual[i] <= cut) { a.Add(from[i]); b.Add(to[i]); }
                if (a.Count < 3) break;
                fit = Fit(a, b);
            }
            return fit;
        }

        // Cyclic Jacobi on a symmetric 4x4 matrix; returns the eigenvector of the largest eigenvalue.
        static void LargestEigenvector(double[,] a, out double w, out double x, out double y, out double z)
        {
            var v = new double[4, 4];
            for (int i = 0; i < 4; i++) v[i, i] = 1;
            for (int sweep = 0; sweep < 60; sweep++)
            {
                double off = 0;
                for (int p = 0; p < 4; p++) for (int q = p + 1; q < 4; q++) off += Math.Abs(a[p, q]);
                if (off < 1e-14) break;
                for (int p = 0; p < 4; p++)
                    for (int q = p + 1; q < 4; q++)
                    {
                        if (Math.Abs(a[p, q]) < 1e-20) continue;
                        double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                        double t = (theta >= 0 ? 1 : -1) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                        double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                        for (int k = 0; k < 4; k++)
                        {
                            double kp = a[k, p], kq = a[k, q];
                            a[k, p] = c * kp - s * kq; a[k, q] = s * kp + c * kq;
                        }
                        for (int k = 0; k < 4; k++)
                        {
                            double pk = a[p, k], qk = a[q, k];
                            a[p, k] = c * pk - s * qk; a[q, k] = s * pk + c * qk;
                        }
                        for (int k = 0; k < 4; k++)
                        {
                            double kp = v[k, p], kq = v[k, q];
                            v[k, p] = c * kp - s * kq; v[k, q] = s * kp + c * kq;
                        }
                    }
            }
            int best = 0;
            for (int i = 1; i < 4; i++) if (a[i, i] > a[best, best]) best = i;
            w = v[0, best]; x = v[1, best]; y = v[2, best]; z = v[3, best];
        }
    }
}
