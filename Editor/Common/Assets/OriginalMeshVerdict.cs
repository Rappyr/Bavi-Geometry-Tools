namespace BaviGeometry.Common
{
    /// <summary>What Restore to Original does with one renderer (<see cref="OriginalMesh.Find"/>, Docs/46).</summary>
    public enum OriginalMeshVerdict
    {
        /// <summary>It goes back to <see cref="OriginalMeshAnswer.Original"/>.</summary>
        Restore = 0,
        /// <summary>It shows its original mesh already: nothing to do, and the pop-up leaves it out.</summary>
        AlreadyOriginal = 1,
        /// <summary>It is left as it is; <see cref="OriginalMeshAnswer.Badge"/> or <see cref="OriginalMeshAnswer.Problem"/> says why.</summary>
        NotRestored = 2,
    }
}
