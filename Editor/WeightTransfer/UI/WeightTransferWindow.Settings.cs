using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.Native;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// The settings: the preset row and the Matching, Smoothing and Output cards (2.0.95: the same cards, in the same
    /// order, as Advanced Shape Transfer, drawn with the shared <see cref="SettingRows"/>; until then one Settings card
    /// with private copies of the rows, which had drifted in names, ranges and units).
    ///
    ///     ── Settings ─────────────────────────────── [Preset: Default ▾]   (2.0.97: the preset on the heading)
    ///     Matching
    ///       Unmatched bones   [Keep their weights               ▾]   (2.0.97: from Output)
    ///       Lock              [Fingers                 ▾] 31 bones   (2.1.0, glove-finger build: WeightTransferWindow.Lock.cs)
    ///       Method            [Surface Projection | Point Cloud Heat]
    ///       ┌ ▾ Surface Projection ─────────────────────────────────┐
    ///       │ Anchor distance   [Auto|Fixed] × ───o─── [2  ]          │
    ///       │ Visibility filtering (On)                              │
    ///       │ Tear check        (On)  ───o─────── [5  ] ×            │   (2.1.0, twentieth round: from Experimental)
    ///       │ Normal check      (Off) ─────o───── [60 ] °            │
    ///       ┌ ▸ Positions ───────────────────────────────────────────┐
    ///     Smoothing                                                      (the passes in the order they run)
    ///       Min weight        ───o───────── [0.001]                  (2.0.97: from Output)
    ///       ┌ ▸ Proximity blend                               (Off) ┐
    ///       ┌ ▸ Weight smoothing                               (On) ┐   (+ Smooth filled-in vertices)
    ///       ┌ ▸ Cross-side suppression                         (On) ┐
    ///       ┌ ▾ Center smoothing                               (On) ┐   (Mirror smoothing until the twentieth round)
    ///       │ Band from center · Strength · Mirror vertex within            │
    ///       │ ┌ ▸ Second pass in a region                    (On) ┐ │
    ///       │ │ Region · Bone names · Widen region by · Band from   │ │
    ///       │ │ center · Spatial radius · Passes · Strength         │ │
    ///     ── Result ──
    ///     Output
    ///       Save folder / Verbose logging        (the mask is in the Meshes card since 2.0.97)
    /// </summary>
    public partial class WeightTransferWindow
    {
        static readonly GUIContent PresetLabel = new GUIContent("Preset",
            "Sets Matching, Smoothing, and Unmatched bones (not the " +
            "mask, save folder, or logging). Custom: no preset " +
            "matches.\n\nDefault: most clothing. Smoother: loose items " +
            "with spiky weights. Smoothest: stronger smoothing, the " +
            "unmatched bones' borders too. Skin-Tight: clothing on " +
            "the skin, with Close-range copy and light smoothing.");
        static readonly GUIContent MatchingTitle = new GUIContent("Matching", "How each target vertex finds the source weights it takes");
        static readonly GUIContent SmoothingTitle = new GUIContent("Smoothing", "The passes that run on the weights after the solve, in this order");
        static readonly GUIContent OutputTitle = new GUIContent("Output", "Where the meshes are saved, and the run's Console detail");
        static readonly GUIContent PositionsTitle = new GUIContent("Positions", "Where vertex positions are measured");

        // One name per concept: Advanced Shape Transfer uses the same words (Docs/37, rule 14).
        static readonly GUIContent MethodLabel = new GUIContent("Method",
            "Surface Projection (preferred): projects target vertices onto the source surface, interpolates " +
            "weights, and smoothly fills distant or hidden vertices (biharmonic).\nPoint Cloud Heat (second " +
            "choice): merges both meshes into a point cloud and diffuses weights via the heat equation.");
        static readonly GUIContent[] MethodItems =
        {
            new GUIContent("Surface Projection", "Preferred. Projects each target vertex onto the source surface and interpolates the weights there; " +
                                                 "vertices far from it or hidden from it are filled smoothly (biharmonic). Needs GeometrySolvers.dll."),
            new GUIContent("Point Cloud Heat", "Second choice, still supported. Merges source and target into one point cloud and diffuses each bone's " +
                                               "weights over it with the heat equation."),
        };
        static readonly GUIContent AnchorLabel = new GUIContent("Anchor distance",
            "Max distance from the source surface for projected weights; farther vertices are filled " +
            "smoothly.\n\nAuto: 75th percentile of target-to-source distances times this multiplier " +
            "per target, never below Auto at least.\n\nFixed: a single distance in centimeters.");
        static readonly GUIContent AnchorFloorLabel = new GUIContent("Auto at least",
            "Minimum anchor distance used by Auto. Prevents tight clothing (stockings, " +
            "tights) from getting a tiny threshold that fills in vertices instead " +
            "of copying body weights. Set to 0 for no minimum; unused in Fixed mode.");
        static readonly GUIContent VisibilityContent = new GUIContent("Occlusion check",
            "Cast a ray from target to source to find hidden vertices. They are left free and get smoothly filled weights.");
        static readonly GUIContent NeighboursLabel = new GUIContent("Neighbors (K)",
            "Number of nearest points each vertex samples from. Lower: sharper. Higher: smoother, slower.");
        static readonly GUIContent DiffusionLabel = new GUIContent("Diffusion time",
            "How far the heat spreads. Higher: the weights spread further from the source vertices. Lower: they stay closer to their nearest source match.");
        static readonly GUIContent UnmatchedLabel = new GUIContent("Unmatched bones",
            "Target bones with no source bone (unmatched), such as the skirt, hair and tail bones PhysBones move. " +
            "The Bones card lists them.");
        static readonly GUIContent[] UnmatchedOptions =
        {
            // In PreservedBoneMode order.
            new GUIContent("Keep Their Weights", "Their weights stay as they are. Every vertex is still solved for the matched bones."),
            new GUIContent("Keep Vertices They Hold Over 99%",
                "Same as Keep Their Weights, except vertices with over 99% unmatched bone weight keep all their weights unchanged."),
            new GUIContent("Solve Them Too", "Solved like all other bones; no source bone transfers weights to an unmatched bone."),
        };

        // The passes after the solve: their boxes' captions and their settings.
        static readonly GUIContent SmoothingCaption = new GUIContent("Weight smoothing", "Smooth the bone weights to reduce spiky or erratic results.");
        // Center smoothing (2.1.0, twentieth round; the owner: Mirror smoothing was "confusing in name and technically both are
        // 'Center Smoothing'"): its first pass and, in a box inside, its second pass in a region.
        static readonly GUIContent CenterCaption = new GUIContent("Center smoothing",
            "Smooths weights across the center line (x = 0) so both " +
            "sides meet evenly. First, center vertices blend with " +
            "their mirrored counterparts, fading toward Band from " +
            "center. A second pass below widens smoothing in one " +
            "region, with Keep weights on their side between passes.");
        static readonly GUIContent CrossSideCaption = new GUIContent("Keep weights on their side",
            "Remove bone weights that bleed across the X = 0 center plane. A vertex's side comes from the mesh around it; " +
            "where that surface spans both sides (a crotch), nothing is removed.");
        static readonly GUIContent ProximityCaption = new GUIContent("Close-range copy",
            "Blend between a direct copy from the nearest source and the solved weights by distance: close vertices take the copy. " +
            "Helps skin-tight clothing.");

        static readonly GUIContent ModeLabel = new GUIContent("Mode",
            "Topology: smooth along mesh edges only (fast, one connected mesh).\nSpatial: smooth by 3D distance, across separate and layered parts.");
        static readonly GUIContent[] ModeOptions =
        {
            new GUIContent("Topology", "Along mesh edges only: fast, one connected mesh."),
            new GUIContent("Spatial", "By 3D distance: across separate and layered parts."),
        };
        static readonly GUIContent PassesLabel = new GUIContent("Passes", "Smoothing passes. Higher: smoother.");
        static readonly GUIContent StrengthLabel = new GUIContent("Strength", "Blend per pass: 1 = the full neighbor average, 0 = no change.");
        static readonly GUIContent RadiusLabel = new GUIContent("Spatial radius",
            "Search radius for spatial neighbors, on any part of the mesh. 0.5 to 2 cm is typical for layered clothing. Spatial mode only.");
        static readonly GUIContent FullStrengthLabel = new GUIContent("Full strength at",
            "Smoothing grows from none at the source surface to full at this distance, so vertices close to the source keep " +
            "their accurate weights. 0: the same everywhere.");
        static readonly GUIContent SmoothUnmatchedContent = new GUIContent("Smooth unmatched bones",
            "One more smoothing pass after the transfer that includes the unmatched bones' weights, for softer borders between kept " +
            "and transferred weights. Keep weights on their side runs again after it. Off while Unmatched bones is Solve Them Too.");
        static readonly GUIContent SmoothAcrossMaskContent = new GUIContent("Smooth across the mask",
            "Blends smoothing across the mask border by sampling unmasked " +
            "vertices' existing weights without modifying them. " +
            "When off, the mask border remains sharp. Requires a mask.");
        static readonly GUIContent CenterBandLabel = new GUIContent("Band from center",
            "How far from the center line (x = 0) the first pass reaches: full strength on the line, none at this distance. A vertex " +
            "farther out keeps its weights.");
        static readonly GUIContent CenterStrengthLabel = new GUIContent("Strength",
            "How far each vertex blends toward the average of its own and its mirrored vertex's weights: 0 = no change, 1 = full average.");
        static readonly GUIContent CenterPairLabel = new GUIContent("Mirror vertex within",
            "Max distance to match a vertex with its mirrored counterpart " +
            "(Y and Z checked, X mirrored). Unpaired vertices on asymmetric " +
            "outfits keep their weights. 1 mm works for most meshes.");

        // The match checks, beside Visibility filtering (2.1.0, twentieth round: from Settings ▸ Smoothing ▸ Experimental, page 44).
        static readonly GUIContent TearCheckContent = new GUIContent("Tear check",
            "When neighboring vertices match distant body points (such as " +
            "across legs), they and their neighbors are smoothly filled from " +
            "surrounding anchors instead. Max stretch sets the allowed distance " +
            "ratio. On by default for smoother bridges without losing fit.");
        const string TearAmountTip = "Max stretch: how many times farther apart two neighbors' body points may be than the two vertices. Lower: more is filled in, smoother.";
        static readonly GUIContent NormalCheckContent = new GUIContent("Normal check",
            "Vertices whose surface normal differs from the matched body " +
            "point by more than Max angle (ignoring front/back flip for " +
            "linings) are filled from surrounding anchors. Useful for sleeve " +
            "undersides or skirts. Off by default; enabled by Smoother.");
        const string NormalAmountTip = "Max angle: how far apart the clothing's and the body's surfaces may face and still match. Lower: more is filled in.";
        static readonly GUIContent SmoothFilledContent = new GUIContent("Smooth filled-in vertices",
            "Smooths filled-in vertices (beyond anchor distance, hidden, or rejected by checks) " +
            "and a surrounding band within anchor distance (10 passes at 0.2). Most effective " +
            "when checks reject bad matches. Surface Projection only; enabled by Smoother.");

        static readonly GUIContent CentrePassContent = new GUIContent("Second pass in a region",
            "Applies a wider cross-center smooth to one region (such as " +
            "between the breasts) after Keep weights on their side, averaging " +
            "neighbors within Spatial radius and fading at Band from center. " +
            "Meshes lacking that region (shoes, hats) are left unchanged.");
        static readonly GUIContent CentreRegionLabel = new GUIContent("Region", "Which vertices the second pass smooths");
        static readonly GUIContent[] CentreRegionItems =
        {
            new GUIContent("Bones", "Selects vertices weighted to bones matching the keywords below, expanded by Widen " +
                "region by (so vertices between the breasts are included even if weighted to the chest)."),
            new GUIContent("Mask Group", "A mask group painted in the Mesh Editor, weighted by its painted intensity."),
        };
        static readonly GUIContent CentreBonesLabel = new GUIContent("Bone names",
            "Comma-separated keywords matched against bone names (case-insensitive). The " +
            "default matches breast bones on most avatars (Breast_L, Bust.L, Oppai1_L, Mune_L).");
        static readonly GUIContent CentreGroupLabel = new GUIContent("Mask group", "The mask group it smooths in (painted in the Mesh Editor)");
        static readonly GUIContent CentreWidenLabel = new GUIContent("Widen region by",
            "How far the region expands around matching weighted bones, fading to zero at this distance so vertices between the breasts are included.");
        const string AutoScaleTip = "Auto's anchor distance: the 75th-percentile distance from the target to the source, times this number";
        // "Band from center" until 2.1.0's N-1, like the first pass's row: two rows of one name read as one setting.
        static readonly GUIContent CentreReachLabel = new GUIContent("Second-pass band",
            "How far from the center line (x = 0) the second pass reaches: full strength " +
            "on the line, fading to zero at this distance (independent of the first pass).");
        static readonly GUIContent CentreRadiusLabel = new GUIContent("Spatial radius",
            "The neighbors a vertex is averaged with: every vertex within this distance, on both sides of the center. Larger than " +
            "Weight smoothing's radius, to blend the left and right weights over a wider band.");
        static readonly GUIContent CentreFullStrengthLabel = new GUIContent("Full strength at",
            "Ramps the second pass from zero at the source surface to full strength " +
            "at this distance, keeping skin-tight areas faithful to body " +
            "weights while smoothing bridged areas. Set to 0 for uniform smoothing.");
        static readonly GUIContent CentrePassesLabel = new GUIContent("Passes", "Number of iterations for the second pass, each building on the previous pass.");
        static readonly GUIContent CentreStrengthLabel = new GUIContent("Strength", "Blend per pass on the center line: 0 = no change, 1 = the full neighbor average.");
        static readonly GUIContent SampleRadiusLabel = new GUIContent("Sample radius",
            "Distance walked along connected edges to decide which side a vertex is on. Larger = more of the garment counts. " +
            "10 to 20 cm works for most clothing.");
        static readonly GUIContent CentreWidthLabel = new GUIContent("Center width",
            "Half-width of the center zone: a vertex whose neighborhood lies this close to X = 0 is not suppressed.");
        static readonly GUIContent BoneCentreLabel = new GUIContent("Bone center width",
            "A bone whose X is within this of the center is a center bone and is never suppressed.");
        static readonly GUIContent BlendModeLabel = new GUIContent("Blend from",
            "Nearest Face: projects onto the nearest source triangle and interpolates its weights (smooth, recommended).\n" +
            "Nearest Vertex: copies the single nearest source vertex (older behavior).");
        static readonly GUIContent[] BlendModeOptions =
        {
            new GUIContent("Nearest Vertex", "Copies the single nearest source vertex (older behavior)."),
            new GUIContent("Nearest Face", "Projects onto the nearest source triangle and interpolates its weights (smooth, recommended)."),
        };
        static readonly GUIContent CloseLabel = new GUIContent("Full blend within", "Below this distance the copy from the source is used fully.");
        static readonly GUIContent FarLabel = new GUIContent("No blend past", "Above this distance the solved weights are used fully; in between, a blend.");
        static readonly GUIContent MinWeightLabel = new GUIContent("Drop weights below", "A bone weight below this is set to 0.");
        // 2.1.0, eighteenth round (the owner): what it is for, said plainly; both armatures move.
        static readonly GUIContent PoseLabel = new GUIContent("Matching pose",
            "Pose used for matching in Baked Pose mode, on hidden copies of both " +
            "armatures (the scene does not move). Scene: the current pose. Bind " +
            "Pose: where the body was bound (usually a T-pose). Legs Spread: parts " +
            "the legs so touching thighs or shoe soles do not match the other leg.");
        static readonly GUIContent[] PoseOptions =
        {
            new GUIContent("Scene", "As the scene shows the avatar and the outfit"),
            new GUIContent("Bind Pose", "The body and the outfit's own armature where the body was bound (usually a T-pose)"),
            new GUIContent("Legs Spread", "The default pose with both armatures' upper legs turned outward, so the legs part before matching"),
        };
        static readonly GUIContent SpreadLabel = new GUIContent("Spread angle", "How far each upper leg (the body's and the outfit's own) turns outward from the default pose");
        static readonly GUIContent TransformLabel = new GUIContent("Transform mode",
            "Where vertex positions are measured.\n\nRest Pose: the meshes' bind-pose positions; the pose in the scene does not matter.\n\n" +
            "Baked Pose (the default): the positions as posed in the scene now (BakeMesh); depends on the pose. It gives the most reliable result.");
        static readonly GUIContent[] TransformOptions =
        {
            new GUIContent("Rest Pose", "The meshes' bind-pose positions; the pose in the scene does not matter."),
            new GUIContent("Baked Pose", "The default: the positions as posed in the scene now (BakeMesh); depends on the pose. The most reliable result."),
        };
        static readonly GUIContent SaveFolderLabel = new GUIContent("Save folder",
            "Where the new mesh versions are written. Each run writes the next version and never overwrites a file.");
        static readonly GUIContent VerboseContent = new GUIContent("Verbose logging",
            "Print the run's detail lines to the Console: bones mapped and locked, the mask on each target, the solver's steps. " +
            "Every run writes its run log under Logs/Bavi-Geometry either way.");

        static readonly GUIContent ProjectionCaption = new GUIContent("Surface Projection",
            "Surface Projection's own settings: how near a target vertex must be to the source to take its projected weights, " +
            "and whether hidden projections are dropped.");
        static readonly GUIContent HeatCaption = new GUIContent("Point Cloud Heat", "Point Cloud Heat's own settings.");
        static readonly GUIContent[] AnchorModes =
        {
            new GUIContent("Auto", "Worked out per target: the 75th percentile of the target-to-source vertex distances times the multiplier beside it."),
            new GUIContent("Fixed", "One distance in centimeters, beside it."),
        };

        static readonly GUIContent SettingsHeading = new GUIContent("Settings", "How the weights are solved and smoothed. The preset at the right sets them all.");
        static readonly GUIContent ResultHeading = new GUIContent("Result", "What is written, where, and what the last run wrote");

        readonly Fold MatchingFold = new Fold("Matching", true);
        readonly Fold SmoothingCardFold = new Fold("SmoothingCard", true);
        readonly Fold OutputFold = new Fold("Output", true);

        // ── The preset: on the Settings heading, as it sets the settings under it (2.0.97; a row above the cards before) ──

        void DrawPresetPullDown(ref RowCutter row)
        {
            string text = "Preset: " + WeightTransferSettings.PresetName(_presetShown);
            Rect r = BaviGui.Middle(row.Right(Mathf.Min(row.Width * 0.6f, BaviGui.Fit(EditorStyles.miniPullDown, text, 4f))), LineHeight);
            var content = new GUIContent(BaviGui.Ellipsize(text, EditorStyles.miniPullDown, r.width), PresetLabel.tooltip);
            if (EditorGUI.DropdownButton(r, content, FocusType.Keyboard, EditorStyles.miniPullDown)) ShowPresetMenu(r);
            _tutorial.Mark("preset", r);
        }

                void ShowPresetMenu(Rect under)
        {
            var menu = new GenericMenu();
            // 2.1.0, twentieth and twenty-first rounds (the owner): Default, Smoother, Smoothest, Skin-Tight (Tight Clothing until then).
            foreach (var preset in WeightTransferSettings.Presets)
            {
                var p = preset;
                menu.AddItem(new GUIContent(WeightTransferSettings.PresetName(p)), _presetShown == p, () =>
                {
                    _basePreset = p;
                    _settings.ApplyPreset(p);
                    Repaint();
                });
            }
            menu.AddSeparator(string.Empty);
            var reset = new GUIContent($"Reset to {WeightTransferSettings.PresetName(_basePreset)}");
            if (_presetShown != _basePreset) menu.AddItem(reset, false, () =>
            {
                _settings.ApplyPreset(_basePreset);
                Repaint();
            });
            else menu.AddDisabledItem(reset);
            menu.DropDown(under);
        }

        // ── Matching ──

        void DrawMatchingCard()
        {
            bool open = BaviGui.BeginSection(MatchingFold.Open, MatchingTitle);
            MatchingFold.Open = open;
            if (open)
            {
                WeightTransferSettings s = _settings;
                // Which target bones are solved: matching's own question (2.0.97; it was in Output).
                int unmatched = Mathf.Clamp((int)s.PreservedBoneMode, 0, UnmatchedOptions.Length - 1);
                int newUnmatched = SettingRows.PopupRow(UnmatchedLabel, unmatched, UnmatchedOptions);
                if (newUnmatched != unmatched) s.PreservedBoneMode = (PreservedBoneMode)newUnmatched;
                // 2.1.0, glove-finger build: the bones that keep the outfit's own weights, under the unmatched ones it resembles.
                DrawLockRow();
                int method = s.Method == WeightTransferMethod.SurfaceProjection ? 0 : 1;
                int chosen = SettingRows.SegmentsRow(MethodLabel, method, MethodItems);
                if (chosen != method) s.Method = chosen == 0 ? WeightTransferMethod.SurfaceProjection : WeightTransferMethod.HeatDiffusion;
                if (s.Method == WeightTransferMethod.SurfaceProjection) DrawProjectionBox(s);
                else DrawHeatBox(s);

                if (BaviGui.BeginBox(PositionsTitle, openByDefault: false))
                {
                    int position = s.PositionMode == PositionMode.RestPose ? 0 : 1;
                    int picked = SettingRows.SegmentsRow(TransformLabel, position, TransformOptions);
                    if (picked != position) s.PositionMode = picked == 0 ? PositionMode.RestPose : PositionMode.BakedPose;
                    // 2.1.0, thirteenth round (the owner's approved Pose row): with Baked Pose, the pose the meshes are measured in.
                    using (new EditorGUI.DisabledScope(s.PositionMode != PositionMode.BakedPose))
                    {
                        int pose = (int)s.TransferPose;
                        int now = SettingRows.SegmentsRow(PoseLabel, pose, PoseOptions);
                        if (now != pose) s.TransferPose = (TransferPose)now;
                        if (s.TransferPose == TransferPose.LegsSpread)
                            s.LegSpreadDegrees = SettingRows.SliderRow(SpreadLabel, s.LegSpreadDegrees, 2f, 30f, "°");
                    }
                }
                BaviGui.EndGroup();
            }
            BaviGui.EndSection(open);
        }

        void DrawProjectionBox(WeightTransferSettings s)
        {
            if (BaviGui.BeginBox(ProjectionCaption, openByDefault: false))
            {
                var row = SettingRows.Row(AnchorLabel);
                bool auto = s.AnchorDistance <= 0f;
                int picked = BaviGui.Segments(row.Left(BaviGui.SegmentsWidth(AnchorModes)), auto ? 0 : 1, AnchorModes);
                if (picked != (auto ? 0 : 1))
                {
                    s.AnchorDistance = picked == 0 ? 0f : 0.02f;
                    auto = picked == 0;
                }
                // The unit after the field in both modes, in the rows' one unit slot (2.1.0, twentieth round, a critic: Auto's
                // "×" stood before its slider, the Tear check's two rows below after its field).
                row.Left(4f);
                if (auto)
                {
                    SettingRows.Unit(ref row, "×");
                    // The number names its subject on screen, as Tear check's "max stretch" (2.1.0, N-1), where the slider
                    // keeps a usable width beside it; a narrow window keeps the slider and the name in the tooltip.
                    if (row.Rest.width - BaviGui.Fit(BaviGui.DimMiniStyle, "scale", 2f) >= 110f)
                        SettingRows.Word(ref row, "scale", AutoScaleTip);
                    Rect r = BaviGui.Middle(row.Rest, LineHeight);
                    BaviGui.Hint(r, AutoScaleTip);
                    s.AnchorAutoMultiplier = EditorGUI.Slider(r, s.AnchorAutoMultiplier, 1f, 6f);
                }
                else
                {
                    SettingRows.Unit(ref row, "cm");
                    s.AnchorDistance = SettingRows.LengthSlider(BaviGui.Middle(row.Rest, LineHeight), s.AnchorDistance, 0.001f, 0.2f, "cm");
                }
                // Auto's floor (2.1.0, twentieth round, the owner's): greyed with Fixed, where it does nothing.
                using (new EditorGUI.DisabledScope(!auto))
                {
                    RowCutter floor = SettingRows.Row(AnchorFloorLabel, indent: true);
                    SettingRows.Unit(ref floor, "mm");
                    Rect fr = BaviGui.Middle(floor.Rest, LineHeight);
                    BaviGui.Hint(fr, AnchorFloorLabel.tooltip);
                    s.AnchorAutoFloor = SettingRows.LengthSlider(fr, s.AnchorAutoFloor, 0f, 0.02f, "mm");
                }
                s.VisibilityFiltering = SettingRows.SwitchRow(VisibilityContent, s.VisibilityFiltering);
                // The two checks that also decide whether a vertex copies the source or is filled in (2.1.0, twentieth round,
                // page 44): a switch and its amount on one row each.
                s.TearCheck = SettingRows.SwitchSliderRow(TearCheckContent, s.TearCheck, ref s.TearMaxStretch, 1.5f, 10f, "×", TearAmountTip, "max stretch");
                s.NormalCheck = SettingRows.SwitchSliderRow(NormalCheckContent, s.NormalCheck, ref s.NormalMaxAngle, 10f, 89f, "°", NormalAmountTip, "max angle");
            }
            BaviGui.EndGroup();
        }

        void DrawHeatBox(WeightTransferSettings s)
        {
            if (BaviGui.BeginBox(HeatCaption, openByDefault: false))
            {
                s.NNeighbors = SettingRows.IntSliderRow(NeighboursLabel, s.NNeighbors, 10, 120);
                s.TCoef = SettingRows.NumberRow(DiffusionLabel, s.TCoef, 0.001);
            }
            BaviGui.EndGroup();
        }

        // ── Smoothing: the passes after the solve, a box that folds each, its switch on the caption ──

        void DrawSmoothingCard()
        {
            bool open = BaviGui.BeginSection(SmoothingCardFold.Open, SmoothingTitle);
            SmoothingCardFold.Open = open;
            if (open)
            {
                WeightTransferSettings s = _settings;
                // A bone weight below this is set to 0 after the solve (2.0.97; it was in Output).
                s.MinWeight = SettingRows.SliderRow(MinWeightLabel, s.MinWeight, 0.0001f, 0.01f);
                // The passes in the order they run (2.1.0, twentieth round; the viewer's Weight change lists them so too).
                bool on = s.ProximityBlendEnabled;
                if (BaviGui.BeginBox(ProximityCaption, ref on, true, openByDefault: false))
                {
                    using (new EditorGUI.DisabledScope(!on))
                    {
                        int mode = s.ProximityBlendMode == ProximityBlendMode.NearestVertex ? 0 : 1;
                        int newMode = SettingRows.SegmentsRow(BlendModeLabel, mode, BlendModeOptions);
                        if (newMode != mode) s.ProximityBlendMode = newMode == 0 ? ProximityBlendMode.NearestVertex : ProximityBlendMode.NearestFaceInterpolated;
                        s.ProximityCloseThreshold = SettingRows.LengthRow(CloseLabel, s.ProximityCloseThreshold, 0f, 0.1f, "mm");
                        s.ProximityFarThreshold = SettingRows.LengthRow(FarLabel, s.ProximityFarThreshold, 0.01f, 0.5f, "cm");
                    }
                }
                BaviGui.EndGroup();
                s.ProximityBlendEnabled = on;

                on = s.SmoothingEnabled;
                if (BaviGui.BeginBox(SmoothingCaption, ref on, true, openByDefault: false))
                {
                    using (new EditorGUI.DisabledScope(!on))
                    {
                        int mode = s.SmoothingMode == SmoothingMode.Spatial ? 1 : 0;
                        int newMode = SettingRows.SegmentsRow(ModeLabel, mode, ModeOptions);
                        if (newMode != mode) s.SmoothingMode = newMode == 1 ? SmoothingMode.Spatial : SmoothingMode.Topology;
                        s.SmoothingIterations = SettingRows.IntSliderRow(PassesLabel, s.SmoothingIterations, 1, 10);
                        s.SmoothingStrength = SettingRows.SliderRow(StrengthLabel, s.SmoothingStrength, 0f, 1f);
                        using (new EditorGUI.DisabledScope(s.SmoothingMode != SmoothingMode.Spatial))
                            s.SpatialSmoothRadius = SettingRows.LengthRow(RadiusLabel, s.SpatialSmoothRadius, 0.001f, 0.1f, "cm");
                        s.SmoothingDistanceLimit = SettingRows.LengthRow(FullStrengthLabel, s.SmoothingDistanceLimit, 0f, 0.2f, "cm");
                        // 2.1.0, twentieth round: from Experimental (page 44); the anchors it reads are Surface Projection's.
                        using (new EditorGUI.DisabledScope(s.Method != WeightTransferMethod.SurfaceProjection))
                            s.SmoothFilledIn = SettingRows.SwitchRow(SmoothFilledContent, s.SmoothFilledIn);
                        using (new EditorGUI.DisabledScope(s.PreservedBoneMode == PreservedBoneMode.Disabled))
                            s.SmoothPreservedBones = SettingRows.SwitchRow(SmoothUnmatchedContent, s.SmoothPreservedBones);
                        using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_maskName)))
                            s.SmoothAcrossMask = SettingRows.SwitchRow(SmoothAcrossMaskContent, s.SmoothAcrossMask);
                    }
                }
                BaviGui.EndGroup();
                s.SmoothingEnabled = on;

                on = s.CrossSideSuppressionEnabled;
                if (BaviGui.BeginBox(CrossSideCaption, ref on, true, openByDefault: false))
                {
                    using (new EditorGUI.DisabledScope(!on))
                    {
                        s.CrossSideSampleRadius = SettingRows.LengthRow(SampleRadiusLabel, s.CrossSideSampleRadius, 0.01f, 0.5f, "cm");
                        s.CrossSideCenterWidth = SettingRows.LengthRow(CentreWidthLabel, s.CrossSideCenterWidth, 0f, 0.1f, "mm");
                        s.CrossSideBoneCenterThreshold = SettingRows.LengthRow(BoneCentreLabel, s.CrossSideBoneCenterThreshold, 0.001f, 0.05f, "mm");
                    }
                }
                BaviGui.EndGroup();
                s.CrossSideSuppressionEnabled = on;

                // Center smoothing (2.1.0, twentieth round; Mirror smoothing until then): its first pass's rows, then its
                // second pass in a box of its own.
                on = s.MirrorSmoothingEnabled;
                if (BaviGui.BeginBox(CenterCaption, ref on, true, openByDefault: false))
                {
                    using (new EditorGUI.DisabledScope(!on))
                    {
                        s.MirrorReach = SettingRows.LengthRow(CenterBandLabel, s.MirrorReach, 0.005f, 0.3f, "cm");
                        s.MirrorSmoothingStrength = SettingRows.SliderRow(CenterStrengthLabel, s.MirrorSmoothingStrength, 0f, 1f);
                        s.MirrorTolerance = SettingRows.LengthRow(CenterPairLabel, s.MirrorTolerance, 0.0001f, 0.01f, "mm");
                        DrawCentrePass(s);
                    }
                }
                BaviGui.EndGroup();
                s.MirrorSmoothingEnabled = on;
            }
            BaviGui.EndSection(open);
        }

        /// <summary>Center smoothing ▸ Second pass in a region: a box of its own, its switch on its caption, its rows inside.</summary>
        void DrawCentrePass(WeightTransferSettings s)
        {
            bool on = s.CentrePassEnabled;
            if (BaviGui.BeginBox(CentrePassContent, ref on, true, openByDefault: false))
            using (new EditorGUI.DisabledScope(!on))
            {
                s.CentrePassRegion = (CentreRegion)SettingRows.SegmentsRow(CentreRegionLabel, (int)s.CentrePassRegion, CentreRegionItems);
                if (s.CentrePassRegion == CentreRegion.Bones)
                {
                    // The field, and at its right how many of the meshes' bones it finds (the names in the tooltip).
                    List<string> found = CentreBonesFound(s.CentrePassBones);
                    RowCutter row = BaviGui.LabelRow(CentreBonesLabel, EditorGUIUtility.labelWidth);
                    string count = found.Count == 1 ? "1 bone" : $"{found.Count} bones";
                    GUIStyle style = found.Count == 0 ? BaviGui.Tinted(BaviGui.DimMiniStyle, BaviGui.WarningText) : BaviGui.DimMiniStyle;
                    Rect countRect = row.Right(BaviGui.Fit(style, count, 6f));
                    GUI.Label(BaviGui.Middle(countRect, BaviGui.LineHeight), new GUIContent(count, found.Count == 0
                        ? "No bone on the ticked meshes matches these keywords; the second pass will not smooth anything (the first pass still runs)."
                        : "Matching bones found in the ticked meshes:" + string.Join(", ", found)), style);
                    row.Right(4f);
                    s.CentrePassBones = EditorGUI.DelayedTextField(BaviGui.Middle(row.Rest, BaviGui.LineHeight), s.CentrePassBones ?? string.Empty);
                    s.CentrePassWiden = SettingRows.LengthRow(CentreWidenLabel, s.CentrePassWiden, 0f, 0.1f, "cm");
                }
                else
                {
                    var names = new List<string>();
                    if (_maskCatalog != null) foreach (TransferMaskCatalog.MaskEntry e in _maskCatalog) names.Add(e.Name);
                    if (names.Count == 0)
                    {
                        SettingRows.PopupRow(CentreGroupLabel, 0, new[] { new GUIContent("None (no target has a mask group)") });
                    }
                    else
                    {
                        int at = Mathf.Max(0, names.IndexOf(s.CentrePassGroup));
                        var items = new GUIContent[names.Count];
                        for (int i = 0; i < items.Length; i++) items[i] = new GUIContent(names[i]);
                        s.CentrePassGroup = names[SettingRows.PopupRow(CentreGroupLabel, at, items)];
                    }
                }
                s.CentrePassReach = SettingRows.LengthRow(CentreReachLabel, s.CentrePassReach, 0.005f, 0.2f, "cm");
                // Passes, Strength, Spatial radius: Weight smoothing's order (a critic, rule 2).
                s.CentrePassPasses = SettingRows.IntSliderRow(CentrePassesLabel, s.CentrePassPasses, 1, 10);
                s.CentrePassStrength = SettingRows.SliderRow(CentreStrengthLabel, s.CentrePassStrength, 0f, 1f);
                s.CentrePassRadius = SettingRows.LengthRow(CentreRadiusLabel, s.CentrePassRadius, 0.005f, 0.1f, "cm");
                // 2.1.0, twenty-first round (the owner): the falloff with the distance to the body, Weight smoothing's row and name.
                s.CentrePassDistanceLimit = SettingRows.LengthRow(CentreFullStrengthLabel, s.CentrePassDistanceLimit, 0f, 0.1f, "cm");
            }
            BaviGui.EndGroup();
            s.CentrePassEnabled = on;
        }

        string _centreBonesKey;
        List<string> _centreBonesKept;

        /// <summary>
        /// The ticked meshes' bone names that hold one of the words, kept until the words or the ticked meshes change (2.1.0,
        /// twentieth round: read again on every pass while the box was open, about 7 ms of each frame with 17 meshes).
        /// </summary>
        List<string> CentreBonesFound(string field)
        {
            var key = new System.Text.StringBuilder(field ?? "");
            if (_discoveredTargets != null)
                foreach (TargetInfo t in _discoveredTargets)
                    if (t?.Renderer != null && t.IsEnabled) key.Append('|').Append(t.Renderer.GetInstanceID()).Append(':').Append(t.Renderer.sharedMesh != null ? t.Renderer.sharedMesh.GetInstanceID() : 0);
            if (_centreBonesKept != null && _centreBonesKey == key.ToString()) return _centreBonesKept;
            _centreBonesKey = key.ToString();
            return _centreBonesKept = CentreBonesFoundNow(field);
        }

        /// <summary>The ticked meshes' bone names that hold one of the words (a review: the pass reads the meshes' bones, not the source's).</summary>
        List<string> CentreBonesFoundNow(string field)
        {
            string[] words = WeightTransferService.CentreWords(field);
            var found = new List<string>();
            if (words.Length == 0 || _discoveredTargets == null) return found;
            foreach (TargetInfo t in _discoveredTargets)
            {
                if (t?.Renderer == null || !t.IsEnabled || t.Renderer.bones == null) continue;
                foreach (Transform b in t.Renderer.bones)
                {
                    if (b == null || found.Contains(b.name)) continue;
                    foreach (string w in words)
                        if (b.name.IndexOf(w, System.StringComparison.OrdinalIgnoreCase) >= 0) { found.Add(b.name); break; }
                }
            }
            return found;
        }

        // ── Output: what the transfer keeps and writes, and where ──

        void DrawOutputCard()
        {
            bool open = BaviGui.BeginSection(OutputFold.Open, OutputTitle);
            OutputFold.Open = open;
            if (open)
            {
                SettingRows.FolderRow(SaveFolderLabel, _outputFolder, folder =>
                {
                    _outputFolder = folder;
                    ClearNotice();
                    Repaint();
                });
                _verboseLogging = SettingRows.SwitchRow(VerboseContent, _verboseLogging);
            }
            BaviGui.EndSection(open);
        }
    }
}
