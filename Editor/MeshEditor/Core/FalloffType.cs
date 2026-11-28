namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>The falloff curve a brush or proportional field uses. See <see cref="Falloff"/>.</summary>
    public enum FalloffType
    {
        Smooth,
        Sphere,
        Root,
        InverseSquare,
        Sharp,
        Linear,
        Constant,
        Random
    }
}
