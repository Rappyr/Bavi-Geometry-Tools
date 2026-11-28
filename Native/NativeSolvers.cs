using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace BaviGeometry.Native
{
    /// <summary>
    /// The managed face of GeometrySolvers.dll for the surface-projection pipeline:
    /// closest-point queries, the tufted mesh Laplacian, the harmonic and soft biharmonic
    /// solvers, and ray-mesh occlusion. Handles marshalling and frees every buffer the
    /// DLL returns.
    ///
    /// Always check <see cref="IsAvailable"/> first. When the DLL is missing or does not
    /// match this build (function names changed), it is false and callers must use their
    /// managed fallback.
    /// </summary>
    public static class NativeSolvers
    {
        public static bool IsAvailable { get; private set; }

        /// <summary>Microsoft's permanent link to the latest VC++ 2015-2022 x64 runtime installer, which the DLL needs.</summary>
        public const string VcRedistUrl = "https://aka.ms/vs/17/release/vc_redist.x64.exe";

        /// <summary>Why <see cref="IsAvailable"/> is false, for log messages. Null when available.</summary>
        public static string UnavailableReason { get; private set; }

        /// <summary>The DLL's own version ("2.0.0"), or a short explanation when it cannot be read.</summary>
        public static string Version { get; private set; } = "unavailable";

        /// <summary>Compiler date and time of the loaded DLL. Empty when unknown.</summary>
        public static string BuildStamp { get; private set; } = "";

        static NativeSolvers()
        {
            try
            {
                // Probe the DLL with a harmless call.
                GeometrySolversNative.GeometrySolvers_Free(IntPtr.Zero);
                IsAvailable = true;
                ReadVersion();
            }
            catch (DllNotFoundException)
            {
                // Windows reports a missing dependency the same way as a missing file. The usual cause
                // on a user's machine is the VC++ runtime (MSVCP140, VCOMP140), which Unity does not ship.
                IsAvailable = false;
                UnavailableReason = "Windows could not load GeometrySolvers.dll (Plugins/x86_64). Install the Microsoft Visual C++ "
                    + "2015-2022 Redistributable (x64), " + VcRedistUrl + ", and restart Unity. If that does not help, reinstall "
                    + "the package. It runs on 64-bit Windows only.";
            }
            catch (EntryPointNotFoundException)
            {
                IsAvailable = false;
                UnavailableReason = "GeometrySolvers.dll is out of date (exported function names do not match). Reinstall the package, "
                    + "or rebuild the DLL with tools/build-native.ps1, and restart Unity.";
            }
            catch (Exception e)
            {
                IsAvailable = false;
                UnavailableReason = "GeometrySolvers.dll could not be loaded: " + e.Message;
            }

            if (!IsAvailable)
                Debug.LogError("[Bavi-Geometry] Native solvers unavailable. " + UnavailableReason
                    + " Until then Advanced Shape Transfer and Weight Transfer do not run.");
        }

        /// <summary>Ask the DLL for its version; an older DLL without the export still counts as available.</summary>
        static void ReadVersion()
        {
            try
            {
                Version = Marshal.PtrToStringAnsi(GeometrySolversNative.GeometrySolvers_Version()) ?? "unknown";
                BuildStamp = Marshal.PtrToStringAnsi(GeometrySolversNative.GeometrySolvers_BuildStamp()) ?? "";
            }
            catch (EntryPointNotFoundException)
            {
                Version = "unknown (DLL predates the version export; rebuild with tools/build-native.ps1)";
                BuildStamp = "";
            }
            catch (Exception e)
            {
                Version = "unknown (" + e.Message + ")";
                BuildStamp = "";
            }
        }

        /// <summary>COO sparse matrix data as returned by <see cref="ComputeMeshLaplacian"/>.</summary>
        public struct CachedLaplacian
        {
            public int[] Rows, Cols;
            public double[] Vals;
            public int Nnz, N;
        }

        // ── Closest point on mesh ──

        /// <summary>
        /// For each query point, find the closest point on a triangle mesh surface.
        /// Returns squared distances, face indices, and barycentric coordinates.
        /// </summary>
        public static bool ClosestPointOnMesh(
            double[] queryPoints, int numQueries,
            double[] meshVerts, int numMeshVerts,
            int[] meshFaces, int numFaces,
            out double[] sqrDistances,
            out int[] faceIndices,
            out double[] baryCoords)
        {
            sqrDistances = null;
            faceIndices = null;
            baryCoords = null;
            if (!IsAvailable) return false;

            int result = GeometrySolversNative.GeometrySolvers_ClosestPointOnMesh(
                queryPoints, numQueries,
                meshVerts, numMeshVerts,
                meshFaces, numFaces,
                out IntPtr sqrDistPtr, out IntPtr faceIdxPtr, out IntPtr baryPtr);

            if (result != 0)
            {
                Debug.LogError($"[Bavi-Geometry] GeometrySolvers_ClosestPointOnMesh failed: {result}");
                return false;
            }

            sqrDistances = GeometrySolversNative.MarshalAndFreeDoubleArray(sqrDistPtr, numQueries);
            faceIndices = GeometrySolversNative.MarshalAndFreeIntArray(faceIdxPtr, numQueries);
            baryCoords = GeometrySolversNative.MarshalAndFreeDoubleArray(baryPtr, numQueries * 3);
            return true;
        }

        // ── Mesh Laplacian ──

        /// <summary>Compute the tufted Laplacian of a triangle mesh. Returns managed COO data.</summary>
        public static bool ComputeMeshLaplacian(
            double[] vertices, int numVerts,
            int[] triangles, int numTris,
            out CachedLaplacian L)
        {
            L = default;
            if (!IsAvailable) return false;

            int result = GeometrySolversNative.GeometrySolvers_MeshLaplacian(
                vertices, numVerts,
                triangles, numTris,
                1e-5, // mollifyFactor
                out IntPtr rowsLPtr, out IntPtr colsLPtr, out IntPtr valsLPtr, out int nnzL,
                out IntPtr rowsMPtr, out IntPtr colsMPtr, out IntPtr valsMPtr, out int nnzM,
                out int N);

            if (result != 0)
            {
                Debug.LogError($"[Bavi-Geometry] GeometrySolvers_MeshLaplacian failed: {result}");
                return false;
            }

            L = new CachedLaplacian
            {
                Rows = GeometrySolversNative.MarshalAndFreeIntArray(rowsLPtr, nnzL),
                Cols = GeometrySolversNative.MarshalAndFreeIntArray(colsLPtr, nnzL),
                Vals = GeometrySolversNative.MarshalAndFreeDoubleArray(valsLPtr, nnzL),
                Nnz = nnzL,
                N = N
            };

            // The mass matrix is not used by the solvers; release it.
            GeometrySolversNative.GeometrySolvers_Free(rowsMPtr);
            GeometrySolversNative.GeometrySolvers_Free(colsMPtr);
            GeometrySolversNative.GeometrySolvers_Free(valsMPtr);

            return true;
        }

        // ── Constrained harmonic solver ──

        /// <summary>
        /// Create a pre-factored harmonic solver. Factorizes the Laplacian submatrix once;
        /// subsequent <see cref="SolveHarmonic"/> calls are back-substitution only.
        /// Free the handle with <see cref="FreeHarmonicSolver"/>.
        /// </summary>
        public static IntPtr CreateHarmonicSolver(CachedLaplacian L, int[] knownIndices)
        {
            if (!IsAvailable || L.Rows == null) return IntPtr.Zero;

            return GeometrySolversNative.GeometrySolvers_CreateHarmonicSolver(
                L.Rows, L.Cols, L.Vals, L.Nnz, L.N,
                knownIndices, knownIndices.Length);
        }

        /// <summary>
        /// Solve the constrained harmonic system. Known values must be in the same order as
        /// the knownIndices given at creation time.
        /// </summary>
        public static bool SolveHarmonic(
            IntPtr solver,
            double[] knownX, double[] knownY, double[] knownZ,
            int numTotalVertices,
            out Vector3[] result)
        {
            result = null;
            if (solver == IntPtr.Zero) return false;

            int code = GeometrySolversNative.GeometrySolvers_SolveHarmonic(
                solver, knownX, knownY, knownZ,
                out IntPtr outXPtr, out IntPtr outYPtr, out IntPtr outZPtr);

            if (code != 0)
            {
                Debug.LogError($"[Bavi-Geometry] GeometrySolvers_SolveHarmonic failed: {code}");
                return false;
            }

            result = Combine(outXPtr, outYPtr, outZPtr, numTotalVertices);
            return true;
        }

        public static void FreeHarmonicSolver(IntPtr solver)
        {
            if (solver != IntPtr.Zero)
                GeometrySolversNative.GeometrySolvers_FreeHarmonicSolver(solver);
        }

        // ── Soft biharmonic solver ──

        /// <summary>
        /// Create a pre-factored soft biharmonic solver: factorizes (L² + Λ + εI) once.
        /// Free the handle with <see cref="FreeSoftBiharmonicSolver"/>.
        /// </summary>
        public static IntPtr CreateSoftBiharmonicSolver(CachedLaplacian L, double[] lambdas)
        {
            if (!IsAvailable || L.Rows == null || lambdas == null) return IntPtr.Zero;

            return GeometrySolversNative.GeometrySolvers_CreateSoftBiharmonicSolver(
                L.Rows, L.Cols, L.Vals, L.Nnz, L.N, lambdas);
        }

        /// <summary>
        /// Solve (L² + Λ)x = Λp for projected displacements. Every vertex gets a result:
        /// well-matched vertices are pulled to their projection, the rest are smoothly
        /// extrapolated by the biharmonic energy.
        /// </summary>
        public static bool SolveSoftBiharmonic(
            IntPtr solver,
            double[] projX, double[] projY, double[] projZ,
            int numTotalVertices,
            out Vector3[] result)
        {
            result = null;
            if (solver == IntPtr.Zero) return false;

            int code = GeometrySolversNative.GeometrySolvers_SolveSoftBiharmonic(
                solver, projX, projY, projZ,
                out IntPtr outXPtr, out IntPtr outYPtr, out IntPtr outZPtr);

            if (code != 0)
            {
                Debug.LogError($"[Bavi-Geometry] GeometrySolvers_SolveSoftBiharmonic failed: {code}");
                return false;
            }

            result = Combine(outXPtr, outYPtr, outZPtr, numTotalVertices);
            return true;
        }

        public static void FreeSoftBiharmonicSolver(IntPtr solver)
        {
            if (solver != IntPtr.Zero)
                GeometrySolversNative.GeometrySolvers_FreeSoftBiharmonicSolver(solver);
        }

        // ── Ray-mesh occlusion ──

        /// <summary>
        /// For each (origin, closestPoint) pair, test whether the line of sight is blocked by
        /// mesh geometry in between. occluded[i] is 1 when blocked, 0 when visible.
        /// </summary>
        public static bool RayMeshOcclusion(
            double[] origins, double[] closestPoints,
            double[] meshVerts, int numMeshVerts,
            int[] meshFaces, int numFaces,
            int N, double tolerance,
            out int[] occluded)
        {
            occluded = new int[N];
            if (!IsAvailable) return false;

            int code = GeometrySolversNative.GeometrySolvers_RayMeshOcclusion(
                origins, closestPoints,
                meshVerts, numMeshVerts,
                meshFaces, numFaces,
                N, tolerance, occluded);

            if (code != 0)
            {
                Debug.LogError($"[Bavi-Geometry] GeometrySolvers_RayMeshOcclusion failed: {code}");
                return false;
            }

            return true;
        }

        /// <summary>
        /// Brute-force reference version of <see cref="RayMeshOcclusion"/> (linear over
        /// triangles). Only for verifying the BVH variant; slow on real meshes.
        /// </summary>
        public static bool RayMeshOcclusionBruteForce(
            double[] origins, double[] closestPoints,
            double[] meshVerts, int numMeshVerts,
            int[] meshFaces, int numFaces,
            int N, double tolerance,
            out int[] occluded)
        {
            occluded = new int[N];
            if (!IsAvailable) return false;

            int code = GeometrySolversNative.GeometrySolvers_RayMeshOcclusionBruteForce(
                origins, closestPoints,
                meshVerts, numMeshVerts,
                meshFaces, numFaces,
                N, tolerance, occluded);

            if (code != 0)
            {
                Debug.LogError($"[Bavi-Geometry] GeometrySolvers_RayMeshOcclusionBruteForce failed: {code}");
                return false;
            }

            return true;
        }

        static Vector3[] Combine(IntPtr xPtr, IntPtr yPtr, IntPtr zPtr, int count)
        {
            var rx = GeometrySolversNative.MarshalAndFreeDoubleArray(xPtr, count);
            var ry = GeometrySolversNative.MarshalAndFreeDoubleArray(yPtr, count);
            var rz = GeometrySolversNative.MarshalAndFreeDoubleArray(zPtr, count);

            var result = new Vector3[count];
            for (int i = 0; i < count; i++)
                result[i] = new Vector3((float)rx[i], (float)ry[i], (float)rz[i]);
            return result;
        }
    }
}
