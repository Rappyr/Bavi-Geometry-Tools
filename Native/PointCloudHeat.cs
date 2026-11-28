using System;
using UnityEngine;

namespace BaviGeometry.Native
{
    /// <summary>
    /// Point-cloud heat solver wrappers around GeometrySolvers.dll. Used by the
    /// PointCloudHeat transfer method (the older, softer method; SurfaceProjection is
    /// the preferred one and lives in <see cref="NativeSolvers"/>).
    /// </summary>
    public static class PointCloudHeat
    {
        /// <summary>
        /// Extend scalar channels from source points to every point of the cloud in one call
        /// (builds and factorizes the solver internally; use <see cref="Solver"/> to reuse it).
        /// Output is column-major: result[channel * pointCount + point].
        /// </summary>
        public static double[] ExtendScalars(Vector3[] allPoints,
            int[] srcIndices, double[] srcValues, int nChannels,
            int nNeighbors = 30, double tCoef = 1.0)
        {
            double[] pts = Flatten(allPoints);

            int result = GeometrySolversNative.GeometrySolvers_PointCloudExtendScalars(
                pts, allPoints.Length,
                srcIndices, srcValues,
                srcIndices.Length, nChannels,
                nNeighbors, tCoef,
                out IntPtr outPtr);

            if (result != 0)
                throw new InvalidOperationException($"GeometrySolvers_PointCloudExtendScalars failed with code {result}");

            return GeometrySolversNative.MarshalAndFreeDoubleArray(outPtr, allPoints.Length * nChannels);
        }

        /// <summary>
        /// Pre-factorized point-cloud heat solver. Build once per point cloud, then call
        /// <see cref="ExtendScalars"/> per shape to reuse the factorization.
        /// </summary>
        public sealed class Solver : IDisposable
        {
            IntPtr _handle;
            public int PointCount { get; }
            public bool IsValid => _handle != IntPtr.Zero;

            public Solver(Vector3[] allPoints, int nNeighbors = 30, double tCoef = 1.0)
            {
                PointCount = allPoints.Length;
                _handle = GeometrySolversNative.GeometrySolvers_CreatePointCloudHeatSolver(
                    Flatten(allPoints), PointCount, nNeighbors, tCoef);
            }

            /// <summary>
            /// Extend <paramref name="srcValues"/> (row-major [nSources*nChannels]) to all points.
            /// Output is column-major: result[channel * PointCount + point].
            /// </summary>
            public double[] ExtendScalars(int[] srcIndices, double[] srcValues, int nChannels)
            {
                if (!IsValid)
                    throw new InvalidOperationException("Point-cloud heat solver handle is invalid (creation failed).");

                int code = GeometrySolversNative.GeometrySolvers_SolvePointCloudExtendScalars(
                    _handle, srcIndices, srcValues, srcIndices.Length, nChannels,
                    out IntPtr outPtr);

                if (code != 0)
                    throw new InvalidOperationException($"GeometrySolvers_SolvePointCloudExtendScalars failed with code {code}");

                return GeometrySolversNative.MarshalAndFreeDoubleArray(outPtr, PointCount * nChannels);
            }

            public void Dispose()
            {
                if (_handle != IntPtr.Zero)
                {
                    GeometrySolversNative.GeometrySolvers_FreePointCloudHeatSolver(_handle);
                    _handle = IntPtr.Zero;
                }
                GC.SuppressFinalize(this);
            }

            ~Solver() { Dispose(); }
        }

        static double[] Flatten(Vector3[] points)
        {
            double[] flat = new double[points.Length * 3];
            for (int i = 0; i < points.Length; i++)
            {
                flat[i * 3 + 0] = points[i].x;
                flat[i * 3 + 1] = points[i].y;
                flat[i * 3 + 2] = points[i].z;
            }
            return flat;
        }
    }
}
