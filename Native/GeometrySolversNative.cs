using System;
using System.Runtime.InteropServices;

namespace BaviGeometry.Native
{
    /// <summary>
    /// Raw P/Invoke declarations for GeometrySolvers.dll. One declaration per exported
    /// C function, same name, same argument order. Nothing else lives here.
    ///
    /// Rules:
    ///  - Every pointer the DLL returns was allocated by the DLL and must be released
    ///    with <see cref="GeometrySolvers_Free"/> (the Marshal helpers below do that).
    ///  - Never call these directly from tool code; go through <see cref="NativeSolvers"/>.
    ///
    /// The C side is NativePlugins/GeometrySolvers/src/geometry_solvers_api.cpp.
    /// If you add or rename a function there, mirror it here and rebuild with
    /// tools/build-native.ps1.
    /// </summary>
    internal static class GeometrySolversNative
    {
        const string DllName = "GeometrySolvers";

        // ── Version (static strings inside the DLL: read with Marshal.PtrToStringAnsi, never free) ──

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr GeometrySolvers_Version();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr GeometrySolvers_BuildStamp();

        // ── Tufted mesh Laplacian (COO output) ──

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GeometrySolvers_MeshLaplacian(
            double[] verts, int nVerts,
            int[] faces, int nFaces,
            double mollifyFactor,
            out IntPtr outRowsL, out IntPtr outColsL, out IntPtr outValsL, out int outNnzL,
            out IntPtr outRowsM, out IntPtr outColsM, out IntPtr outValsM, out int outNnzM,
            out int outN);

        // ── Point-cloud heat solver: one-shot ──

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GeometrySolvers_PointCloudExtendScalars(
            double[] points, int nPoints,
            int[] srcIndices, double[] srcValues,
            int nSources, int nChannels,
            int nNeighbors, double tCoef,
            out IntPtr outResult);

        // ── Point-cloud heat solver: factorize once, solve many ──

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr GeometrySolvers_CreatePointCloudHeatSolver(
            double[] points, int nPoints,
            int nNeighbors, double tCoef);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GeometrySolvers_SolvePointCloudExtendScalars(
            IntPtr solverHandle,
            int[] srcIndices, double[] srcValues,
            int nSources, int nChannels,
            out IntPtr outResult);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void GeometrySolvers_FreePointCloudHeatSolver(IntPtr solverHandle);

        // ── Closest point on mesh (AABB BVH) ──

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GeometrySolvers_ClosestPointOnMesh(
            double[] queryPoints, int numQueries,
            double[] meshVerts, int numMeshVerts,
            int[] meshFaces, int numFaces,
            out IntPtr outSqrDist, out IntPtr outFaceIdx, out IntPtr outBary);

        // ── Constrained harmonic solver ──

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr GeometrySolvers_CreateHarmonicSolver(
            int[] rowsL, int[] colsL, double[] valsL, int nnzL, int N,
            int[] knownIndices, int numKnown);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GeometrySolvers_SolveHarmonic(
            IntPtr solver,
            double[] knownX, double[] knownY, double[] knownZ,
            out IntPtr outX, out IntPtr outY, out IntPtr outZ);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void GeometrySolvers_FreeHarmonicSolver(IntPtr solver);

        // ── Soft biharmonic solver ──

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr GeometrySolvers_CreateSoftBiharmonicSolver(
            int[] cooRows, int[] cooCols, double[] cooVals,
            int nnz, int N,
            double[] lambdas);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GeometrySolvers_SolveSoftBiharmonic(
            IntPtr solverHandle,
            double[] projX, double[] projY, double[] projZ,
            out IntPtr outX, out IntPtr outY, out IntPtr outZ);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void GeometrySolvers_FreeSoftBiharmonicSolver(IntPtr solverHandle);

        // ── Ray-mesh occlusion ──

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GeometrySolvers_RayMeshOcclusion(
            double[] origins, double[] closestPoints,
            double[] meshVerts, int numMeshVerts,
            int[] meshFaces, int numFaces,
            int N, double tolerance,
            [In, Out] int[] outOccluded);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GeometrySolvers_RayMeshOcclusionBruteForce(
            double[] origins, double[] closestPoints,
            double[] meshVerts, int numMeshVerts,
            int[] meshFaces, int numFaces,
            int N, double tolerance,
            [In, Out] int[] outOccluded);

        // ── Memory ──

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void GeometrySolvers_Free(IntPtr ptr);

        public static int[] MarshalAndFreeIntArray(IntPtr ptr, int length)
        {
            if (ptr == IntPtr.Zero || length <= 0) return Array.Empty<int>();
            int[] result = new int[length];
            Marshal.Copy(ptr, result, 0, length);
            GeometrySolvers_Free(ptr);
            return result;
        }

        public static double[] MarshalAndFreeDoubleArray(IntPtr ptr, int length)
        {
            if (ptr == IntPtr.Zero || length <= 0) return Array.Empty<double>();
            double[] result = new double[length];
            Marshal.Copy(ptr, result, 0, length);
            GeometrySolvers_Free(ptr);
            return result;
        }
    }
}
