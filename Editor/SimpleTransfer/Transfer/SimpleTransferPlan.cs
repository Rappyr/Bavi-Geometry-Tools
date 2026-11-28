using System.Collections.Generic;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>
    /// What a transfer would do, worked out without writing anything. The review window shows
    /// it, and the transfer only runs after the user confirms it.
    /// </summary>
    public sealed class SimpleTransferPlan
    {
        public string TargetDescription;
        /// <summary>The file the transfer expects to write. Re-resolved at write time.</summary>
        public string OutputPath;
        public bool RepointsRenderer;
        public string RendererName;

        public readonly List<string> NewShapes = new List<string>();
        public readonly List<string> ReplacedShapes = new List<string>();
        /// <summary>Target shapes dropped because Clear Existing Shapes is on.</summary>
        public readonly List<string> RemovedShapes = new List<string>();
        public int KeptShapeCount;

        public MatchCheck Check;
        public readonly List<string> Warnings = new List<string>();
        /// <summary>Reasons the transfer cannot run. Empty when it can.</summary>
        public readonly List<string> Problems = new List<string>();

        public bool CanWrite => Problems.Count == 0;
        public int ShapeCount => NewShapes.Count + ReplacedShapes.Count;
    }
}
