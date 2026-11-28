using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Turns on Read/Write for an imported mesh so its vertex data can be read in the editor.
    /// Shared by every tool that needs to read mesh data from FBX-imported meshes.
    /// </summary>
    public static class MeshReadWrite
    {
        public static bool TryEnable(Mesh mesh)
        {
            if (mesh == null) return false;
            if (mesh.isReadable) return true;

            string assetPath = AssetDatabase.GetAssetPath(mesh);
            if (string.IsNullOrEmpty(assetPath)) return false;

            var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
            if (importer == null || importer.isReadable) return false;

            Debug.Log($"[Bavi-Geometry] Enabling Read/Write on '{assetPath}'.");
            importer.isReadable = true;
            importer.SaveAndReimport();
            return true;
        }
    }
}
