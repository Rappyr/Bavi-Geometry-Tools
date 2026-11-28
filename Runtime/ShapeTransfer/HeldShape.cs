using System;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// A blendshape of the source mesh held at a weight while a transfer measures the clothing against it (2.1.0, the
    /// owner: clothing made for a body shape that is set, such as heels, did not fit the body at 0). The transfer reads
    /// the source as its mesh plus these shapes; a held shape is not itself transferred.
    /// </summary>
    [Serializable]
    public class HeldShape
    {
        [Tooltip("The blendshape's name on the source mesh.")]
        public string name;

        [Tooltip("Its weight while the transfer runs, 0 to 100 (as on the SkinnedMeshRenderer).")]
        [Range(0f, 100f)]
        public float weight = 100f;

        public HeldShape() { }

        public HeldShape(string name, float weight = 100f)
        {
            this.name = name;
            this.weight = weight;
        }
    }
}
