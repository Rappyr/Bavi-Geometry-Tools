namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE SPEED PASS'S SWITCHES (Docs/34, stage S3). Every fix of the speed pass gives the same
    /// result to the bit as the code it replaces, and keeps the old path behind one switch here, so a
    /// test can run the same strokes both ways in one process and compare every observable value
    /// (Tests/Editor/MeshEditor/SpeedPathIdentityTests.cs), and a benchmark can time both.
    ///
    /// All are on (the new path) in the product. Tests turn them off only inside
    /// <see cref="Scope"/>. Main thread only, like every caller.
    ///
    /// | Switch | What the new path does instead |
    /// |---|---|
    /// | <see cref="KeepPosedDisplay"/> | One mesh: an apply's clear of the skinned display keeps its arrays aside, and the next refresh skins only the vertices that moved, instead of every vertex into new arrays; the apply does not upload again what its scatter just uploaded |
    /// | <see cref="PartialRefit"/> | The picking trees (the drawn surface's, the edit buffer's, a stroke's snapshot) refit only the branches over vertices that moved |
    /// | <see cref="UploadMovedMeshesOnly"/> | Several meshes: the scatter does not upload a mesh that already holds its positions (its versions still move), and each mesh's provider skins only its moved vertices |
    /// | <see cref="CachedRendererArrays"/> | Bone and bind-pose arrays read once per renderer per display pass, not on every call |
    /// | <see cref="IndexedDriverFrames"/> | Proportional with a mirror: each part's frame by index, and one product per driver per frame |
    /// | <see cref="SmoothKernelPerStroke"/> | Shape Smooth: each vertex's neighbours and Gaussian weights found once per stroke |
    /// | <see cref="RingsFrameTheirOwnVertices"/> | The brush and proportional rings frame only the vertices they draw |
    /// | <see cref="PooledPressFrames"/> | Grab and Elastic Grab: the press's per-vertex frames in pooled arrays, each distinct frame inverted once |
    /// | <see cref="ParallelPairingCandidates"/> | The symmetry map's first pass (each vertex's nearest candidate) on several threads |
    /// | <see cref="StalenessFromMovedVertices"/> | The pairing check after a stroke walks the vertices that moved, not every vertex |
    /// | <see cref="ParallelImageTrees"/> | The mirror image links' trees (one per mesh and side) built up front on several threads, from the same member lists |
    /// | <see cref="ApplyMarkedOnly"/> | 2.0.87 (Docs/35, A): a brush tick after its stroke's first apply expands, turns, compares and records only the vertices it marked, and uploads only the meshes they are in |
    /// | <see cref="KernelGridPerMesh"/> | 2.0.87 (Docs/35, B): Shape Smooth's kernel looks in a grid of its own mesh's vertices, not one of every mesh's |
    /// </summary>
    internal static class SpeedPaths
    {
        internal static bool KeepPosedDisplay = true;
        internal static bool PartialRefit = true;
        internal static bool UploadMovedMeshesOnly = true;
        internal static bool CachedRendererArrays = true;
        internal static bool IndexedDriverFrames = true;
        internal static bool SmoothKernelPerStroke = true;
        internal static bool RingsFrameTheirOwnVertices = true;
        internal static bool PooledPressFrames = true;
        internal static bool ParallelPairingCandidates = true;
        internal static bool StalenessFromMovedVertices = true;
        internal static bool ParallelImageTrees = true;
        internal static bool ApplyMarkedOnly = true;
        internal static bool KernelGridPerMesh = true;

        /// <summary>Set every switch.</summary>
        internal static void All(bool on)
        {
            KeepPosedDisplay = PartialRefit = UploadMovedMeshesOnly = CachedRendererArrays = on;
            IndexedDriverFrames = SmoothKernelPerStroke = RingsFrameTheirOwnVertices = PooledPressFrames = on;
            ParallelPairingCandidates = StalenessFromMovedVertices = ParallelImageTrees = on;
            ApplyMarkedOnly = KernelGridPerMesh = on;
        }

        /// <summary>For tests and benchmarks: every switch set to <paramref name="on"/> until disposed, then all back on.</summary>
        internal readonly struct Scope : System.IDisposable
        {
            internal Scope(bool on) => All(on);
            public void Dispose() => All(true);
        }
    }
}
