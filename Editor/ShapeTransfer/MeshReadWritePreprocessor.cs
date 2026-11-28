namespace BaviGeometry.ShapeTransfer
{
#if UNITY_EDITOR && VRC_SDK_VRCSDK3
using BaviGeometry.Common;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.SDKBase.Editor.BuildPipeline;
using BaviGeometry;

/// <summary>
/// Early VRChat build hook that ensures all mesh assets on the avatar have Read/Write
/// enabled before other tools (NDMF/Modular Avatar/VRCFury) process the avatar.
///
/// Pipeline order:
///   MeshReadWritePreprocessor    (-25000)  ← fixes FBX import settings
///   NDMF / Modular Avatar        (-11000)  ← mesh retargeting creates readable clones
///   ShapeTransferBuildHook  (-10500)  ← blendshape transfer on readable meshes
///   VRCFury                      (-10000)  ← toggles/animations reference new blendshapes
///   NDMF Optimize                (-1025)
///   VariantBuildHook             (-1000)
/// </summary>
public class MeshReadWritePreprocessor : IVRCSDKPreprocessAvatarCallback
{
    public int callbackOrder => -25000;

    public bool OnPreprocessAvatar(GameObject avatarGameObject)
    {
        var components = avatarGameObject.GetComponentsInChildren<ShapeTransferComponent>(true);
        if (components == null || components.Length == 0)
            return true;

        var renderers = avatarGameObject.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var assetPathsToFix = new HashSet<string>();

        foreach (var renderer in renderers)
        {
            Mesh mesh = renderer.sharedMesh;
            if (mesh == null || mesh.isReadable)
                continue;

            if (!AssetDatabase.Contains(mesh))
                continue;

            string assetPath = AssetDatabase.GetAssetPath(mesh);
            if (string.IsNullOrEmpty(assetPath))
                continue;

            var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
            if (importer == null || importer.isReadable)
                continue;

            assetPathsToFix.Add(assetPath);
        }

        if (assetPathsToFix.Count == 0)
            return true;

        Debug.Log($"[Shape Transfer] Enabling Read/Write on {assetPathsToFix.Count} " +
                  $"model asset(s) so meshes are readable after retargeting…");

        try
        {
            AssetDatabase.StartAssetEditing();

            foreach (string path in assetPathsToFix)
            {
                var importer = AssetImporter.GetAtPath(path) as ModelImporter;
                if (importer == null) continue;

                importer.isReadable = true;
                importer.SaveAndReimport();
                BaviLog.Detail($"[Shape Transfer]   Read/Write enabled: {path}");
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
        }

        return true;
    }
}
#endif
}
