using System;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// A single blendshape entry with an optional per-shape multiplier.
    /// </summary>
    [Serializable]
    public class BlendShapeEntry
    {
        public string name;
        [Range(0f, 3f)]
        public float multiplier = 1.0f;

        /// <summary>
        /// Transfer Inverted (data version 9, 2026-11-21, the owner: an outfit made for a body shape, such as heels, brought
        /// back to the body's default): the shape is on while measuring, and the targets get <c>name + "_inverted"</c>, which at
        /// 100 moves them from the body with the shape on to the body with it at 0. False: the shape itself is transferred.
        /// </summary>
        public bool inverted;

        public BlendShapeEntry() { }
        public BlendShapeEntry(string name, float multiplier = 1.0f)
        {
            this.name = name;
            this.multiplier = multiplier;
        }
    }
}
