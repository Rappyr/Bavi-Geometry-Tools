using System;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// A self-contained transfer group: source, target selection, blendshape selection, and (2.0.99) every setting that
    /// depends on them. The override flags below are from before 2.0.99, when the component held shared settings: the
    /// editor's upgrade reads them once to write the values each group ran with into its own fields (GroupSettings).
    /// </summary>
    [Serializable]
    public class TransferGroup
    {
        [Tooltip("Display name for this group in the inspector.")]
        public string groupName = "New Group";

        public bool enabled = true;

        [Tooltip("The SkinnedMeshRenderer that contains the blendshapes to transfer.")]
        public SkinnedMeshRenderer sourceRenderer;

        [Tooltip("All: targets every skinned mesh under the avatar except the source, EditorOnly objects, and Excluded Targets. " +
                 "ManualAndRegex (Chosen Meshes and a Name Pattern): targets meshes matching Target Regex plus Manual Targets.")]
        public TargetMode targetMode = TargetMode.All;

        [Tooltip("Target renderers added manually (used when Target Mode is Chosen Meshes and a Name Pattern).")]
        public SkinnedMeshRenderer[] manualTargets = new SkinnedMeshRenderer[0];

        [Tooltip("A regular expression on mesh object names that adds every matching skinned mesh under the avatar " +
                 "(Target Mode: Chosen Meshes and a Name Pattern). Empty: only Manual Targets.")]
        public string targetRegex = "";

        // 2.0.112 (the owner: "an exclusion based system where we only put in meshes that we should exclude"). A group
        // saved before it has no such field and loads with the empty list, so it transfers onto the same meshes.
        [Tooltip("Meshes excluded from Target Mode All (along with the source and EditorOnly " +
                 "objects). Preserved but ignored in Chosen Meshes and a Name Pattern mode.")]
        public SkinnedMeshRenderer[] excludedTargets = new SkinnedMeshRenderer[0];

        [Tooltip("The shapes to transfer, by name, each with its own multiplier. Empty: the group is skipped.")]
        public BlendShapeEntry[] blendShapes = new BlendShapeEntry[0];

        // 2.1.0: what the source looks like while it is measured. A group saved before has none: the source at its mesh.
        [Tooltip("Source blendshapes held active during matching, useful " +
                 "for outfits sculpted to a specific body shape (such " +
                 "as Heels at 100). Held shapes are not transferred.")]
        public HeldShape[] heldShapes = new HeldShape[0];

        // 2.1.0, Active shapes: the targets' shapes that are on while they are measured (every other is at 0). A group
        // saved before has none: its targets are measured at 0, as before.
        [Tooltip("Target blendshapes held active during transfer, one entry per mesh (such as fit keys " +
                 "matching a held source shape). All other shapes stay at 0, and shrink keys remain off.")]
        public TargetActiveShape[] targetActiveShapes = new TargetActiveShape[0];

        // 2.1.0, eleventh round (the owner: Active shapes should "copy the current active shapes" by default): On, the shapes
        // set in the scene are on while the group measures, and the two lists above are kept but not used. A group saved
        // with rows in its lists is upgraded to Off (ShapeTransferUpgrade, version 3).
        [Tooltip("On: uses blendshapes currently above 0 in the scene during matching (excluding " +
                 "transferred shapes, shrink keys, and part toggles). Off: uses the Active " +
                 "Shapes lists. Matching source shapes for active target shapes are also enabled.")]
        public bool activeFromScene = true;

        // 2026-11-24, Active Shapes ▸ Auto ▸ Shrink keys: Name (data version 11) and Shape (data version 10). In Auto, the shrink
        // keys found each way stay at 0 while measuring (ShrinkShapes). A group saved before has Name on and Shape off.
        [Tooltip("Auto: shrink keys found by name stay at 0.")]
        public bool shrinkByName = true;
        [Tooltip("Auto: shrink keys found by geometry (part of the body collapsing) stay at 0.")]
        public bool shrinkByShape = true;

        [Tooltip("Multiplier for the displacement distance of all shapes in this group.")]
        [Range(0.5f, 3f)]
        public float globalMultiplier = 1.0f;

        [Tooltip("When enabled, existing blendshapes on target meshes will be replaced.")]
        public bool overrideExistingBlendshapes = false;

        // ── Positions (2.0.99: per group; they were the component's only) ──
        // 2.1.0: BindPose by default (the owner: clothing imported with another rotation or scale fails in RestPose). A
        // group saved before keeps the mode it was saved with.
        [Tooltip("How vertex positions are evaluated. BindPose (default) applies skinning rest transforms, " +
                 "accounting for import rotation or scale differences. RestPose uses raw mesh vertices.")]
        public VertexTransformMode vertexTransformMode = VertexTransformMode.BindPose;
        [Tooltip("Weld split vertices (UV seams, hard edges) that lie within Weld Distance before the transfer.")]
        public bool weldVertices = true;
        public float weldDistance = 1e-5f;
        // 2.1.0, seventh round; On by default since the ninth round (the owner, once it was checked: the joined meshes keep
        // their geometry, OutfitAsOneMeshTests). Off transfers exactly as before the switch.
        [Tooltip("Matches, solves, smooths, and corrects all meshes of an outfit " +
                 "together as one mesh, then writes offsets back to each mesh so shared " +
                 "seams stay aligned. An outfit is one heading of the mesh picker.")]
        public bool outfitAsOneMesh = true;
        // 2.1.0, data version 5 (the owner): Legs spread. Off: as before. On (Bind Pose only): the matching and every step that
        // works by place (the smoothings, the distances, the centre plane, the correction's push) see the legs turned outward
        // by legSpreadDegrees, so the inner thighs part; the offsets and the clipping test stay in the real pose.
        [Tooltip("Match and smooth with the legs spread (Bind Pose only), so clothing between the thighs follows its own leg.")]
        public bool legsSpread = false;
        public float legSpreadDegrees = 10f;

        // ── Per-group transfer method override (before 2.0.99; read only by the upgrade) ──
        [Tooltip("Legacy setting that overrides the shared transfer method for this group.")]
        public bool overrideMethod = false;

        [Tooltip("Transfer method for this group (used when Override Method is enabled). " +
                 "PointCloudHeat works without source topology; SurfaceProjection is higher fidelity.")]
        public TransferMethod transferMethod = TransferMethod.SurfaceProjection;

        // Per-group method-specific settings — used only when Override Method is enabled.
        // Surface Projection:
        [Tooltip("Anchor distance in meters when overriding the method. Set to 0 for auto " +
                 "(75th-percentile target-to-source distance times Anchor Auto Multiplier per target).")]
        public float anchorDistance = 0f;
        [Range(1f, 6f)]
        public float anchorAutoMultiplier = 2f;
        public bool visibilityFiltering = true;
        // Point Cloud Heat:
        [Range(10, 120)]
        public int nNeighbors = 30;
        public double tCoef = 1.0;

        // ── Per-group smoothing overrides ──
        [Tooltip("When enabled, this group uses its own smoothing settings instead of the shared defaults.")]
        public bool overrideSmoothing = false;

        [Range(0, 10)]
        public int smoothIterations = 0;
        [Range(0f, 1f)]
        public float smoothStrength = 0.5f;
        public bool distanceSmoothEnabled = true;
        public float distanceSmoothRadius = 0.01f;
        [Range(0f, 1f)]
        public float distanceSmoothFalloff = 0.5f;
        [Range(1, 10)]
        public int distanceSmoothIterations = 2;
        // 2.1.0, data version 5 (the owner): Smooth far from the source starts at this distance (nearer: unchanged) and is full
        // at distanceSmoothRadius. 0: from the surface, as before.
        public float distanceSmoothStart = 0f;
        // 2.1.0, data version 6: the distance is always to the source's surface (data version 5 had a switch,
        // distanceSmoothToSurface, Off by default; a file that has it is read without it).
        public float distanceAttenuationRadius = 0f;
        [Range(0f, 1f)]
        public float distanceAttenuationFalloff = 0.5f;
        [Range(0, 2)]
        public int centerSmoothAxis = 0;
        public float centerSmoothFalloff = 0.01f;
        public float sourceClampFactor = 0f;

        // ── Per-group normal recalculation ──
        // 2.0.98: defaults false, the shared setting (Off). It defaulted true so that groups saved before the shared
        // settings existed kept their own value; the editor's one-time upgrade (ShapeTransferUpgrade, the owner's pick)
        // now sets every group to the shared setting, as Recalculate normals is experimental.
        [Tooltip("When enabled, this group uses its own normals setting instead of the shared default.")]
        public bool overrideNormals = false;

        [Tooltip("When enabled, blendshape normal deltas are recomputed on displaced geometry. " +
                 "When disabled (default), normal deltas are zeroed — matching Unity's 'Legacy Blendshape Normals' " +
                 "behavior. Most VRChat avatars should leave this OFF to avoid shading artifacts.")]
        public bool recalculateNormals = false;

        // ── Per-group penetration correction ──
        // Defaults true so existing groups keep applying their own penetration values after upgrade.
        [Tooltip("When enabled, this group uses its own penetration settings instead of the shared default.")]
        public bool overridePenetration = true;

        [Tooltip("When enabled, target vertices that would clip into the displaced source surface " +
                 "are pushed outward along the interpolated source normal. Runs after all smoothing passes.")]
        public bool correctPenetration = true;

        [Tooltip("Increase in small increments to prevent clipping.")]
        public float penetrationClearance = 0.003f;

        [Tooltip("Smart: skip vertices already clipping in rest pose (prevents bulging at intentional " +
                 "body-clothing overlaps). AlwaysCorrect: correct all penetrating vertices.")]
        public PenetrationMode penetrationMode = PenetrationMode.Smart;
        // 2.1.0, data version 7 only: Correct penetration's experimental Still vertices. Removed in version 8 (the owner: "didn't
        // help much if at all"). Not read; kept for version 8's step.
        [HideInInspector] public bool correctIdleVertices = false;

        // 2.1.0, data version 8: Active shapes from the scene, recorded when an upload is asked for, before the SDK copies the
        // avatar and before Modular Avatar sets the outfits' Shape Changers on it (ActiveShapesRecord). The upload reads these
        // instead of the copy, so it measures with the shapes the editor showed (the outfits the group writes worn, the
        // avatar's others not). Not a setting; valid only for the upload that recorded it (sceneRecord, a token).
        [HideInInspector] public string sceneRecord = "";
        [HideInInspector] public HeldShape[] sceneSource = new HeldShape[0];
        [HideInInspector] public TargetActiveShape[] sceneTargets = new TargetActiveShape[0];

        // ── Per-group weight-aware matching override ──
        [Tooltip("When enabled, this group uses its own weight-aware matching settings instead of the shared defaults.")]
        public bool overrideWeightMatching = false;

        public bool weightAwareMatching = false;
        [Range(0f, 1f)]
        public float weightMatchThreshold = 0.6f;
        [Range(1f, 10f)]
        public float weightMatchForeignPenalty = 6f;
        public string weightMatchPenalizedBones = "breast";
        // 2.1.0, data version 7 only: weight-aware matching's experimental gate. Removed in version 8 (the owner tried it: "all
        // resulted in worse result effectively disabling weight-aware"). Not read; kept so version 8's step can name the groups
        // that had it on.
        [HideInInspector] public bool weightMatchGate = false;
        [HideInInspector] public float weightMatchGateStart = 0.005f;
        [HideInInspector] public float weightMatchGateFull = 0.02f;

        // ── Per-group transfer mask override ──
        [Tooltip("When enabled, this group uses its own transfer mask settings instead of the shared mask.")]
        public bool overrideMask = false;

        [Tooltip("Vertex group name on the target meshes used to attenuate transfer. " +
                 "Empty disables the mask for this group.")]
        public string maskName = "";

        [Tooltip("Invert the mask (transfer where the mask is 0 instead of where it is 1).")]
        public bool maskInvert = false;

        [Tooltip("When enabled, target meshes that don't have a vertex group with the named mask are skipped entirely for this group.")]
        public bool maskSkipMissing = false;
    }
}
