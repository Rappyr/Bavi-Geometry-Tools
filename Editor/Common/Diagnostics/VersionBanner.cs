using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Prints the version line once per editor session and again after a domain reload
    /// when it changes. SessionState prevents repeats for ordinary recompiles.
    /// </summary>
    [InitializeOnLoad]
    internal static class VersionBanner
    {
        const string ShownKey = "BaviGeometry.VersionBanner.LastVersion";

        static VersionBanner()
        {
            EditorApplication.delayCall += () =>
            {
                string version = BaviGeometryVersion.Describe();
                if (SessionState.GetString(ShownKey, "") == version) return;
                SessionState.SetString(ShownKey, version);
                Debug.Log("[Bavi-Geometry] " + version + " | run logs: " + RunLog.RootFolder);
            };
        }
    }
}
