namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// The items of the Separate / Duplicate panel (P; Docs/24, "Separate"). A Separate moves faces out
    /// of their mesh into new meshes; a Duplicate copies them into new meshes and leaves their mesh as
    /// it is (the owner's request of 2026-10-10).
    /// </summary>
    internal enum SeparateKind
    {
        /// <summary>The selected faces leave their mesh and become a new mesh.</summary>
        Selection,
        /// <summary>The faces of chosen materials (by default every material after the first) leave their mesh, a new mesh per material.</summary>
        ByMaterial,
        /// <summary>Every piece but the largest leaves its mesh, a new mesh per piece.</summary>
        ByLooseParts,
        /// <summary>A copy of the selected faces becomes a new mesh; their mesh does not change.</summary>
        DuplicateSelection,
        /// <summary>A copy of each chosen material's faces (by default every material) becomes a new mesh; their mesh does not change.</summary>
        DuplicateByMaterial
    }
}
