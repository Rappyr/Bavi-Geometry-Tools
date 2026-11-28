using System;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE WELD OF A TOPOLOGY OPERATION'S OUTPUT, carried from its source and never rebuilt by
    /// position (Docs/24, rule 5). Made by <see cref="TopologyGather.Weld(int[], TopologyPlan)"/>.
    ///
    /// | Member | Holds |
    /// |---|---|
    /// | <see cref="Map"/> | The output's split-to-welded map and back, in <see cref="WeldMap"/>'s form (each welded vertex's split copies ascending) |
    /// | <see cref="WeldedSource"/> | The source welded vertex of each output welded vertex: welded-keyed data (vertex groups, the selection) is gathered through it |
    /// | <see cref="WeldedSourceMesh"/> | Which source mesh that welded vertex belongs to; null when there is one source |
    /// | <see cref="DividedCount"/> | How many welded vertices Split Faces divided: each gave the piece a new welded vertex at the same point, numbered after the kept ones |
    ///
    /// Why carried: a weld by position would close a Split Faces rim again at once, and would weld
    /// two Join parts that touch. A Delete would also change the weld epsilon, which comes from the
    /// shortest edge, and so weld vertices that were apart (C1, 1.2).
    /// </summary>
    public sealed class TopologyWeld
    {
        public WeldMap Map { get; }
        public int[] WeldedSource { get; }
        public int[] WeldedSourceMesh { get; }
        public int DividedCount { get; }

        /// <summary>Each source mesh's welded vertex count, so a welded gather refuses an array of another size.</summary>
        public int[] SourceWeldedCounts { get; }

        public int WeldedCount => Map.WeldedCount;
        public int SourceMeshOfWelded(int welded) => WeldedSourceMesh?[welded] ?? 0;

        internal TopologyWeld(WeldMap map, int[] weldedSource, int[] weldedSourceMesh, int dividedCount, int[] sourceWeldedCounts)
        {
            Map = map ?? throw new ArgumentNullException(nameof(map));
            WeldedSource = weldedSource ?? throw new ArgumentNullException(nameof(weldedSource));
            WeldedSourceMesh = weldedSourceMesh;
            DividedCount = dividedCount;
            SourceWeldedCounts = sourceWeldedCounts ?? throw new ArgumentNullException(nameof(sourceWeldedCounts));
        }
    }
}
