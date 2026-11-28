using System;
using UnityEditor.PackageManager;
using UnityEngine;
using BaviGeometry.Native;

namespace BaviGeometry.Common
{
    /// <summary>
    /// The version of this package and of the native DLL, for log headers and the Console.
    /// The package version is read from package.json (the one place it is set). The native
    /// version is what the DLL itself reports, so a mismatch between the two is visible.
    /// </summary>
    public static class BaviGeometryVersion
    {
        public const string PackageName = "com.bavi.geometry";

        static string _package;

        /// <summary>The package version from package.json, for example "2.0.0".</summary>
        public static string Package => _package ??= ReadPackageVersion();

        /// <summary>The native DLL's version as it reports it, or "unavailable".</summary>
        public static string Native => NativeSolvers.IsAvailable ? NativeSolvers.Version : "unavailable";

        /// <summary>One line with everything: package, DLL (with build stamp), Unity. Every run log header starts with it.</summary>
        public static string Describe()
        {
            string native = NativeSolvers.IsAvailable
                ? NativeSolvers.Version + (string.IsNullOrEmpty(NativeSolvers.BuildStamp) ? "" : " (built " + NativeSolvers.BuildStamp + ")")
                : "unavailable";
            return "Bavi-Geometry " + Package + " | GeometrySolvers.dll " + native + " | Unity " + Application.unityVersion;
        }

        static string ReadPackageVersion()
        {
            try
            {
                PackageInfo info = PackageInfo.FindForAssembly(typeof(BaviGeometryVersion).Assembly);
                if (info != null && !string.IsNullOrEmpty(info.version)) return info.version;
            }
            catch (Exception)
            {
                // Fall through: an unknown version is better than an exception in a log header.
            }
            return "unknown";
        }
    }
}
