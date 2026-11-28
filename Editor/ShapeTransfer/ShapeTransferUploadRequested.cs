namespace BaviGeometry.ShapeTransfer
{
#if UNITY_EDITOR && VRC_SDK_VRCSDK3
using VRC.SDKBase.Editor.BuildPipeline;

/// <summary>
/// Runs when an upload is asked for, before the SDK copies the avatar (2.1.0, a test). It records each Advanced Shape
/// Transfer component's outfits (<see cref="OutfitMesh.RecordBeforeTheUploadsCopy"/>): the copy is no prefab instance, and
/// without the record Outfit as one mesh joined every mesh under a plain "Clothes" object into one outfit at upload. And each
/// group's Active shapes from the scene (<see cref="ActiveShapesRecord"/>): Modular Avatar sets every outfit's Shape Changers
/// on the copy before the transfer runs.
/// </summary>
public class ShapeTransferUploadRequested : IVRCSDKBuildRequestedCallback
{
    public int callbackOrder => 0;

    public bool OnBuildRequested(VRCSDKRequestedBuildType requestedBuildType)
    {
        if (requestedBuildType != VRCSDKRequestedBuildType.Avatar) return true;
        OutfitMesh.RecordBeforeTheUploadsCopy();
        ActiveShapesRecord.RecordBeforeTheUploadsCopy();   // 2.1.0: Active shapes from the scene, before Modular Avatar sets them on the copy
        return true;
    }
}
#endif
}
