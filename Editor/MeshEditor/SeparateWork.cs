using System.Collections.Generic;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// What one item of the Separate / Duplicate panel would do now, planned and not done
    /// (<see cref="MeshEditorSession.PlanSeparate"/>): the plans the operation would apply, and per
    /// source mesh the new meshes it would make and what the source keeps, so the panel can say it in
    /// names and counts before anything happens, and the command runs exactly what was shown.
    /// </summary>
    internal sealed class SeparateWork
    {
        /// <summary>What one source mesh gives and keeps.</summary>
        internal sealed class Outcome
        {
            public int OwnerId;
            public string Source;
            /// <summary>The source's faces now.</summary>
            public int SourceFaces;
            /// <summary>The faces the source keeps; equal to <see cref="SourceFaces"/> for a Duplicate.</summary>
            public int KeptFaces;
            /// <summary>What stays in the source, in words, for a Separate: "Mat_Cloth", "the largest part", "the unselected faces"; null for a Duplicate.</summary>
            public string Stays;
            /// <summary>Each new mesh: its name, its faces, and the material it holds when it is one material's.</summary>
            public List<(string Name, int Faces, string Material)> NewMeshes = new List<(string, int, string)>();
        }

        public SeparateKind Kind;
        public string Label;
        /// <summary>Why the item cannot run now, in the words its greyed row shows; null when it can.</summary>
        public string Refusal;
        /// <summary>Meshes a Separate would leave with no faces (refused, decision S4).</summary>
        public List<string> Emptied = new List<string>();
        public List<OwnerTopologyPlan> Plans = new List<OwnerTopologyPlan>();
        public List<NewMeshTopologyPlan> Made = new List<NewMeshTopologyPlan>();
        public List<Outcome> Outcomes = new List<Outcome>();

        public bool CanRun => Refusal == null && Made.Count > 0;
        public int NewMeshCount => Made.Count;
    }
}
