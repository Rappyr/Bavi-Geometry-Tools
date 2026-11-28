using System;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// Which algorithm to use for transferring blendshapes.
    /// </summary>
    public enum TransferMethod
    {
        /// <summary>Point-cloud heat diffusion (geometry-central). Works without source topology.</summary>
        PointCloudHeat = 0,

        /// <summary>Surface projection + biharmonic inpaint. Projects target vertices onto
        /// the source triangle surface via AABB tree, interpolates displacements with barycentric
        /// coordinates, then fills unprojected vertices via biharmonic energy minimization on
        /// the target mesh's own cotangent Laplacian.</summary>
        SurfaceProjection = 1
    }

    /// <summary>
    /// How vertex positions are transformed to world space for matching.
    /// </summary>
    public enum VertexTransformMode
    {
        /// <summary>Use raw sharedMesh.vertices with no transform applied. Mesh space is the renderer's
        /// local space at the time the mesh was bound, not world space: right only where every mesh was
        /// bound at the origin, unrotated and unscaled (it misplaced 88 of 129 pairs on the owner's scene).</summary>
        RestPose = 0,

        /// <summary>Use renderer.transform.localToWorldMatrix. The skinning does not use this transform,
        /// so it is right only where the renderer object still stands where its bones bound it.</summary>
        RendererTransform = 1,

        /// <summary>The default. Place the mesh by its root bone's skin frame (bone.localToWorld × its
        /// bind pose; the first bone that exists when the root is not listed): where the Scene view draws
        /// it with no pose. Handles other import rotations or scales, a moved avatar and an outfit scaled
        /// to fit.</summary>
        BindPose = 2
    }

    /// <summary>
    /// Controls how penetration correction handles pre-existing mesh overlaps.
    /// </summary>
    public enum PenetrationMode
    {
        /// <summary>Skip vertices that already clip through the source in rest pose.
        /// Prevents bulging at intentional body-clothing overlaps.</summary>
        Smart = 0,

        /// <summary>Correct all penetrating vertices regardless of rest-pose state.</summary>
        AlwaysCorrect = 1
    }

    /// <summary>
    /// How a transfer group selects its target meshes.
    /// </summary>
    public enum TargetMode
    {
        /// <summary>All SkinnedMeshRenderers under the avatar root.</summary>
        All = 0,
        /// <summary>Auto-discovered targets (optionally filtered by regex) plus manual additions.</summary>
        ManualAndRegex = 3,

        // Legacy values kept for backward compatibility with serialized data.
        // The service treats these identically to the new modes.
        [Obsolete("Use All")] Auto = 0,
        [Obsolete("Use ManualAndRegex")] Manual = 1,
        [Obsolete("Use ManualAndRegex")] Regex = 2,
        [Obsolete("Use ManualAndRegex")] AutoAndManual = 3
    }

}
