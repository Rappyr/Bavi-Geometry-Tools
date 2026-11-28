namespace BaviGeometry.Common
{
    /// <summary>Which step of <see cref="BonePairRule"/> paired a bone. Shown on the bone's row; not stored.</summary>
    public enum BonePairStep
    {
        None = 0,
        Custom = 1,
        Humanoid = 2,
        Avatar = 3,
        NameAndPlace = 4,
        Place = 5,
        Name = 6,
    }
}
