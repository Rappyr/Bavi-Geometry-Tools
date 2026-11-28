using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// What a preview run computed for one target (2.0.107, Docs/38: Advanced Shape Transfer's viewer shows the result
    /// before it is written; 2.0.108: Apply writes it as it is): each shape's offsets, normals and tangents on the target's
    /// mesh, in that mesh's own space, per split vertex, as the transfer would write them (smoothing, Correct penetration
    /// and the mask applied), and what Correct penetration moved. Nothing was written.
    /// </summary>
    public sealed class TargetPreview
    {
        public SkinnedMeshRenderer Renderer;
        /// <summary>The mesh the offsets were computed on (the renderer's mesh when the preview ran).</summary>
        public Mesh BaseMesh;
        /// <summary>The mesh a run starts from (the original a run returns the renderer to; else the base mesh).</summary>
        public Mesh StartMesh;
        /// <summary>
        /// Override is Off and the mesh a transfer would start from already has every asked shape: a transfer writes nothing
        /// here, and the mesh keeps its own (no <see cref="Shapes"/>).
        /// </summary>
        public bool Kept;
        /// <summary>The asked shapes this mesh keeps as they are (Override Off, and it has them).</summary>
        public readonly List<string> KeptShapes = new List<string>();
        public readonly List<PreviewShape> Shapes = new List<PreviewShape>();
        /// <summary>How each split vertex got its offset (<see cref="OffsetOrigin"/>), for every shape alike; null for Point Cloud Heat (2.1.0).</summary>
        public byte[] Origin;
        /// <summary>Each split vertex's distance to the source's surface, in metres, as the match measured it; null for Point Cloud Heat (2.1.0).</summary>
        public float[] Distance;
        /// <summary>The anchor distance the run used for this mesh (Auto works it out per batch), in metres; 0 for Point Cloud Heat.</summary>
        public float AnchorDistance;
    }
}
