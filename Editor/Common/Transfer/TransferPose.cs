namespace BaviGeometry.Common
{
    /// <summary>
    /// The pose a transfer measures the meshes in (2.1.0, thirteenth round; the owner: "Ensure we always Transfer in
    /// T/Default-Pose or a custom pose with the legs spread slightly 'Optionally'", the Pose row approved). Measured on a
    /// hidden copy of the skeleton (<see cref="SkeletonCopy"/>): the scene is never moved.
    ///
    /// | Pose | The meshes are measured |
    /// |---|---|
    /// | Scene | As the position mode says, today's results bit for bit (the default) |
    /// | Default pose | With the body's bones where the body was bound (its bind poses: usually a T-pose), the clothing's bones by the body's bone of the same name, the rest following their parents |
    /// | Legs spread | The default pose, the upper legs turned outward by <c>LegSpreadDegrees</c> (the gap between the thighs opens, so inner-thigh clothing is matched to its own leg) |
    /// </summary>
    public enum TransferPose
    {
        Scene,
        DefaultPose,
        LegsSpread,
    }
}
