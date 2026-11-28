namespace BaviGeometry.Common
{
    /// <summary>
    /// How the Mesh Editor pairs left and right bones for mirrored weight painting. A preference (EditorPrefs), not
    /// stored data. The numbers are kept: never renumber.
    ///
    /// | Mode | Pairs | For |
    /// |---|---|---|
    /// | Strict | Your own pairs, the humanoid map, an outfit through its avatar, names confirmed by place, exact mirrors by place | The default: no pair is made that the places do not back |
    /// | Names | Your own pairs, the humanoid map, an outfit through its avatar, any name pair on opposite sides | Rigs whose named pairs are not mirrored (hand-placed hair) when you still want them to mirror |
    /// | Off | Your own pairs only | Painting each side by itself; a mirrored stroke paints the same bone |
    /// </summary>
    public enum BonePairMode
    {
        Strict = 0,
        Names = 1,
        Off = 2,
    }
}
