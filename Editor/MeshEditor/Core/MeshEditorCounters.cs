namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// How many times the Mesh Editor did each expensive thing. Benchmarks and tests read them to
    /// assert WHAT happened, not only how long it took: a drag frame that is fast because a
    /// throttle skipped the work, or slow because something re-ran that should not have, looks
    /// the same on a stopwatch. Plain static counters, one increment each; nothing reads them in
    /// the editor. Tests call <see cref="Reset"/> before the block they measure.
    /// </summary>
    internal static class MeshEditorCounters
    {
        /// <summary>Skinned display providers that re-skinned every vertex.</summary>
        internal static int FullSkins;

        /// <summary>Skinned display providers that re-skinned only the dirty vertices.</summary>
        internal static int IncrementalSkins;

        /// <summary>
        /// Skinned display providers that compared every vertex with what it was last skinned from
        /// and re-skinned only those that moved (S3: the full skin's result, bit for bit).
        /// </summary>
        internal static int ChangedSkins;

        /// <summary>The vertices those <see cref="ChangedSkins"/> re-skinned, all together.</summary>
        internal static long ChangedSkinVertices;

        /// <summary>Times the scatter uploaded a mesh's positions to its working mesh.</summary>
        internal static int MeshUploads;

        /// <summary>Times the scatter left a mesh's upload out because the mesh already held those positions (S3, UploadMovedMeshesOnly).</summary>
        internal static int MeshUploadsSkipped;

        /// <summary>Proportional editing fields recomputed (distances and weights).</summary>
        internal static int ProportionalRecomputes;

        // ── The speed pass's drag hot paths (Docs/34, S3 fixes 5, 6, 7 and 9) ──

        /// <summary>
        /// A transform frame's driver-frame products (DragCache): one per part on the old path and
        /// for Rotate and Scale; one per distinct driver, plus one, for a Move on fix 5's path.
        /// </summary>
        internal static long DriverFrameProducts;

        /// <summary>Shape Smooth kernels worked out (a 27-cell query and a Gaussian per neighbour): one per vertex per tick on the old path, one per vertex per stroke on fix 6's.</summary>
        internal static long SmoothKernels;

        /// <summary>Times the picture framed every welded vertex (Core/Picture.DisplayWelded's pass over the edit buffer).</summary>
        internal static int PictureFramings;

        /// <summary>Skin frames worked out and inverted for a Grab or Elastic Grab press with several meshes (GrabStroke.BuildFrames).</summary>
        internal static int PressFrameInversions;

        /// <summary>Symmetry map builds whose first pass ran on several threads (SpeedPaths.ParallelPairingCandidates).</summary>
        internal static int ParallelPairingPasses;

        /// <summary>Mirror image link builds whose trees were built up front, on several threads when two or more (SpeedPaths.ParallelImageTrees).</summary>
        internal static int ImageTreesBuiltUpFront;

        /// <summary>Pairing checks after an edit that walked every welded vertex (the old check, and the new one's fallback).</summary>
        internal static int PairingChecksFull;

        /// <summary>Pairing checks after an edit that walked only the vertices marked moved (SpeedPaths.StalenessFromMovedVertices).</summary>
        internal static int PairingChecksFromMoved;

        /// <summary>Vertices the pairing checks compared, both kinds together.</summary>
        internal static long PairingCheckVertices;

        internal static void Reset()
        {
            FullSkins = 0;
            IncrementalSkins = 0;
            ChangedSkins = 0;
            ChangedSkinVertices = 0;
            MeshUploads = 0;
            MeshUploadsSkipped = 0;
            ProportionalRecomputes = 0;
            DriverFrameProducts = 0;
            SmoothKernels = 0;
            PictureFramings = 0;
            PressFrameInversions = 0;

            ParallelPairingPasses = 0;
            ImageTreesBuiltUpFront = 0;
            PairingChecksFull = 0;
            PairingChecksFromMoved = 0;
            PairingCheckVertices = 0;

            ScatteredVertices = 0;
            MarkedApplyScatterTicks = 0;
            MarkedApplyHookTicks = 0;
            DisplayCompositeTicks = 0;
            DisplayProviderTicks = 0;
            DisplayAssemblyTicks = 0;
            SmoothPressUndoTicks = 0;
            SmoothPressReachTicks = 0;
            SmoothPressKernelTicks = 0;
            SmoothGatherTicks = 0;
            SmoothNewKernelTicks = 0;
            SmoothReadTicks = 0;
            SmoothApplyTicks = 0;
            SmoothKernelEntries = 0;
            SmoothUnkeptKernels = 0;
        }

        /// <summary>Split vertices the scatter turned into their mesh's space (every vertex of every mesh on a full scatter; the marked ones on a marked scatter, 2.0.87).</summary>
        internal static long ScatteredVertices;

        /// <summary>A marked apply's time (2.0.87), in Stopwatch ticks: its scatter, and the after-apply hook (the display: preview composites, the posed providers).</summary>
        internal static long MarkedApplyScatterTicks, MarkedApplyHookTicks;

        /// <summary>MeshEditSet.UpdateDisplay's time (2.0.87), in Stopwatch ticks: the preview composites, the posed meshes' providers, and assembling the picture.</summary>
        internal static long DisplayCompositeTicks, DisplayProviderTicks, DisplayAssemblyTicks;

        // ── Shape Smooth's phases (2.0.87's review), in Stopwatch ticks ──
        //
        // Where a press and a tick spend their time, so a benchmark can say which phase to make
        // faster. A Stopwatch.GetTimestamp per phase, a few per event; nothing reads them in the editor.

        /// <summary>The press's undo step (RecordUndo).</summary>
        internal static long SmoothPressUndoTicks;

        /// <summary>The press's copy of the picture and the bind positions (TickReach.Begin).</summary>
        internal static long SmoothPressReachTicks;

        /// <summary>The press's kernel set-up: the base positions and the kernel grid over every vertex (PrepareKernel).</summary>
        internal static long SmoothPressKernelTicks;

        /// <summary>Each tick's reach and gather (TickReach.Measure and the merge of its parts).</summary>
        internal static long SmoothGatherTicks;

        /// <summary>Kernels worked out for vertices a stroke reaches for the first time (and any the pool cannot keep), on the main thread.</summary>
        internal static long SmoothNewKernelTicks;

        /// <summary>The reads from kept kernels (on several threads when the work is large).</summary>
        internal static long SmoothReadTicks;

        /// <summary>The writes and the apply to the mesh.</summary>
        internal static long SmoothApplyTicks;

        /// <summary>Neighbour entries kept, all strokes together; and vertices whose kernel the full pool could not keep (worked out every tick).</summary>
        internal static long SmoothKernelEntries, SmoothUnkeptKernels;
    }
}
