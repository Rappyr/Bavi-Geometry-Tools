using BaviGeometry.Native;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using BaviGeometry.Common;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// All settings needed to execute a blendshape transfer.
    /// </summary>
    public class TransferRequest
    {
        public SkinnedMeshRenderer SourceRenderer;
        public List<TargetInfo> Targets;
        public BlendShapeData[] SourceBlendShapes;
        public List<int> SelectedShapeIndices;

        /// <summary>
        /// Source blendshapes held at a weight (0 to 100) while the targets are measured against the source (2.1.0): the
        /// source is read as its mesh plus these, for clothing made to fit a shape that is set (heels). A held shape is
        /// not transferred. Null or empty: the source mesh as it is.
        /// </summary>
        public List<BlendShapeActivation> SourceShapesHeld;

        /// <summary>
        /// The targets' active shapes (2.1.0, Active shapes), one row per mesh: each target is measured with its own rows on
        /// and every other shape at 0, less shrink keys and the names this transfer writes onto it
        /// (<see cref="ActiveShapes.Target"/>). Null or empty: every target at 0, as before.
        /// </summary>
        public List<TargetShapeActivation> TargetShapesActive;

        /// <summary>
        /// False: Active Shapes ▸ Auto with Shrink keys ▸ Name off (2026-11-24), so a shrink key by name the rows hold stays on
        /// while measuring. True in Manual.
        /// </summary>
        public bool ShrinkByName = true;

        /// <summary>
        /// Transfer Inverted (2026-11-21, the owner): source shapes kept on while measuring (at their Active Shapes weight,
        /// else 100) whose inverted shape, <c>name + "_inverted"</c>, is written instead of the shape. Null or empty: none.
        /// </summary>
        public List<string> InvertedShapes;

        /// <summary>
        /// Every ticked source shape on while measuring (above 0) is written inverted too, onto each target without a shape of
        /// its name (the owner, 2026-11-21: a ticked active shape was skipped, and nothing else was done with it). False: only
        /// <see cref="InvertedShapes"/>.
        /// </summary>
        public bool InvertActiveShapes = true;

        /// <summary>Set by the run: each inverted shape's written name and the shape it inverts.</summary>
        internal Dictionary<string, string> InvertedFrom;

        // Transfer method
        public TransferMethod Method = TransferMethod.PointCloudHeat;

        // Vertex transform mode
        public VertexTransformMode TransformMode = VertexTransformMode.BindPose;   // 2.1.0: as the component and the window (it was Renderer Transform)

        // Surface projection settings
        /// <summary>Enable ray-cast visibility filtering. Projections that pass through
        /// intervening source geometry get zero confidence (prevents chest→back bleed).</summary>
        public bool VisibilityFiltering = true;

        /// <summary>Anchor distance (meters). Target vertices closer than this to the source
        /// surface are pinned (λ=1). Farther vertices are free (λ=0) and filled by biharmonic
        /// extrapolation. 0 = auto: the 75th percentile of the target-to-source distances × <see cref="AnchorAutoMultiplier"/>,
        /// per target.</summary>
        public float AnchorDistance = 0f;

        /// <summary>Multiplier for the auto-detected anchor threshold when AnchorDistance is 0.
        /// Auto threshold = p75 target→source distance × this value. Default 2.</summary>
        public float AnchorAutoMultiplier = 2f;

        // Matching
        public bool WeldVertices = true;
        public float WeldDistance = 1e-5f;

        /// <summary>
        /// Outfit as one mesh (2.1.0, seventh round; On by default since the ninth round): the targets of one outfit are matched, solved, smoothed
        /// and corrected as one mesh, then each renderer gets its own part of the offsets in its own mesh space. One outfit
        /// is one heading of <see cref="MeshPickerGroup.Build"/>; meshes of different outfits stay apart. Off: each target
        /// alone, exactly as before. See <see cref="OutfitMesh"/>.
        /// </summary>
        public bool OutfitAsOneMesh = true;

        // Heat Solver
        public int NNeighbors = 30;
        public double TCoef = 1.0;

        // Global displacement multiplier (1.0 = no change)
        public float DisplacementScale = 1.0f;

        // Per-shape multipliers
        public Dictionary<string, float> ShapeMultipliers = null;

        // Smoothing (optional post-transfer)
        public int SmoothIterations = 0;
        public float SmoothStrength = 0.5f;
        public bool DistanceSmoothEnabled = true;
        public float DistanceSmoothRadius = 0.01f;
        public float DistanceSmoothFalloff = 0.5f;
        public int DistanceSmoothIterations = 2;
        /// <summary>Smooth far from the source: nearer than this (metres) a vertex is left as it is; full at <see cref="DistanceSmoothRadius"/> (2.1.0).</summary>
        public float DistanceSmoothStart = 0f;
        /// <summary>
        /// Legs spread (2.1.0, Bind Pose only): the matching and every step that works by place see the source and the targets
        /// with the upper legs turned outward by <see cref="LegSpreadDegrees"/> (<see cref="LegSpreadPlaces"/>).
        /// </summary>
        public bool LegsSpread = false;
        public float LegSpreadDegrees = 10f;
        public float DistanceAttenuationRadius = 0f;
        public float DistanceAttenuationFalloff = 0.5f;
        public int CenterSmoothAxis = 0;
        public float CenterSmoothFalloff = 0.01f;



        // Clean-up
        public float SourceClampFactor = 0f;

        // Normals
        /// <summary>
        /// When false (default), blendshape normal/tangent deltas are zeroed out,
        /// matching Unity's "Legacy Blendshape Normals" behavior used by most VRChat avatars.
        /// When true, normals are recomputed on displaced geometry and stored as deltas.
        /// </summary>
        public bool RecalculateNormals = false;

        // Penetration correction
        /// <summary>
        /// When true, target vertices that clip into the displaced source surface after smoothing
        /// are pushed outward along the interpolated source normal.
        /// </summary>
        public bool CorrectPenetration = false;

        /// <summary>
        /// Minimum clearance (meters) between target vertices and the displaced source surface.
        /// </summary>
        public float PenetrationClearance = 0.003f;

        /// <summary>
        /// Controls how pre-existing rest-pose clipping is handled during penetration correction.
        /// Smart (default) skips vertices that already clip in rest pose.
        /// </summary>
        public PenetrationMode PenetrationMode = PenetrationMode.Smart;

        // Weight-aware source matching
        /// <summary>
        /// When enabled, vertices whose closest source match has poor bone-weight similarity
        /// are re-searched via K-closest candidates to find a weight-compatible source triangle.
        /// </summary>
        public bool WeightAwareMatching = false;

        /// <summary>
        /// Minimum direct-mapped dot product between source and target bone weights to accept a match.
        /// Lower = more permissive. Range 0–1.
        /// </summary>
        public float WeightMatchThreshold = 0.6f;

        /// <summary>
        /// Amplified penalty multiplier for source weight on penalized bones (matched by name)
        /// when the target vertex has zero weight on that bone. Higher = stronger rejection.
        /// At 3×, 30% penalized weight reduces score by 90%.
        /// </summary>
        public float WeightMatchForeignPenalty = 6f;

        /// <summary>
        /// Comma-separated bone name substrings to penalize. Source weight on bones matching
        /// these patterns is heavily penalized when the target vertex doesn't use that bone.
        /// Case-insensitive. Example: "breast,butt" penalizes Breast_L, Breast_R, Butt, etc.
        /// </summary>
        public string WeightMatchPenalizedBones = "breast";

        // Filtering
        public bool StripEmptyShapes = true;
        public float EmptyThreshold = 0.0001f;
        public bool SkipExisting = true;
        public bool OverrideExisting = false;

        /// <summary>
        /// When true, runs the (expensive) point-cloud diagnostics scan on the merged
        /// source+target cloud at the start of every transfer (coincident-pair scan,
        /// average source-distance scan). Off by default — enable only when troubleshooting
        /// degenerate geometry or singular Laplacian failures.
        /// </summary>
        public bool VerboseDiagnostics = false;

        public void SetOverrideMode(bool overrideBlendshapes)
        {
            SkipExisting = !overrideBlendshapes;
            OverrideExisting = overrideBlendshapes;
        }

        // Output
        public bool IsBuildMode = false;
        /// <summary>
        /// The viewer's preview (2.0.107, Docs/38): the shapes are computed with every setting and returned in
        /// <see cref="TransferResult.Previews"/>; no file is written, no renderer changes, no mesh is reimported, no run
        /// log is kept. Run it through <see cref="ShapeTransferService.Preview"/>.
        /// </summary>
        public bool PreviewOnly = false;

        /// <summary>A preview's record of what Correct penetration moved, per shape, for the target being run (split vertices).</summary>
        internal System.Collections.Concurrent.ConcurrentDictionary<string, Vector3[]> PreviewCorrections;
        /// <summary>A preview's record of what each smoothing step moved, per shape (<see cref="SmoothingSteps"/>, 2.1.0).</summary>
        internal System.Collections.Concurrent.ConcurrentDictionary<string, float[][]> PreviewSmoothing;

        /// <summary>A shallow copy (the lists and arrays are shared): what <see cref="ShapeTransferService.Preview"/> changes.</summary>
        internal TransferRequest Copy() => (TransferRequest)MemberwiseClone();
        public string OutputFolder = null;
        public bool OverwriteGeneratedAssets = true;

        /// <summary>
        /// Optional mask. When set, target vertices in the painted region receive the
        /// full transferred delta and unpainted ones keep zero displacement (2.1.0:
        /// painted = written, as the Mask row says; Invert swaps them). Soft mask
        /// values produce a linear blend. Resolved per-target via <see cref="TransferMaskResolver"/>.
        /// </summary>
        public TransferMaskSpec MaskSpec;

        /// <summary>
        /// Optional per-renderer override for the mesh to resolve the mask
        /// against. Use when the caller (e.g. <c>ShapeTransferWindow</c>)
        /// reverts the renderer's <c>sharedMesh</c> to its FBX-original before
        /// invoking the transfer, but the user actually painted the mask on a
        /// previously-generated lineage variant whose sidecar lives next to
        /// that asset. Keys are <see cref="SkinnedMeshRenderer"/> so the
        /// service can match per-target without depending on instance IDs.
        /// </summary>
        public System.Collections.Generic.Dictionary<UnityEngine.SkinnedMeshRenderer, UnityEngine.Mesh> MaskMeshOverrides;

        /// <summary>
        /// APPLY AGAIN KEEPS THE SLIDERS (2.1.0, Docs/46 "Shape sliders"): each target's slider values by shape name, read
        /// before the component's Apply reverted its last apply. That step drops a shape only the earlier output had
        /// (Shirt_v2's Belly_big at 60 went to 0 on Shirt_v3); every write of the run gives each shape this value first.
        /// Filled by the component's Apply before its revert (and by <see cref="BlendShapeWriter.ReturnToOriginal"/> when
        /// asked); null: the values the renderer shows. The window's Apply needs none since 2026-11-20: it writes onto the
        /// mesh the renderer shows, so the sliders are never dropped on the way.
        /// </summary>
        public System.Collections.Generic.Dictionary<UnityEngine.SkinnedMeshRenderer, System.Collections.Generic.Dictionary<string, float>> CarriedWeights;

        /// <summary>The values <see cref="CarriedWeights"/> holds for <paramref name="renderer"/>, or null.</summary>
        internal System.Collections.Generic.IReadOnlyDictionary<string, float> CarriedWeightsOf(UnityEngine.SkinnedMeshRenderer renderer) =>
            renderer != null && CarriedWeights != null && CarriedWeights.TryGetValue(renderer, out var w) ? w : null;

        // ── Never stall (2.0.97; the owner: the component must not stall on bad geometry at upload) ──

        /// <summary>
        /// How long one target mesh may take, in seconds, before it is skipped with nothing written for it and the next
        /// target runs (0: no limit). A normal target takes well under a second to a few tens of seconds; bad geometry
        /// that still slips past the guards (<see cref="ShapeTransferService"/>) stops here instead of stalling the upload.
        /// </summary>
        public float TargetTimeLimitSeconds = DefaultTargetTimeLimitSeconds;

        public const float DefaultTargetTimeLimitSeconds = 120f;

        /// <summary>
        /// Called before each target with its name and how far the run is (0 to 1). Return true to stop: the targets
        /// written so far are kept, the rest are skipped. The window, the component's Apply and the build hook show it as
        /// a progress bar with Cancel; null runs without one (tests).
        /// </summary>
        public System.Func<string, float, bool> Progress;

        /// <summary>The current target's stop signal: its time limit, set by the service for each target.</summary>
        internal System.Threading.CancellationToken TargetCancellation;
    }
}
