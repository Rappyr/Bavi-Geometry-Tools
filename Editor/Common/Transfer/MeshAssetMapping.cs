using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// One renderer's before/after pair produced by a transfer or bake write:
    /// the mesh it had, the mesh that was generated for it, and where that mesh was saved
    /// (empty for in-memory build-time results).
    /// </summary>
    public class MeshAssetMapping
    {
        public SkinnedMeshRenderer Renderer;
        public Mesh OriginalMesh;
        public Mesh GeneratedMesh;
        public string GeneratedAssetPath;
    }
}
