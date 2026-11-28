namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// What a re-entry after a topology operation keeps of the previous session's aggregate
    /// (Docs/24, phase 2's incremental re-entry): for each mesh of the new set, its index in the
    /// previous aggregate when the operation did not touch it (its adjacency slice and cotangent
    /// weights are copied as they are), or -1 when it was rebuilt; and the frozen average edge
    /// length, which a re-entry keeps (Docs/24, "What is carried", row 12).
    /// </summary>
    internal sealed class AggregateReuse
    {
        public EditableMeshData Previous;
        public int[] PreviousOwnerOf;
        public float FrozenAverageEdgeLength;
    }
}
