using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// What one save did (<see cref="SafeMeshWriter.Write"/>) or would do (<see cref="SafeMeshWriter.Plan"/>).
    ///
    /// | Field | What |
    /// |---|---|
    /// | <see cref="Success"/>, <see cref="Failure"/> | Every output written and checked; otherwise why the save stopped, in plain words |
    /// | <see cref="Outputs"/> | One per request, in request order, each with its planned paths and whether it was written |
    /// | <see cref="PlannedPaths"/> | Every file the save creates, in writing order: what the review's Files section lists |
    /// | <see cref="WrittenPaths"/> | Every file that reached the disk. After a failure these stay (nothing is deleted); the caller says so |
    /// | <see cref="Warnings"/> | Records that could not be kept (polygons, weld, groups), each with the reason |
    /// </summary>
    public sealed class MeshWriteResult
    {
        public bool Success;
        public string Failure;
        public List<MeshWriteOutput> Outputs = new List<MeshWriteOutput>();
        public List<string> PlannedPaths = new List<string>();
        public List<string> WrittenPaths = new List<string>();
        public List<string> Warnings = new List<string>();

        /// <summary>"none" or the written files, comma separated, for a log line.</summary>
        public string WrittenList => WrittenPaths.Count == 0 ? "none" : string.Join(", ", WrittenPaths);
    }
}
