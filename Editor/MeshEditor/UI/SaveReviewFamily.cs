using System.Collections.Generic;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// One family of the exit review (Docs/24, "The exit review"): an existing mesh with something
    /// to save, and later the pieces separated from it. Its header can be unticked: "leave as it
    /// was", so nothing of the family is written and its renderer keeps the mesh it had.
    /// </summary>
    internal sealed class SaveReviewFamily
    {
        /// <summary>The session's owner id of the family's existing mesh.</summary>
        public int OwnerId;

        /// <summary>Every mesh of the family the save would write: the existing mesh (when it has something to save) and the meshes made from it.</summary>
        public List<int> Members = new List<int>();

        /// <summary>What the save does to the scene for the family's new meshes: "New object Shirt.001 next to Shirt".</summary>
        public List<string> Scene = new List<string>();

        /// <summary>The mesh's name as the rows say it (its object's name).</summary>
        public string Name;

        /// <summary>"Shirt (from AgentKrash_Milltina.fbx): 1 mesh".</summary>
        public string Header;

        /// <summary>
        /// The Geometry rows, one per topology operation not yet written, oldest first: "Shirt:
        /// Delete Faces -1,234 faces, -640 vertices". Informational: later edits sit on the new
        /// topology, so one cannot be unticked alone; Cancel, then Ctrl+Z, takes it back.
        /// </summary>
        public List<string> Geometry = new List<string>();

        /// <summary>The family's meshes whose first version this save writes (Separate, Duplicate, Join results).</summary>
        public int NewMeshes;

        /// <summary>Of those, the ones no Separate or Duplicate asked about (more than 40 at once; Docs/36).</summary>
        public int UnconfirmedNewMeshes;

        /// <summary>
        /// The family's meshes whose first version this save writes (2.0.93). The review lists none of
        /// their shape or group rows: they follow the family's existing mesh by name, and the option to
        /// strip empty shapes from new meshes cleans them (the owner: nobody ticks rows for 100 pieces).
        /// </summary>
        public List<int> NewMemberIds = new List<int>();

        /// <summary>
        /// The card's few lines (2.0.93): the existing mesh's operations in one line, the new meshes in
        /// one. <see cref="Geometry"/> and <see cref="Scene"/> hold every line, shown under Details.
        /// </summary>
        public List<string> Summary = new List<string>();

        /// <summary>Lines always shown: renderers a Join switched off, and the Join's notes.</summary>
        public List<string> Notes = new List<string>();

        /// <summary>The existing mesh's own operations not yet written (the header's "geometry edits").</summary>
        public int HeadOperations;
    }
}
