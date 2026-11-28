namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// The complete processing configuration for a blendshape transfer — every knob that
    /// influences the result, independent of <i>what</i> is transferred (source / targets /
    /// shape selection) or <i>where</i> it goes (output folder, build vs. editor, mask).
    ///
    /// Both UIs assemble one of these and call <see cref="ApplyTo"/>: the interactive
    /// <c>ShapeTransferWindow</c> builds it from its fields, and the build/component path
    /// (<c>ShapeTransferService.BuildRequestFromGroup</c>) builds it by resolving each
    /// group's overrides against the component's shared defaults. The request-field mapping
    /// therefore lives in exactly one place and cannot drift between the two paths — the gap
    /// this type was introduced to close (see Docs/transfer_component_parity.md).
    ///
    /// Defaults mirror <see cref="TransferRequest"/>'s defaults so an all-default settings
    /// object produces an all-default request.
    /// </summary>
    public class ShapeTransferSettings
    {
        // ── Method / matching ──
        public TransferMethod Method = TransferMethod.PointCloudHeat;
        public VertexTransformMode TransformMode = VertexTransformMode.BindPose;   // 2.1.0: as the component and the window
        public bool VisibilityFiltering = true;
        public float AnchorDistance = 0f;
        public float AnchorAutoMultiplier = 2f;
        public bool WeldVertices = true;
        public float WeldDistance = 1e-5f;
        public bool OutfitAsOneMesh = true;   // 2.1.0, seventh round; On by default since the ninth round
        public int NNeighbors = 30;
        public double TCoef = 1.0;

        // ── Weight-aware matching ──
        public bool WeightAwareMatching = false;
        public float WeightMatchThreshold = 0.6f;
        public float WeightMatchForeignPenalty = 6f;
        public string WeightMatchPenalizedBones = "breast";

        // ── Displacement / smoothing ──
        public float DisplacementScale = 1.0f;
        public int SmoothIterations = 0;
        public float SmoothStrength = 0.5f;
        public bool DistanceSmoothEnabled = true;
        public float DistanceSmoothRadius = 0.01f;
        public float DistanceSmoothFalloff = 0.5f;
        public int DistanceSmoothIterations = 2;
        public float DistanceSmoothStart = 0f;
        public bool LegsSpread = false;
        public float LegSpreadDegrees = 10f;
        public float DistanceAttenuationRadius = 0f;
        public float DistanceAttenuationFalloff = 0.5f;
        public int CenterSmoothAxis = 0;
        public float CenterSmoothFalloff = 0.01f;
        public float SourceClampFactor = 0f;

        // ── Normals / penetration ──
        public bool RecalculateNormals = false;
        public bool CorrectPenetration = false;
        public float PenetrationClearance = 0.003f;
        public PenetrationMode PenetrationMode = PenetrationMode.Smart;

        // ── Output filtering / existing-shape policy ──
        public bool StripEmptyShapes = true;
        public float EmptyThreshold = 0.0001f;
        public bool OverrideExisting = false;

        /// <summary>
        /// Copy every processing knob onto <paramref name="request"/>. The caller is still
        /// responsible for the non-settings fields: source, targets, shapes, selected indices,
        /// per-shape multipliers, mask spec/overrides, output folder, and build-mode flags.
        /// </summary>
        public void ApplyTo(TransferRequest request)
        {
            if (request == null) return;

            request.Method = Method;
            request.TransformMode = TransformMode;
            request.VisibilityFiltering = VisibilityFiltering;
            request.AnchorDistance = AnchorDistance;
            request.AnchorAutoMultiplier = AnchorAutoMultiplier;
            request.WeldVertices = WeldVertices;
            request.WeldDistance = WeldDistance;
            request.OutfitAsOneMesh = OutfitAsOneMesh;
            request.NNeighbors = NNeighbors;
            request.TCoef = TCoef;

            request.WeightAwareMatching = WeightAwareMatching;
            request.WeightMatchThreshold = WeightMatchThreshold;
            request.WeightMatchForeignPenalty = WeightMatchForeignPenalty;
            request.WeightMatchPenalizedBones = WeightMatchPenalizedBones;

            request.DisplacementScale = DisplacementScale;
            request.SmoothIterations = SmoothIterations;
            request.SmoothStrength = SmoothStrength;
            request.DistanceSmoothEnabled = DistanceSmoothEnabled;
            request.DistanceSmoothRadius = DistanceSmoothRadius;
            request.DistanceSmoothFalloff = DistanceSmoothFalloff;
            request.DistanceSmoothIterations = DistanceSmoothIterations;
            request.DistanceSmoothStart = DistanceSmoothStart;
            request.LegsSpread = LegsSpread;
            request.LegSpreadDegrees = LegSpreadDegrees;
            request.DistanceAttenuationRadius = DistanceAttenuationRadius;
            request.DistanceAttenuationFalloff = DistanceAttenuationFalloff;
            request.CenterSmoothAxis = CenterSmoothAxis;
            request.CenterSmoothFalloff = CenterSmoothFalloff;
            request.SourceClampFactor = SourceClampFactor;

            request.RecalculateNormals = RecalculateNormals;
            request.CorrectPenetration = CorrectPenetration;
            request.PenetrationClearance = PenetrationClearance;
            request.PenetrationMode = PenetrationMode;

            request.StripEmptyShapes = StripEmptyShapes;
            request.EmptyThreshold = EmptyThreshold;
            request.SetOverrideMode(OverrideExisting);
        }

        /// <summary>
        /// The settings one transfer group runs with (2.0.99): its own, and the component's Skip empty shapes. A component
        /// saved before 2.0.99 that is not upgraded yet is read as it ran then (the shared value of each block the group did
        /// not override), on a copy: <see cref="ShapeTransferUpgrade"/> writes the same values into the group.
        /// </summary>
        public static ShapeTransferSettings FromComponentGroup(
            ShapeTransferComponent component, TransferGroup group)
        {
            TransferGroup own = group;
            if (component.dataVersion < 2)
            {
                own = new TransferGroup
                {
                    overrideMethod = group.overrideMethod, overrideWeightMatching = group.overrideWeightMatching,
                    overrideSmoothing = group.overrideSmoothing, overridePenetration = group.overridePenetration,
                    overrideNormals = group.overrideNormals,
                };
                GroupSettings.Copy(group, own);
                GroupSettings.TakeEffective(component, own);
            }
            return FromGroup(component, group, own);
        }

        static ShapeTransferSettings FromGroup(ShapeTransferComponent component, TransferGroup group, TransferGroup own)
        {
            var s = new ShapeTransferSettings
            {
                Method = own.transferMethod,
                TransformMode = own.vertexTransformMode,
                VisibilityFiltering = own.visibilityFiltering,
                AnchorDistance = own.anchorDistance,
                AnchorAutoMultiplier = own.anchorAutoMultiplier,
                WeldVertices = own.weldVertices,
                WeldDistance = own.weldDistance,
                OutfitAsOneMesh = own.outfitAsOneMesh,
                NNeighbors = own.nNeighbors,
                TCoef = own.tCoef,

                WeightAwareMatching = own.weightAwareMatching,
                WeightMatchThreshold = own.weightMatchThreshold,
                WeightMatchForeignPenalty = own.weightMatchForeignPenalty,
                WeightMatchPenalizedBones = own.weightMatchPenalizedBones,

                DisplacementScale = group.globalMultiplier,

                SmoothIterations = own.smoothIterations,
                SmoothStrength = own.smoothStrength,
                DistanceSmoothEnabled = own.distanceSmoothEnabled,
                DistanceSmoothRadius = own.distanceSmoothRadius,
                DistanceSmoothFalloff = own.distanceSmoothFalloff,
                DistanceSmoothIterations = own.distanceSmoothIterations,
                DistanceSmoothStart = own.distanceSmoothStart,
                LegsSpread = own.legsSpread,
                LegSpreadDegrees = own.legSpreadDegrees,
                DistanceAttenuationRadius = own.distanceAttenuationRadius,
                DistanceAttenuationFalloff = own.distanceAttenuationFalloff,
                CenterSmoothAxis = own.centerSmoothAxis,
                CenterSmoothFalloff = own.centerSmoothFalloff,
                SourceClampFactor = own.sourceClampFactor,

                RecalculateNormals = own.recalculateNormals,
                CorrectPenetration = own.correctPenetration,
                PenetrationClearance = own.penetrationClearance,
                PenetrationMode = own.penetrationMode,

                // The avatar's: the component's.
                StripEmptyShapes = component.stripEmptyShapes,
                EmptyThreshold = component.emptyThreshold,

                OverrideExisting = group.overrideExistingBlendshapes,
            };
            return s;
        }
    }
}
