using System;
using System.Collections.Generic;
using BaviGeometry.Common;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// What the exit review shows beside the shape and group rows (Docs/24, "The exit review"):
    ///
    /// | Section | What | Can it be unticked? |
    /// |---|---|---|
    /// | Meshes | One <see cref="SaveReviewFamily"/> per mesh with something to save: its header, then its Geometry rows | The header: "leave as it was". The Geometry rows: no |
    /// | Files | Every file the save creates, planned by the safe writer for the families still ticked (<see cref="PlanFiles"/>) | No |
    /// </summary>
    internal sealed class SaveReview
    {
        public List<SaveReviewFamily> Families = new List<SaveReviewFamily>();

        /// <summary>
        /// The files a save would create when the families of the given owner ids are left as they
        /// were: the safe writer's plan, nothing written. Null: the review has no Files section.
        /// </summary>
        public Func<ICollection<int>, MeshWriteResult> PlanFiles;

        /// <summary>Every family's Geometry rows, in family order.</summary>
        public List<string> GeometryLines()
        {
            var lines = new List<string>();
            foreach (SaveReviewFamily family in Families) lines.AddRange(family.Geometry);
            return lines;
        }
    }
}
