using System;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// A blendshape of one target mesh that is on while the group measures it (2.1.0, Active shapes: every other shape is
    /// at 0). One per mesh, so the upload finds it after Modular Avatar's Merge Armature has moved meshes; the inspector
    /// shows the rows of an outfit folded by name and weight.
    /// </summary>
    [Serializable]
    public class TargetActiveShape
    {
        [Tooltip("Target mesh containing the blendshape.")]
        public SkinnedMeshRenderer renderer;

        [Tooltip("The blendshape's name on that mesh.")]
        public string name;

        [Tooltip("Blendshape weight used during transfer, from 0 to 100 (matching SkinnedMeshRenderer).")]
        [Range(0f, 100f)]
        public float weight = 100f;

        public TargetActiveShape() { }

        public TargetActiveShape(SkinnedMeshRenderer renderer, string name, float weight = 100f)
        {
            this.renderer = renderer;
            this.name = name;
            this.weight = weight;
        }
    }
}
