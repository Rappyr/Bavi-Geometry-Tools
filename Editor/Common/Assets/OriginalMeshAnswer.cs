using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ONE RENDERER'S ANSWER for Restore to Original (<see cref="OriginalMesh.Find"/>, Docs/46): what it goes back to, or
    /// why it stays as it is.
    ///
    /// | Field | What |
    /// |---|---|
    /// | <see cref="Verdict"/> | Restore, already its original (left out of the pop-up), or not restored |
    /// | <see cref="Shown"/> | The mesh the renderer shows; under a match, confidence or weight view, the mesh under the view |
    /// | <see cref="Original"/> | The mesh it goes back to (Restore and AlreadyOriginal); null otherwise |
    /// | <see cref="Badge"/> | Not restored, by a recorded fact: one word for the pop-up's grey badge ("joined", "new mesh", "no record", "not saved", "baked", "old record") |
    /// | <see cref="Problem"/> | Not restored, for a reason the user can fix ("open in the Mesh Editor", "original missing"): the warning colour |
    /// | <see cref="Why"/> | The sentence: the badge's or the problem's tooltip; for Restore, which mesh goes back to which |
    /// | <see cref="Masks"/> | Restore: the masks on the mesh it shows now, which the original does not have (RS-12: restored, marked and warned); null when none |
    /// | <see cref="IsPrefabMesh"/> | The original is the prefab's own mesh: the mesh override is removed, not set to the same value |
    /// </summary>
    public sealed class OriginalMeshAnswer
    {
        public Renderer Renderer;
        public OriginalMeshVerdict Verdict;
        public Mesh Shown;
        public Mesh Original;
        public string Badge;
        public string Problem;
        public string Why;
        public string[] Masks;
        public bool IsPrefabMesh;

        public bool CanRestore => Verdict == OriginalMeshVerdict.Restore && Original != null;

        internal OriginalMeshAnswer Copy() => (OriginalMeshAnswer)MemberwiseClone();
    }
}
