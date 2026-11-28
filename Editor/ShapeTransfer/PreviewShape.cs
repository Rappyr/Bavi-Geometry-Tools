using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// One shape of a <see cref="TargetPreview"/> (2.0.108): what a run would write (offsets, normals, tangents, per split
    /// vertex, in the mesh's space) and what Correct penetration moved (null when it was Off).
    /// </summary>
    public sealed class PreviewShape
    {
        public string Name;
        public float Weight;
        public Vector3[] Deltas;
        public Vector3[] Normals;
        public Vector3[] Tangents;
        /// <summary>What Correct penetration added to each vertex's offset; the offsets without it are Deltas minus this.</summary>
        public Vector3[] Correction;
        /// <summary>
        /// How far each smoothing step moved each vertex, in metres, at the shape's weight (2.1.0; the viewer's View ▸ Smoothing
        /// change): indexed by <see cref="SmoothingSteps"/> (All, Spatial, Far, Limits); null for a step that did not run.
        /// </summary>
        public float[][] Smoothing;
    }
}
