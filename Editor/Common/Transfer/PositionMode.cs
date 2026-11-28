namespace BaviGeometry.Common
{
    public enum PositionMode
    {
        /// <summary>The default: each renderer where the Scene view draws it (its pose and Inspector shape weights), in world space.</summary>
        BakedPose,
        /// <summary>The mesh's own vertices with no transform (the renderer's local space when it was bound). Pose-independent, but right only where every mesh was bound at the origin.</summary>
        RestPose
    }
}
