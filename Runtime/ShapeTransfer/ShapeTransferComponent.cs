using UnityEngine;
#if VRC_SDK_VRCSDK3
using VRC.SDKBase;
#endif

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// Advanced Shape Transfer at build: Run at build, the output settings and a list of <see cref="TransferGroup"/>s,
    /// each with its own source, targets, shapes and settings (2.0.99; the old shared settings' fields stay for the upgrade). Place it on the avatar root (or anywhere under it).
    /// The build hook (ShapeTransferBuildHook) runs every enabled group on in-memory meshes, then removes
    /// the component; it implements IEditorOnly so the VRChat SDK strips it from the upload. Docs/05.
    /// The Add Component path is BaviMenu.AddComponentShapeTransfer, written out here because the runtime
    /// assembly cannot reference the editor's (a test compares the two).
    /// </summary>
    [AddComponentMenu("Bavi-Geometry/Bavi Advanced Shape Transfer")]
    [DisallowMultipleComponent]
    public class ShapeTransferComponent : MonoBehaviour
#if VRC_SDK_VRCSDK3
        , IEditorOnly
#endif
    {
        [Tooltip("Run at Build: when the avatar is uploaded, the build runs every enabled group, then removes this component.")]
        public bool enableAtBuild = true;

        [Header("Transfer Groups")]
        [Tooltip("Each group defines a source, target selection, and blendshape set to transfer.")]
        public TransferGroup[] groups = new TransferGroup[] { new TransferGroup() };

        /// <summary>
        /// A component just added (or reset) starts with one group that uses every shared setting, as + Group's groups do
        /// (2.0.97). The group's fields default to their own normals and penetration so that groups saved before the shared
        /// settings existed keep their values; a new group has nothing to keep, and its own copies made an edit of the shared
        /// Correct penetration and Recalculate normals miss it.
        /// </summary>
        /// 2026-11-21 (the owner): a new group's targets are Chosen Meshes and a Name Pattern, empty, so the user drops the
        /// outfit's meshes in: never every mesh under the avatar by surprise (a stray or bad mesh, long runs, one group per
        /// outfit). Only here and in + Group: the field's own default stays All, as groups saved without it read it.
        void Reset()
        {
            groups = new[] { new TransferGroup { overrideNormals = false, overridePenetration = false, targetMode = TargetMode.ManualAndRegex } };
            dataVersion = CurrentDataVersion;
        }

        /// <summary>
        /// Empty, and here only for the checkbox in the component's header (U6-4, 2026-11-20). Unity 6 draws that checkbox on
        /// every script component; Unity 2022 only on one with OnEnable, Start, Update or the like. With this, both versions
        /// show it, and an unticked component is left out of the upload (ComponentUpload; the owner: "Skip it at upload").
        /// </summary>
        void OnEnable() { }

        /// <summary>
        /// The version of this component's data, for the editor's one-time upgrade (ShapeTransferUpgrade). 0: saved before
        /// 2.0.98 (the field is missing, so it reads 0). 1: every group's Recalculate normals uses the shared setting, Off.
        /// 2 (2.0.99): every group holds its own settings; the component's settings fields below, from Transfer Method to
        /// Penetration, are no longer read, except by that upgrade. 3 (2.1.0): Active shapes from the scene. 4 (2.1.0): a mask
        /// writes where it is painted; a group saved with one had its Invert flipped to keep its result. 5 (2.1.0): Legs spread
        /// and Smooth far from the source's start and surface distance, Off and 0 for a group saved before (its result unchanged).
        /// 6 (2.1.0): Smooth far from the source always measures to the surface (the switch is gone; the owner: built in).
        /// 7 (2.1.0): two experimental switches, Off: weight-aware matching's gate, Correct penetration's still vertices.
        /// 8 (2.1.0): both switches removed (no longer read); Active shapes from the scene recorded for the upload.
        /// 9 (2.1.0): a shape to transfer can be inverted (<see cref="BlendShapeEntry.inverted"/>); a group saved before has none.
        /// 10 (2.1.0, 2026-11-24): Find shrink keys by shape (<see cref="TransferGroup.shrinkByShape"/>), Off for a group saved
        /// before; a ticked shrink key is transferred now, so a group saved before has the ones it ticked unticked (they were
        /// refused then).
        /// 11 (2.1.0, 2026-11-24): Shrink keys ▸ Name (<see cref="TransferGroup.shrinkByName"/>), on, as every group found them.
        /// </summary>
        [HideInInspector] public int dataVersion;

        /// <summary>The data version a component made now has.</summary>
        public const int CurrentDataVersion = 11;

        [Header("Transfer Method")]
        [Tooltip("PointCloudHeat: heat diffusion on merged point cloud (no source topology needed). " +
                 "SurfaceProjection: project target vertices onto source mesh surface + biharmonic inpaint (more accurate, requires source mesh topology).")]
        public TransferMethod transferMethod = TransferMethod.SurfaceProjection;

        [Tooltip("Legacy setting for how vertex positions transform to world space. " +
                 "BindPose (default) uses bone bind poses, RestPose uses raw mesh " +
                 "vertices, and RendererTransform uses the renderer's transform.")]
        public VertexTransformMode vertexTransformMode = VertexTransformMode.BindPose;

        [Tooltip("Ray-cast through source mesh to detect occluded projections (e.g. chest-to-back bleed). " +
                 "Occluded vertices are treated as free in the biharmonic solve.")]
        public bool visibilityFiltering = true;

        [Tooltip("Anchor distance in meters: vertices closer than this copy source deltas, " +
                 "while farther vertices use the smooth solve. Set to 0 for auto (75th-percentile " +
                 "target-to-source distance times Anchor Auto Multiplier per target).")]
        public float anchorDistance = 0f;

        [Tooltip("Multiplier for the auto-detected anchor threshold when Anchor Distance is 0 (auto). " +
                 "Auto threshold = 75th-percentile target\u2192source distance \u00d7 this value. " +
                 "Higher = more vertices anchored (less inpainting). Default 2.")]
        [Range(1f, 6f)]
        public float anchorAutoMultiplier = 2f;

        [Header("Weight-Aware Matching")]
        [Tooltip("Surface Projection only. When a target vertex's closest source match has incompatible " +
                 "bone weights, search nearby source triangles for a better weight-compatible match.")]
        public bool weightAwareMatching = false;

        [Tooltip("Minimum bone-weight similarity to accept a match. Lower = more permissive, higher = stricter.")]
        [Range(0f, 1f)]
        public float weightMatchThreshold = 0.6f;

        [Tooltip("Amplified penalty for source weight on penalized bones when the target vertex has zero " +
                 "weight on that bone. Higher = stronger rejection.")]
        [Range(1f, 10f)]
        public float weightMatchForeignPenalty = 6f;

        [Tooltip("Comma-separated bone-name substrings to penalize during weight-aware matching. " +
                 "Prefix an entry with '=' for exact bone-name matching. Example: \"breast,=Hips\".")]
        public string weightMatchPenalizedBones = "breast";

        [Header("Heat Solver")]
        [Tooltip("Neighborhood size for point cloud heat solver.")]
        [Range(10, 120)]
        public int nNeighbors = 30;

        [Tooltip("Diffusion strength for heat solver (1.0 default).")]
        public double tCoef = 1.0;

        [Tooltip("Merge co-located vertices (UV seam/hard edge splits) for consistent matching.")]
        public bool weldVertices = true;

        [Tooltip("Distance threshold for vertex welding (meters in world space). Lower values are stricter. Default 0.00001.")]
        public float weldDistance = 1e-5f;

        // 2.1.0, seventh round: never a shared setting; the field exists because every group setting has one here (the upgrade reads them).
        // On by default since the ninth round, as a group.
        [HideInInspector]
        public bool outfitAsOneMesh = true;
        // 2.1.0, data version 5: never shared settings; here because every group setting has a field here (the upgrade reads them).
        [HideInInspector] public bool legsSpread = false;
        [HideInInspector] public float legSpreadDegrees = 10f;
        [HideInInspector] public float distanceSmoothStart = 0f;

        /// <summary>
        /// The prefab roots below the avatar (its outfits), recorded just before the upload copies the avatar (2.1.0, a test).
        /// The copy is no prefab instance, so Outfit as one mesh could not tell its outfits apart; a reference to an object
        /// inside the avatar is carried over to the copy's object. Not a setting.
        /// </summary>
        [HideInInspector]
        public Transform[] outfitRoots = new Transform[0];

        [Header("Filtering")]
        [Tooltip("Remove blendshapes where max vertex displacement is below threshold.")]
        public bool stripEmptyShapes = true;

        [Tooltip("Max displacement cutoff for empty shape stripping.")]
        public float emptyThreshold = 0.0001f;

        [Tooltip("Clamp each target vertex's displacement to this multiple of the nearest source vertex's displacement. Prevents bleed from distant blendshape regions. 0 = disabled, 2 = allow up to 2x nearest source.")]
        public float sourceClampFactor = 0f;

        [Header("Smoothing")]
        [Tooltip("Spatial smoothing passes (0 = off). Each pass averages a vertex's offset with nearby vertices within three average edge lengths, including across separate layers.")]
        [Range(0, 10)]
        public int smoothIterations = 0;

        [Tooltip("Blend strength per smoothing iteration (0 = no effect, 1 = full neighbor average).")]
        [Range(0f, 1f)]
        public float smoothStrength = 0.5f;

        [Tooltip("Smooth far from the source: spatial smoothing that grows with a vertex's distance from the nearest source vertex.")]
        public bool distanceSmoothEnabled = true;

        [Tooltip("Smooth far from the source: the distance from the source, in meters, past which smoothing starts. Nearer vertices stay sharp.")]
        public float distanceSmoothRadius = 0.01f;

        [Tooltip("Falloff curve shape for distance-based smoothing (0 = sharp transition, 1 = very gradual).")]
        [Range(0f, 1f)]
        public float distanceSmoothFalloff = 0.5f;

        [Tooltip("Smooth far from the source: smoothing passes.")]
        [Range(1, 10)]
        public int distanceSmoothIterations = 2;

        [Tooltip("Fade displacements to zero beyond this distance from nearest source vertex (0 = disabled).")]
        public float distanceAttenuationRadius = 0f;

        [Tooltip("Sharpness of the distance attenuation falloff curve (0 = sharp cutoff, 1 = very gradual).")]
        [Range(0f, 1f)]
        public float distanceAttenuationFalloff = 0.5f;

        [Tooltip("Center plane axis to preserve at 0 (0 = X, 1 = Y, 2 = Z).")]
        [Range(0, 2)]
        public int centerSmoothAxis = 0;

        [Tooltip("Distance from the center plane in meters within which axis offsets fade to zero, keeping center vertices on the plane (0 = off).")]
        public float centerSmoothFalloff = 0.01f;

        [Header("Normals (default)")]
        [Tooltip("Experimental default for groups that do not override it. Recomputes blendshape " +
                 "normal deltas on displaced geometry; when disabled (default), normal deltas are " +
                 "zeroed like Unity's Legacy Blendshape Normals. Most VRChat avatars keep this off.")]
        public bool recalculateNormals = false;

        [Header("Penetration (default)")]
        [Tooltip("Default for groups that don't override it. When enabled, target vertices that clip into " +
                 "the displaced source surface are pushed outward along the interpolated source normal.")]
        public bool correctPenetration = true;

        [Tooltip("Default minimum clearance (meters). Increase in small increments to prevent clipping.")]
        public float penetrationClearance = 0.003f;

        [Tooltip("Smart: skip vertices already clipping in rest pose. AlwaysCorrect: correct all penetrating vertices.")]
        public PenetrationMode penetrationMode = PenetrationMode.Smart;

        // No longer read: every transfer writes a new mesh version and never overwrites a file (BlendShapeWriter,
        // since 2.0.30). Kept so saved components load; the inspector no longer shows it (2.0.90).
        [Tooltip("No longer used: every transfer writes a new mesh version and never overwrites a file.")]
        public bool overwriteGeneratedAssets = true;

        [Tooltip("Destination folder inside Assets for new mesh versions. Leave empty to save in a Bavi-Generated folder beside each model.")]
        public string outputFolder = "";
    }
}
