using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// Bundle of inputs passed to <see cref="MeshSaveService.SaveMeshVersion"/> and
    /// <see cref="MeshSaveService.SaveMeshVersions"/>.
    /// </summary>
    public class MeshSaveRequest
    {
        /// <summary>Reason / category for this save.</summary>
        public MeshSaveReason Reason;

        /// <summary>
        /// The mesh whose contents should be written to disk. The service clones
        /// this mesh before creating the asset so the source can keep being
        /// edited.
        /// </summary>
        public Mesh SourceMesh;

        /// <summary>
        /// Pre-edit mesh used to name the lineage and find the folder next to it. Usually the
        /// asset the user originally opened.
        /// </summary>
        public Mesh OriginalMesh;

        /// <summary>
        /// The asset the edit started from, which decides the lineage the version joins (Docs/24,
        /// rule 8): the version saved earlier in the session, or the asset opened. Null: <see cref="OriginalMesh"/>.
        /// </summary>
        public Mesh FromMesh;

        /// <summary>
        /// Renderer to repoint after the save, only when every output was written. Null means
        /// "don't repoint".
        /// </summary>
        public Renderer TargetRenderer;

        /// <summary>
        /// The folder the user chose for new meshes (the project's setting, <see cref="MeshOutputFolder"/>):
        /// the generated layout's root. Null: Bavi-Generated beside the model (Docs/36).
        /// </summary>
        public string OverrideFolder;

        /// <summary>
        /// The exact folder, for a new mesh: its operation's folder, chosen when the operation ran
        /// (<see cref="GeneratedLayout.OperationFolder"/>). Null: the generated layout decides.
        /// </summary>
        public string Directory;

        /// <summary>The model a new lineage belongs to (<see cref="MeshLineage.ModelGuid"/>), for a new mesh.</summary>
        public string ModelGuid = "";

        /// <summary>Text between the name and "_vN" in the file names only: "_Hair" when two renderers of one save share a mesh (2.0.92).</summary>
        public string FileTag = "";

        /// <summary>
        /// Called with the written mesh asset after a successful save. Optional.
        /// </summary>
        public System.Action<Mesh> OnSaved;

        /// <summary>
        /// Vertex groups to keep with the new version (custom and mask; bone groups come from the
        /// skin), one weight per welded vertex of <see cref="GroupsSplitToWelded"/>. Null keeps the
        /// group file the original mesh uses.
        /// </summary>
        public VertexGroupCollection Groups;

        /// <summary>
        /// The weld the groups are in: the welded vertex of each split vertex. Null: today's weld
        /// of the mesh (0.1 × the shortest edge).
        /// </summary>
        public int[] GroupsSplitToWelded;

        /// <summary>
        /// The mesh's polygons (Docs/25), kept inside the new version's file so the version carries
        /// them wherever it goes, and where they came from. Null: the version keeps none.
        /// </summary>
        public PolygonData Polygons;
        public PolygonSourceInfo PolygonSource;

        /// <summary>
        /// The weld record kept inside the version's file (<see cref="MeshWeld"/>, Docs/24 rule 5):
        /// the welded id of each split vertex. Null writes no record.
        /// </summary>
        public int[] Weld;

        /// <summary>What made the version, for its lineage record.</summary>
        public MeshOperation Operation = MeshOperation.Edit;

        /// <summary>
        /// A mesh new to the project (Separate, Copy Selection to New Mesh; Docs/24 phase 4): its first
        /// version starts a new lineage, under a name no lineage in the folder has yet, and
        /// <see cref="FromMesh"/> is the mesh it was made from (the parent link).
        /// </summary>
        public bool IsNewMesh;

        /// <summary>
        /// An existing mesh whose faces this save changed (G-5, 2.0.94): its version starts a new lineage
        /// in <see cref="Directory"/>, linked to <see cref="FromMesh"/>, so one lineage holds one set of faces.
        /// </summary>
        public bool StartsLineage;

        /// <summary>The lineage name a new mesh asks for (its object's name, "Shirt.001"); null: the original mesh's.</summary>
        public string LineageName;

        /// <summary>
        /// A Join's inputs: the meshes its switched-off inputs show at the save (2.1.0, Docs/46). The writer records them as
        /// further parents of the joined mesh's first version, after <see cref="FromMesh"/>, and begins the lineage as Joined.
        /// </summary>
        public Mesh[] JoinedInputs;
    }
}
