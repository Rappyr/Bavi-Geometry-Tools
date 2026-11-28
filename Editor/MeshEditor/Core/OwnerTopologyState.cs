using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.Shapes;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// What a topology operation hands one mesh of the session it starts (Docs/24, "One operation,
    /// step by step", steps 4 and 5): its new base and working mesh, its buffer, and its semantic
    /// state gathered through the operation's maps. A mesh the operation did not touch gets copies
    /// over its own topology (<see cref="Operation"/> null): its base, adjacency and weld are shared,
    /// nothing is read from a mesh again.
    /// </summary>
    internal sealed class OwnerTopologyState
    {
        public Mesh Base;
        public Mesh Working;
        /// <summary>The saved version in the new topology (<see cref="MeshEditOwner.SavedPayload"/>), or null when this session wrote no version of the mesh.</summary>
        public Mesh SavedPayload;
        public EditableMeshData LocalData;
        public ShapeDocument Shapes;
        public ShapeSnapshot Baseline;
        public VertexGroupCollection Groups;
        /// <summary>Each of the previous session's groups and its new object.</summary>
        public Dictionary<VertexGroup, VertexGroup> GroupOf;
        public int[] TriangleMaterialSlots;
        public int[][] WeldedMaterialSlots;
        public PolygonData Polygons;
        /// <summary>Some of <see cref="Polygons"/> are guessed (Docs/29): the session keeps them, a save never writes them.</summary>
        public bool PolygonsGuessed;
        /// <summary>The operation on this mesh, or null when it was not touched.</summary>
        public TopologyOperationRecord Operation;

        /// <summary>For each new split vertex, the previous one; null when untouched (the identity).</summary>
        public int[] SplitMap;
        /// <summary>For each new welded vertex, the previous one; null when untouched.</summary>
        public int[] WeldedMap;
        /// <summary>For each new triangle, the previous one; null when untouched.</summary>
        public int[] TriangleMap;

        // ── A mesh new to the project (Separate, Copy Selection to New Mesh; Docs/24 phase 4) ──

        /// <summary>The previous owner this mesh's data is gathered from. For an existing mesh, its own index.</summary>
        public int SourceOwner = -1;
        /// <summary>The new mesh's provisional renderer (<see cref="ProvisionalObjects"/>), or null for an existing mesh.</summary>
        public Renderer NewRenderer;
        /// <summary>The new mesh's material slots: the source slots it uses, in source order.</summary>
        public Material[] NewMaterials;
        /// <summary>For each of the new mesh's slots, the source slot it came from.</summary>
        public int[] NewSlotSource;
        /// <summary>The mesh asset the new mesh was made from: the parent link of its first version.</summary>
        public Mesh NewFrom;
        /// <summary>The existing mesh whose family the new mesh joins in the exit review.</summary>
        public int FamilyParentId = -1;
        /// <summary>The operation that made the new mesh and the folder its files go to (Docs/36).</summary>
        public NewMeshOrigin MadeBy;

        /// <summary>True for a mesh new to the project.</summary>
        public bool IsNew => NewRenderer != null;

        // ── A Join result (Docs/24 phase 5) ──

        /// <summary>The joined mesh's merged bones and bind poses; null: the source mesh's.</summary>
        public Transform[] NewBones;
        public Matrix4x4[] NewBindPoses;
        /// <summary>The renderers whose meshes went into this one and are hidden while a session that has it runs (kept, never deleted).</summary>
        public Renderer[] JoinedFrom;
        /// <summary>
        /// The saved meshes those renderers had when the Join was made (each input's saved version, else the mesh it was opened
        /// on), recorded as parents of the joined mesh's first version (2.1.0, Docs/46). Taken here, not from the renderers at
        /// the save: after Ctrl+Z and Ctrl+Y across the Join they show the session's working meshes, which have no file.
        /// </summary>
        public Mesh[] JoinedFromMeshes;
        /// <summary>What the exit review says about the join: bone entries added, shapes re-sampled, edits carried.</summary>
        public List<string> JoinNotes;
        /// <summary>The shape weights the renderers showed, by shape name, for the joined mesh's exit weights.</summary>
        public Dictionary<string, float> ShapeWeightsByName;
        /// <summary>
        /// For a mesh made from several of the session's meshes: for each of its welded vertices,
        /// triangles and split vertices, the previous session's aggregate index. Null: the maps above,
        /// over <see cref="SourceOwner"/>.
        /// </summary>
        public int[] GlobalWeldedMap, GlobalTriangleMap;
        /// <summary>The previous session's meshes a Join result was made of, the active one first.</summary>
        public List<int> JoinedSourceOwners;
        /// <summary>True when the new session reads this mesh's positions from the mesh itself, as an entry does, instead of carrying them (a Join: its parts may have had other edit frames).</summary>
        public bool PositionsFromMesh;

        /// <summary>Destroy what was made for this mesh when the operation stops before a session took it.</summary>
        public void DisposeUnused()
        {
            if (Working != null) Object.DestroyImmediate(Working);
            Working = null;
            SessionMeshes.DropIfUnheld(Base);
            SessionMeshes.DropIfUnheld(SavedPayload);
            if (NewRenderer != null) ProvisionalObjects.DestroyIfUnheld(NewRenderer.gameObject);
        }
    }
}
