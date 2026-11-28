namespace BaviGeometry.ShapeTransfer
{
#if UNITY_EDITOR && VRC_SDK_VRCSDK3
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.SDKBase.Editor.BuildPipeline;
using BaviGeometry;
using BaviGeometry.Common;

/// <summary>
/// VRChat build hook that automatically transfers blendshapes before upload/playmode.
/// Finds all ShapeTransferComponent instances on the avatar and executes transfers
/// using in-memory meshes (no asset files created on disk).
///
/// Pipeline order:
///   MeshReadWritePreprocessor    (-25000) — ensures FBX Read/Write before cloning
///   NDMF / Modular Avatar        (-11000) — mesh retargeting ("RETARGETED__" clones)
///   ShapeTransferBuildHook  (-10500) ← this hook (after MA retarget, before VRCFury)
///   VRCFury                      (-10000) — toggles/animations reference our new blendshapes
///   NDMF Optimize                (-1025)
///   VariantBuildHook             (-1000)
///
/// It never stalls or stops an upload (2.0.97; the owner: "doesn't stall on bad geometry on build"). Each target mesh
/// has a time limit (<see cref="TransferRequest.TargetTimeLimitSeconds"/>); a mesh that fails or runs past it gets no
/// transferred shapes and the next one runs; a progress bar names the mesh and its Cancel skips the rest. Until 2.0.97
/// a failed group returned false, which stopped the whole upload. What was skipped is listed in one warning at the end.
/// </summary>
public class ShapeTransferBuildHook : IVRCSDKPreprocessAvatarCallback
{
    public int callbackOrder => -10500;

    const string ProgressTitle = "Advanced Shape Transfer (upload)";

    public bool OnPreprocessAvatar(GameObject avatarGameObject)
    {
        var components = avatarGameObject.GetComponentsInChildren<ShapeTransferComponent>(true);

        if (components == null || components.Length == 0)
            return true;

        // The run itself is ComponentUpload's (tests run it without the SDK).
        List<string> skipped;
        try
        {
            skipped = ComponentUpload.Run(avatarGameObject, components,
                (label, done) => EditorUtility.DisplayCancelableProgressBar(ProgressTitle, label, done));
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }

        if (skipped.Count > 0)
            Debug.LogWarning("[Shape Transfer] The upload goes on, but these got no transferred shapes:\n- " + string.Join("\n- ", skipped));

        foreach (var component in components)
        {
            Object.DestroyImmediate(component);
        }

        return true;
    }
}
#endif
}
