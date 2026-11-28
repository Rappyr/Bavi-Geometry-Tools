using BaviGeometry.Native;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using BaviGeometry.Common;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.WeightTransfer
{
    public class WeightTransferRequest
    {
        public SkinnedMeshRenderer SourceRenderer;
        public List<WeightTransferTarget> Targets;

        // Method (default: SurfaceProjection — pre-factored biharmonic solver, faster & higher fidelity than HeatDiffusion)
        public WeightTransferMethod Method = WeightTransferMethod.SurfaceProjection;

        // Matching. NOT READ: both solvers always weld split vertices (SurfaceProjectionWeightSolver,
        // WeightHeatSolver: MeshDataExtractor.ComputeWeldMap). The window's toggle did nothing and went in 2.0.90.
        public bool WeldVertices = true;

        // Position extraction
        public PositionMode PositionMode = PositionMode.BakedPose;   // 2.1.0: the most reliable result (the owner)
        /// <summary>
        /// The pose the meshes are measured in, with Baked Pose (2.1.0, thirteenth round; <see cref="BaviGeometry.Common.TransferPose"/>):
        /// Scene, today's result bit for bit; Default pose or Legs spread, on a hidden copy of the skeleton.
        /// </summary>
        public TransferPose TransferPose = TransferPose.Scene;
        /// <summary>How far each upper leg turns outward with <see cref="TransferPose.LegsSpread"/>, in degrees.</summary>
        public float LegSpreadDegrees = 10f;

        // Heat Solver
        public int NNeighbors = 100;
        public double TCoef = 10.0;

        // Surface Projection
        public float AnchorDistance = 0f;
        public float AnchorAutoMultiplier = 2f;
        // Auto's anchor distance is never below this (2.1.0, twentieth round; the owner's floor for clothing on the skin).
        public float AnchorAutoFloor = 0.005f;
        public bool VisibilityFiltering = true;
        // The match checks beside Visibility filtering (2.1.0, twentieth round: from Settings ▸ Smoothing ▸ Experimental into
        // the core, page 44): a vertex whose match tears from its neighbours', or faces away from it, is filled in instead.
        // Surface Projection only (WeightExperiments). The tear check is on: measured smoother at no cost (page 06).
        public bool TearCheck = true;
        public float TearMaxStretch = 5f;
        public bool NormalCheck = false;
        public float NormalMaxAngle = 60f;
        // No row in the window (page 44: they changed nothing measured); kept for an outfit that shows the need.
        public bool SoftAnchors = false;
        public bool SmoothFourBoneLimit = false;

        // Weight settings
        public float MinWeight = 0.001f;

        // Proximity Blend
        public bool ProximityBlendEnabled = false;
        public ProximityBlendMode ProximityBlendMode = ProximityBlendMode.NearestFaceInterpolated;
        public float ProximityCloseThreshold = 0.005f;
        public float ProximityFarThreshold = 0.05f;

        // Cross-Side Suppression
        public bool CrossSideSuppressionEnabled = true;
        public float CrossSideCenterWidth = 0.005f;
        public float CrossSideBoneCenterThreshold = 0.01f;
        public float CrossSideSampleRadius = 0.15f;

        // Weight Smoothing
        public bool SmoothingEnabled = true;
        public SmoothingMode SmoothingMode = SmoothingMode.Spatial;
        public int SmoothingIterations = 2;
        public float SmoothingStrength = 0.5f;
        public float SpatialSmoothRadius = 0.01f;
        public float SmoothingDistanceLimit = 0.05f;
        // Weight smoothing ▸ Smooth filled-in vertices (2.1.0, twentieth round, from Experimental; on in the Smoother preset).
        public bool SmoothFilledIn = false;

        // Center smoothing (2.1.0, twentieth round: "Mirror smoothing" until then; the owner: "technically both are Center
        // Smoothing"). Its first pass evens each vertex near x = 0 out with its mirror vertex (the code keeps the name Mirror);
        // on by default, within MirrorReach of the center (the band; 0 is the whole mesh).
        public bool MirrorSmoothingEnabled = true;
        public float MirrorSmoothingStrength = 0.5f;
        public float MirrorTolerance = 0.001f;
        public float MirrorReach = 0.05f;

        // Center smoothing ▸ Second pass in a region (2.1.0, fifteenth round as "Smooth across the center"; code: CentrePass):
        // a wider smoothing across the center in a region (the breast bones by name, or a mask group). On by default.
        public bool CentrePassEnabled = true;
        public CentreRegion CentrePassRegion = CentreRegion.Bones;
        public string CentrePassBones = "breast, bust, boob, oppai, mune";
        public string CentrePassGroup = "";
        public float CentrePassReach = 0.05f;
        public float CentrePassRadius = 0.03f;
        public float CentrePassStrength = 0.5f;
        public int CentrePassPasses = 2;
        // Bones: how far round the bones' weight the region reaches, fading to none.
        public float CentrePassWiden = 0.03f;
        // The second pass grows from none on the body to full at this distance from it (2.1.0, twenty-first round; the owner:
        // "a distance limit to the second pass center smoothing that falls off"), so clothing on the skin keeps the body's
        // weights between the breasts. 0: the same everywhere.
        public float CentrePassDistanceLimit = 0.02f;

        // Preserved Bones
        public PreservedBoneMode PreservedBoneMode = PreservedBoneMode.PreserveUnmatched;
        public bool SmoothPreservedBones = false;

        /// <summary>
        /// Matching ▸ Lock (2.1.0, glove-finger build; <see cref="BoneLock"/>): the target bones that keep the outfit's own
        /// weights, by group (Fingers, Hands, Toes, from the source's humanoid Animator) and by name. Null or empty: none. Not
        /// part of a preset, like the mask.
        /// </summary>
        public BoneLock Lock;

        // Smoothing across the mask boundary (Item 5 — soft transition aid)
        public bool SmoothAcrossMask = false;

        // Physics
        public GameObject AvatarRoot;
        public HashSet<string> AdditionalPhysBoneNames;

        // Output. IsBuildMode has no caller: Weight Transfer has no on-build component.
        public bool IsBuildMode = false;
        /// <summary>
        /// Generate (2.1.0, fourteenth round; the owner: "Generate and Apply should replace the singular Transfer Weights
        /// button"): solve and keep the result in memory for the viewer, write no file and change no renderer.
        /// <see cref="WeightTransferService.Apply"/> then writes exactly what was generated.
        /// </summary>
        public bool PreviewOnly = false;
        // A folder inside Assets (the root of the generated layout), or null/empty: Bavi-Generated beside each
        // target's model (GeneratedLayout, Docs/36; 2.0.92).
        public string OutputFolder = null;

        // Per-vertex mask (legacy; bypassed when MaskSpec is set)
        public float[] TransferMask = null;

        // Named mask resolved per-target from each renderer's vertex group sidecar.
        // null (default) preserves legacy behavior — service treats every vertex
        // as transferable and falls back to TransferMask if provided.
        public TransferMaskSpec MaskSpec = null;

        /// <summary>
        /// The source's active shapes (2.1.0, the window's Active shapes box, shared with Advanced Shape Transfer): the
        /// source is measured with these on and every other shape at 0, in both position modes
        /// (WeightTransferService.ExtractPositions). Until 2.1.0 this field was never read: the window's Blendshape
        /// Activation section did nothing (nor before the 2026-09 refactor) and went in 2.0.90.
        /// </summary>
        public List<BlendShapeActivation> SourceBlendShapes;

        /// <summary>The targets' active shapes, one row per mesh (2.1.0): each target is measured with its rows on and every other shape at 0.</summary>
        public List<TargetShapeActivation> TargetShapesActive;

        /// <summary>
        /// False: Active Shapes ▸ Auto with Shrink keys ▸ Name off (2026-11-24), so a shrink key by name the rows hold stays on
        /// while measuring. True in Manual.
        /// </summary>
        public bool ShrinkByName = true;

        // Diagnostics
        public bool VerboseLogging = false;
    }
}
