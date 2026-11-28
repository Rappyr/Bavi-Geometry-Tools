namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Which rule welded a mesh at entry (<see cref="EditableMeshData.WeldedBy"/>; Docs/24, rule 5).
    ///
    /// | Value | When | Coincidence check |
    /// |---|---|---|
    /// | <see cref="Distance"/> | No weld record, or one that failed its identity check, or a caller that asks for an epsilon: today's rule, 0.1 × the shortest edge | Not needed: copies closer than the epsilon are joined on purpose |
    /// | <see cref="Record"/> | The mesh's <c>MeshWeld</c> record passed its identity check | Yes: copies a writer moved farther apart than the distance rule's epsilon are split and counted; closer ones stay welded, as that rule welds them |
    /// | <see cref="Carried"/> | A topology operation's re-entry passed the session's own weld | No: used as it is ("never rebuilt by position"); the summary counts copies farther apart than that epsilon |
    /// </summary>
    public enum WeldRule
    {
        Distance,
        Record,
        Carried
    }
}
