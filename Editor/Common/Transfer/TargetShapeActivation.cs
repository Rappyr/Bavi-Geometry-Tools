using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// A blendshape of one target mesh that is on, at a weight, while a transfer measures it (2.1.0, Active shapes). One per
    /// mesh: the box folds the rows of an outfit by name and weight for display; the mesh is named here because the
    /// hierarchy is not looked up at upload, when Modular Avatar's Merge Armature has already moved meshes.
    /// </summary>
    [System.Serializable]
    public class TargetShapeActivation
    {
        public SkinnedMeshRenderer Renderer;
        public string Name;
        public float Weight = 100f;

        public TargetShapeActivation() { }
        public TargetShapeActivation(SkinnedMeshRenderer renderer, string name, float weight)
        {
            Renderer = renderer;
            Name = name;
            Weight = weight;
        }
    }
}
