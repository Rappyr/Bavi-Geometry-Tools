using System;
using System.Globalization;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// THE WEIGHT TRANSFER WINDOW'S SOLVER SETTINGS AND ITS PRESETS (2.0.90). Every field has the
    /// name of the <see cref="WeightTransferRequest"/> field it fills, and <see cref="CopyTo"/> copies
    /// them all, so a preset is the whole set of values: choosing Default puts the method and the
    /// anchor back too (until 2.0.90 Reset left them as they were). The preset the window shows is
    /// the one whose values all match (<see cref="Matching"/>), so changing any setting, the
    /// unmatched bones' mode included, shows Custom.
    ///
    /// The presets (2.1.0, twentieth round; the owner: "Default", "Smoother", "Skin-tight" (no "/Stockings": "it separates it as a
    /// category"), and "the smoothest"; measured on page 06,
    /// "Presets"):
    ///
    /// | Preset | Values |
    /// |---|---|
    /// | Default | The request's own defaults: Surface Projection, Baked Pose, auto anchor ×2 (at least 5 mm), the tear check at 5×, spatial smoothing 2 × 0.5, Center smoothing on (5 cm band, and its second pass on the breast bones at full strength 2 cm off the body) |
    /// | Smoother | Default, with the tear check at 3×, the normal check on (60°), Smooth filled-in vertices on and Weight smoothing 3 × 0.7: fewer spikes, the clothing a little less close to the body |
    /// | Smoothest | Smoother, with 5 passes of Weight smoothing at full strength from 1 cm off the body, and Smooth unmatched bones on |
    /// | Skin-Tight | Default, with Proximity blend on (full within 3 mm, none past 8 mm) and lighter smoothing (1 × 0.3, radius 5 mm), so clothing on the skin keeps the body's weights; tCoef 3 for Point Cloud Heat |
    ///
    /// Not here: the targets, the mask, the save folder and verbose logging. They are not part of a
    /// preset. Tests: <c>WeightTransferSettingsTests</c>.
    /// </summary>
    [Serializable]
    internal sealed class WeightTransferSettings
    {
        // SkinTight takes Tight Clothing's number (2), so a window saved with Tight Clothing as its preset keeps that slot.
        internal enum Preset { Custom, Default, SkinTight, Smoother, Smoothest }

        /// <summary>The presets in the order the menu lists them (the owner's order).</summary>
        internal static readonly Preset[] Presets = { Preset.Default, Preset.Smoother, Preset.Smoothest, Preset.SkinTight };

        public WeightTransferMethod Method = WeightTransferMethod.SurfaceProjection;
        // 2.1.0, the owner: Baked Pose is the default, as it gives the most reliable result.
        public PositionMode PositionMode = PositionMode.BakedPose;
        // 2.1.0, thirteenth round (the owner's approved Pose row): the pose the meshes are measured in, Baked Pose only.
        public TransferPose TransferPose = TransferPose.Scene;
        public float LegSpreadDegrees = 10f;

        // Heat Diffusion
        public int NNeighbors = 100;
        public double TCoef = 10.0;

        // Surface Projection
        public float AnchorDistance = 0f;              // 0: Auto
        public float AnchorAutoMultiplier = 2f;
        // Auto never below this (the owner's floor, twentieth round: clothing on the skin was filled in 3 mm from the body).
        public float AnchorAutoFloor = 0.005f;
        public bool VisibilityFiltering = true;
        // The match checks beside it (2.1.0, twentieth round: from Experimental into the core, page 44).
        public bool TearCheck = true;
        public float TearMaxStretch = 5f;
        public bool NormalCheck = false;
        public float NormalMaxAngle = 60f;

        public float MinWeight = 0.001f;

        public bool ProximityBlendEnabled = false;
        public ProximityBlendMode ProximityBlendMode = ProximityBlendMode.NearestFaceInterpolated;
        public float ProximityCloseThreshold = 0.005f;
        public float ProximityFarThreshold = 0.05f;

        public bool CrossSideSuppressionEnabled = true;
        public float CrossSideCenterWidth = 0.005f;
        public float CrossSideBoneCenterThreshold = 0.01f;
        public float CrossSideSampleRadius = 0.15f;

        public bool SmoothingEnabled = true;
        public SmoothingMode SmoothingMode = SmoothingMode.Spatial;
        public int SmoothingIterations = 2;
        public float SmoothingStrength = 0.5f;
        public float SpatialSmoothRadius = 0.01f;
        public float SmoothingDistanceLimit = 0.05f;
        public bool SmoothFilledIn = false;

        // Center smoothing (2.1.0, twentieth round; "Mirror smoothing" until then; the code keeps the name Mirror for its
        // first pass): on, within 5 cm of the center (MirrorReach is its band; 0 is the whole mesh).
        public bool MirrorSmoothingEnabled = true;
        public float MirrorSmoothingStrength = 0.5f;
        public float MirrorTolerance = 0.001f;
        public float MirrorReach = 0.05f;

        // Center smoothing ▸ Second pass in a region (2.1.0, fifteenth round as "Smooth across the center"; code: CentrePass).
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
        // The second pass's Full strength at (twenty-first round, the owner's falloff).
        public float CentrePassDistanceLimit = 0.02f;

        public PreservedBoneMode PreservedBoneMode = PreservedBoneMode.PreserveUnmatched;
        public bool SmoothPreservedBones = false;
        public bool SmoothAcrossMask = false;

        /// <summary>A new set holding every value of <paramref name="preset"/> (Custom gives Default's).</summary>
        internal static WeightTransferSettings ForPreset(Preset preset)
        {
            var settings = new WeightTransferSettings();
            switch (preset)
            {
                case Preset.Smoother:
                    // Page 44's Smoother (the tear check at 3×, the normal check, the filled-in vertices smoothed), with Weight
                    // smoothing turned up (the owner: "turning up the smoothing strength and maybe even iterations"): 3 × 0.7.
                    Smoother(settings);
                    break;
                case Preset.Smoothest:
                    // The owner: "the smoothest", "smooth unmatched bones and set the smooth iterations to at least 5".
                    // And full strength from 1 cm off the body (5 cm in the others): measured, the passes alone barely reach
                    // clothing near the body, because Weight smoothing grows with the distance from it (page 06).
                    Smoother(settings);
                    settings.SmoothingIterations = 5;
                    settings.SmoothPreservedBones = true;
                    settings.SmoothingDistanceLimit = 0.01f;
                    break;
                case Preset.SkinTight:
                    // Clothing on the skin (stockings, tights, a bodysuit) should take the body's weights as they are. Proximity
                    // blend on (the owner: "this gives us a much more accurate result for skin-tight cloth like stockings"): the
                    // body's own weights at the closest point, fully within 3 mm, fading out to 8 mm (the owner's values). One
                    // light pass of smoothing. Center smoothing whole, as in Default: its second pass made skin-tight clothing clip
                    // until it fell off near the body (Full strength at 2 cm, twenty-first round); with the falloff it costs
                    // nothing there (page 06). Lower heat spread for Point Cloud Heat (Tight Clothing's, which it replaced).
                    settings.TCoef = 3.0;
                    settings.SmoothingIterations = 1;
                    settings.SmoothingStrength = 0.3f;
                    settings.SpatialSmoothRadius = 0.005f;
                    settings.ProximityBlendEnabled = true;
                    settings.ProximityCloseThreshold = 0.003f;
                    settings.ProximityFarThreshold = 0.008f;
                    break;
            }
            return settings;
        }

        /// <summary>Smoother's changes from Default (Smoothest starts from them).</summary>
        static void Smoother(WeightTransferSettings settings)
        {
            settings.TearMaxStretch = 3f;
            settings.NormalCheck = true;
            settings.SmoothFilledIn = true;
            settings.SmoothingIterations = 3;
            settings.SmoothingStrength = 0.7f;
        }

        /// <summary>Puts every value of <paramref name="preset"/> back, the method and the anchor included.</summary>
        internal void ApplyPreset(Preset preset) => CopyFrom(ForPreset(preset));

        /// <summary>The preset whose values all equal these, or Custom.</summary>
        internal Preset Matching()
        {
            foreach (Preset preset in Presets)
                if (SameAs(ForPreset(preset))) return preset;
            return Preset.Custom;
        }

        internal static string PresetName(Preset preset) => preset switch
        {
            Preset.Default => "Default",
            Preset.Smoother => "Smoother",
            Preset.Smoothest => "Smoothest",
            Preset.SkinTight => "Skin-Tight",
            _ => "Custom"
        };

        // ── Windows saved on older presets ──

        /// <summary>
        /// The settings round a window's values were saved in: 20, the twentieth round's first presets (Skin-tight/Stockings,
        /// a lighter Smoother); 21, these. Before 20 the defaults were older (<see cref="Upgrade"/>).
        /// </summary>
        internal const int Round = 21;

        /// <summary>
        /// A window's settings saved on an older preset, as they load now (a field added since reads as this version's
        /// default; the renamed Experimental switches too), move to the preset that replaced it; other values are the user's
        /// own and stay. True when they moved.
        /// </summary>
        internal static bool Upgrade(WeightTransferSettings settings, ref Preset basePreset)
        {
            if (settings == null) return false;
            foreach (var (old, now) in OlderPresets())
            {
                if (!settings.SameAs(old)) continue;
                settings.ApplyPreset(now);
                basePreset = now;
                return true;
            }
            return false;
        }

        /// <summary>Each older preset as it loads into this version, and the preset that replaced it.</summary>
        internal static (WeightTransferSettings Old, Preset Now)[] OlderPresets() => new[]
        {
            (Before20(Preset.Default), Preset.Default),
            (Before20(Preset.SkinTight), Preset.SkinTight),        // Tight Clothing
            (Round20(Preset.Smoother), Preset.Smoother),
            (Round20(Preset.SkinTight), Preset.SkinTight),         // Skin-tight/Stockings
        };

        /// <summary>The nineteenth round's Default (or Tight Clothing, for <see cref="Preset.SkinTight"/>) as it loads into this version.</summary>
        internal static WeightTransferSettings Before20(Preset preset)
        {
            var old = new WeightTransferSettings
            {
                // What the nineteenth round's Default held where the twentieth changed it.
                MirrorSmoothingEnabled = false,
                MirrorReach = 0f,
                CentrePassEnabled = false,
            };
            if (preset == Preset.SkinTight)
            {
                // Tight Clothing.
                old.TCoef = 3.0;
                old.SmoothingIterations = 1;
                old.SmoothingStrength = 0.3f;
                old.SpatialSmoothRadius = 0.005f;
                old.SmoothingDistanceLimit = 0.02f;
            }
            return old;
        }

        /// <summary>The twentieth round's first Smoother or Skin-tight/Stockings, as it loads into this version.</summary>
        internal static WeightTransferSettings Round20(Preset preset)
        {
            var old = new WeightTransferSettings();
            if (preset == Preset.Smoother)
            {
                old.TearMaxStretch = 3f;
                old.NormalCheck = true;
                old.SmoothFilledIn = true;
            }
            else
            {
                old.TCoef = 3.0;
                old.SmoothingIterations = 1;
                old.SmoothingStrength = 0.3f;
                old.SpatialSmoothRadius = 0.005f;
                old.CentrePassEnabled = false;
            }
            return old;
        }

        internal WeightTransferSettings Clone() => (WeightTransferSettings)MemberwiseClone();

        /// <summary>Writes every setting into the request field of the same name.</summary>
        internal void CopyTo(WeightTransferRequest request)
        {
            request.Method = Method;
            request.PositionMode = PositionMode;
            request.TransferPose = TransferPose;
            request.LegSpreadDegrees = LegSpreadDegrees;
            request.NNeighbors = NNeighbors;
            request.TCoef = TCoef;
            request.AnchorDistance = AnchorDistance;
            request.AnchorAutoMultiplier = AnchorAutoMultiplier;
            request.AnchorAutoFloor = AnchorAutoFloor;
            request.VisibilityFiltering = VisibilityFiltering;
            request.TearCheck = TearCheck;
            request.TearMaxStretch = TearMaxStretch;
            request.NormalCheck = NormalCheck;
            request.NormalMaxAngle = NormalMaxAngle;
            request.MinWeight = MinWeight;
            request.ProximityBlendEnabled = ProximityBlendEnabled;
            request.ProximityBlendMode = ProximityBlendMode;
            request.ProximityCloseThreshold = ProximityCloseThreshold;
            request.ProximityFarThreshold = ProximityFarThreshold;
            request.CrossSideSuppressionEnabled = CrossSideSuppressionEnabled;
            request.CrossSideCenterWidth = CrossSideCenterWidth;
            request.CrossSideBoneCenterThreshold = CrossSideBoneCenterThreshold;
            request.CrossSideSampleRadius = CrossSideSampleRadius;
            request.SmoothingEnabled = SmoothingEnabled;
            request.SmoothingMode = SmoothingMode;
            request.SmoothingIterations = SmoothingIterations;
            request.SmoothingStrength = SmoothingStrength;
            request.SpatialSmoothRadius = SpatialSmoothRadius;
            request.SmoothingDistanceLimit = SmoothingDistanceLimit;
            request.SmoothFilledIn = SmoothFilledIn;
            request.MirrorSmoothingEnabled = MirrorSmoothingEnabled;
            request.MirrorSmoothingStrength = MirrorSmoothingStrength;
            request.MirrorTolerance = MirrorTolerance;
            request.MirrorReach = MirrorReach;
            request.CentrePassEnabled = CentrePassEnabled;
            request.CentrePassRegion = CentrePassRegion;
            request.CentrePassBones = CentrePassBones;
            request.CentrePassGroup = CentrePassGroup;
            request.CentrePassReach = CentrePassReach;
            request.CentrePassRadius = CentrePassRadius;
            request.CentrePassStrength = CentrePassStrength;
            request.CentrePassPasses = CentrePassPasses;
            request.CentrePassWiden = CentrePassWiden;
            request.CentrePassDistanceLimit = CentrePassDistanceLimit;
            request.PreservedBoneMode = PreservedBoneMode;
            request.SmoothPreservedBones = SmoothPreservedBones;
            request.SmoothAcrossMask = SmoothAcrossMask;
        }

        internal void CopyFrom(WeightTransferSettings other)
        {
            Method = other.Method;
            PositionMode = other.PositionMode;
            TransferPose = other.TransferPose;
            LegSpreadDegrees = other.LegSpreadDegrees;
            NNeighbors = other.NNeighbors;
            TCoef = other.TCoef;
            AnchorDistance = other.AnchorDistance;
            AnchorAutoMultiplier = other.AnchorAutoMultiplier;
            AnchorAutoFloor = other.AnchorAutoFloor;
            VisibilityFiltering = other.VisibilityFiltering;
            TearCheck = other.TearCheck;
            TearMaxStretch = other.TearMaxStretch;
            NormalCheck = other.NormalCheck;
            NormalMaxAngle = other.NormalMaxAngle;
            MinWeight = other.MinWeight;
            ProximityBlendEnabled = other.ProximityBlendEnabled;
            ProximityBlendMode = other.ProximityBlendMode;
            ProximityCloseThreshold = other.ProximityCloseThreshold;
            ProximityFarThreshold = other.ProximityFarThreshold;
            CrossSideSuppressionEnabled = other.CrossSideSuppressionEnabled;
            CrossSideCenterWidth = other.CrossSideCenterWidth;
            CrossSideBoneCenterThreshold = other.CrossSideBoneCenterThreshold;
            CrossSideSampleRadius = other.CrossSideSampleRadius;
            SmoothingEnabled = other.SmoothingEnabled;
            SmoothingMode = other.SmoothingMode;
            SmoothingIterations = other.SmoothingIterations;
            SmoothingStrength = other.SmoothingStrength;
            SpatialSmoothRadius = other.SpatialSmoothRadius;
            SmoothingDistanceLimit = other.SmoothingDistanceLimit;
            SmoothFilledIn = other.SmoothFilledIn;
            MirrorSmoothingEnabled = other.MirrorSmoothingEnabled;
            MirrorSmoothingStrength = other.MirrorSmoothingStrength;
            MirrorTolerance = other.MirrorTolerance;
            MirrorReach = other.MirrorReach;
            CentrePassEnabled = other.CentrePassEnabled;
            CentrePassRegion = other.CentrePassRegion;
            CentrePassBones = other.CentrePassBones;
            CentrePassGroup = other.CentrePassGroup;
            CentrePassReach = other.CentrePassReach;
            CentrePassRadius = other.CentrePassRadius;
            CentrePassStrength = other.CentrePassStrength;
            CentrePassPasses = other.CentrePassPasses;
            CentrePassWiden = other.CentrePassWiden;
            CentrePassDistanceLimit = other.CentrePassDistanceLimit;
            PreservedBoneMode = other.PreservedBoneMode;
            SmoothPreservedBones = other.SmoothPreservedBones;
            SmoothAcrossMask = other.SmoothAcrossMask;
        }

        /// <summary>True when every value equals <paramref name="other"/>'s. Written out, so a repaint allocates nothing.</summary>
        internal bool SameAs(WeightTransferSettings other) =>
            other != null
            && Method == other.Method
            && PositionMode == other.PositionMode
            && TransferPose == other.TransferPose
            && Mathf.Approximately(LegSpreadDegrees, other.LegSpreadDegrees)
            && NNeighbors == other.NNeighbors
            && TCoef == other.TCoef
            && AnchorDistance == other.AnchorDistance
            && AnchorAutoMultiplier == other.AnchorAutoMultiplier
            && AnchorAutoFloor == other.AnchorAutoFloor
            && VisibilityFiltering == other.VisibilityFiltering
            && TearCheck == other.TearCheck
            && TearMaxStretch == other.TearMaxStretch
            && NormalCheck == other.NormalCheck
            && NormalMaxAngle == other.NormalMaxAngle
            && MinWeight == other.MinWeight
            && ProximityBlendEnabled == other.ProximityBlendEnabled
            && ProximityBlendMode == other.ProximityBlendMode
            && ProximityCloseThreshold == other.ProximityCloseThreshold
            && ProximityFarThreshold == other.ProximityFarThreshold
            && CrossSideSuppressionEnabled == other.CrossSideSuppressionEnabled
            && CrossSideCenterWidth == other.CrossSideCenterWidth
            && CrossSideBoneCenterThreshold == other.CrossSideBoneCenterThreshold
            && CrossSideSampleRadius == other.CrossSideSampleRadius
            && SmoothingEnabled == other.SmoothingEnabled
            && SmoothingMode == other.SmoothingMode
            && SmoothingIterations == other.SmoothingIterations
            && SmoothingStrength == other.SmoothingStrength
            && SpatialSmoothRadius == other.SpatialSmoothRadius
            && SmoothingDistanceLimit == other.SmoothingDistanceLimit
            && SmoothFilledIn == other.SmoothFilledIn
            && MirrorSmoothingEnabled == other.MirrorSmoothingEnabled
            && MirrorSmoothingStrength == other.MirrorSmoothingStrength
            && MirrorTolerance == other.MirrorTolerance
            && MirrorReach == other.MirrorReach
            && CentrePassEnabled == other.CentrePassEnabled
            && CentrePassRegion == other.CentrePassRegion
            && CentrePassBones == other.CentrePassBones
            && CentrePassGroup == other.CentrePassGroup
            && CentrePassReach == other.CentrePassReach
            && CentrePassRadius == other.CentrePassRadius
            && CentrePassStrength == other.CentrePassStrength
            && CentrePassPasses == other.CentrePassPasses
            && CentrePassWiden == other.CentrePassWiden
            && CentrePassDistanceLimit == other.CentrePassDistanceLimit
            && PreservedBoneMode == other.PreservedBoneMode
            && SmoothPreservedBones == other.SmoothPreservedBones
            && SmoothAcrossMask == other.SmoothAcrossMask;

        // 2.0.95: no one-line summaries any more. The folded boxes show their name and switch only (the owner:
        // "excessive header information"), so SmoothingSummary, MirrorSummary and the rest were removed.
    }
}
