using BaviGeometry.Common;
using BaviGeometry.Native;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>Finds a settings field by its name: on the window, the component, or a group.</summary>
    internal delegate SerializedProperty FindSetting(string name);

    /// <summary>
    /// ADVANCED SHAPE TRANSFER'S SETTINGS, DRAWN ONCE (2.0.90). The window, the component's shared
    /// settings and a group's own settings all draw these blocks; until 2.0.90 the window and the
    /// inspector were two copies that had drifted apart (labels, defaults, ranges). The window's
    /// settings fields carry the component's field names, so one <see cref="FindSetting"/> serves all three.
    ///
    /// | Block | Fields | A group may have its own |
    /// |---|---|---|
    /// | <see cref="Method"/> | method, anchor distance, visibility filtering, neighbours, diffusion time | yes (<c>overrideMethod</c>) |
    /// | <see cref="WeightMatching"/> | weight-aware matching, threshold, penalty, penalized bones | yes (<c>overrideWeightMatching</c>) |
    /// | <see cref="Positions"/>, <see cref="OutfitAsOneMesh"/> | transform mode, welding; outfit as one mesh (2.1.0) | no |
    /// | <see cref="Smoothing"/>, <see cref="Limits"/> | spatial smoothing, smooth far from the source; fade far from the source, centre plane, limit (drawn after Correct penetration) | yes (<c>overrideSmoothing</c>) |
    /// | <see cref="Penetration"/> | correct penetration | yes (<c>overridePenetration</c>) |
    /// | <see cref="Normals"/> | recalculate normals | yes (<c>overrideNormals</c>) |
    /// | <see cref="SkipEmpty"/>, <see cref="Folder"/> | skip empty shapes, output folder | no |
    ///
    /// Each rule is in its control's tooltip; the rows hold the name and the values, one line each. Since 2.0.95 (the
    /// UI rules of Docs/37): no block writes a summary of its values for a header; a choice of two to four short options
    /// is joined buttons; a setting that is off at 0 has an On/Off switch; a value that depends on another stays in
    /// place and greys while that one is off (rows that came and went made the layout jump); boxes fold.
    /// </summary>
    internal static class ShapeTransferSettingsDrawer
    {
        // ── The fields each block reads (the tests check every name exists where it is drawn) ──

        // 2.0.99: a group's settings are named once, in GroupSettings; the avatar's are the component's only.
        internal static string[] MethodFields => GroupSettings.Method;
        internal static string[] WeightFields => GroupSettings.WeightMatching;
        internal static string[] PositionsFields => GroupSettings.Positions;
        internal static string[] SmoothingFields => GroupSettings.Smoothing;
        internal static string[] PenetrationFields => GroupSettings.Penetration;
        internal static string[] NormalsFields => GroupSettings.Normals;
        internal static readonly string[] AvatarFields = { "stripEmptyShapes", "emptyThreshold", "outputFolder" };

        // ── Names and their rules (one name per concept: Weight Transfer uses the same words) ──

        internal static readonly GUIContent MethodContent = new GUIContent("Method",
            "Selects how target vertices receive offsets (requires GeometrySolvers.dll).\n\nSurface " +
            "Projection (preferred): samples the nearest source surface and smoothly fills " +
            "distant vertices.\n\nPoint Cloud Heat: uses heat diffusion across both point clouds.");
        static readonly GUIContent AnchorContent = new GUIContent("Anchor distance",
            "Maximum distance from the source surface for a target vertex to copy source deltas " +
            "directly; farther vertices use the smooth solve.\n\nAuto: 75th-percentile target-to-source " +
            "distance times this multiplier per target.\n\nFixed: a set distance in centimeters.");
        static readonly GUIContent[] AnchorModes = { new GUIContent("Auto", "Calculated automatically for each target mesh."), new GUIContent("Fixed", "Fixed anchor distance in centimeters.") };
        static readonly GUIContent VisibilityContent = new GUIContent("Occlusion check",
            "Cast a ray through the source to find projections that pass through other source geometry (chest to back); " +
            "those vertices are filled by the solve instead.");
        static readonly GUIContent NeighboursContent = new GUIContent("Neighbors (K)",
            "Number of nearest source points sampled per target vertex. Lower values are sharper; higher values are smoother.");
        static readonly GUIContent DiffusionContent = new GUIContent("Diffusion time",
            "How far the heat spreads. Higher: smoother.");
        internal static readonly GUIContent WeightContent = new GUIContent("Weight-aware matching",
            "When a target vertex's nearest source point has different bone weights, look among nearby source triangles for one " +
            "whose weights match. Surface Projection only.");
        static readonly GUIContent ThresholdContent = new GUIContent("Similarity threshold",
            "The bone-weight similarity (0 to 1) a source match needs. Lower accepts more.");
        static readonly GUIContent PenaltyContent = new GUIContent("Penalty multiplier",
            "Penalty strength when a source match has weight on a penalized bone that the target vertex lacks.");
        static readonly GUIContent TransformContent = new GUIContent("Transform mode",
            "Coordinate space used for vertex matching.\n\nBind Pose (default): " +
            "evaluates meshes in their skinned rest pose (recommended for most " +
            "avatars).\n\nRest Pose: uses raw mesh vertices without transforms.\n\nRenderer " +
            "Transform: applies each renderer's transform instead of skinning.");
        static readonly GUIContent WeldContent = new GUIContent("Weld split vertices",
            "While matching, treat split vertices at one position (UV seams, hard edges) as one welded vertex. The mesh is not changed.");
        internal static readonly GUIContent OutfitContent = new GUIContent("Outfit as one mesh",
            // On is the default since 2.1.0's ninth round (outfitAsOneMesh = true); the tooltip said "Off (default)" until the
            // docs review of 2026-11-17 caught it.
            "On (default): combines all meshes of each outfit " +
            "into one surface during matching, solving, " +
            "smoothing, and correction, so seams within " +
            "0.01 mm move together and stay closed. Masks, " +
            "active shapes, and outputs remain per mesh.\n\n" +
            "Off: processes each target mesh separately, so where two meshes of an outfit meet " +
            "(a top and a skirt) the seam can open or clip.");
        internal static readonly GUIContent SpatialContent = new GUIContent("Spatial smoothing",
            "Number of spatial smoothing passes. Each pass averages vertex offsets with nearby " +
            "vertices within three average edge lengths in 3D space, including across separate layers.");
        static readonly GUIContent StrengthContent = new GUIContent("Strength", "How far each pass moves an offset toward the average (0 to 1).");
        static readonly GUIContent FarContent = new GUIContent("Smooth far from the source",
            "Spatial smoothing that grows with a vertex's distance from the source: none nearer than the first distance, " +
            "full at the second, so clothing on the skin keeps the body's shape and loose clothing is smoothed.");
        // 2.1.0 (the owner): one row with two points, where 'Beyond' was the full-strength distance alone (it read as the start).
        static readonly GUIContent FarRangeContent = new GUIContent("Distance from source",
            "A vertex's distance to the source's surface (the closest point on its triangles). Nearer than the first value, a vertex is " +
            "left as it is; from there the smoothing grows to full strength at the second value. Drag either handle, or type a value.");
        const string FarFromTip = "Minimum distance from the source surface in centimeters before distance-based smoothing begins.";
        const string FarToTip = "Distance from the source surface in centimeters where smoothing reaches full strength.";
        static readonly GUIContent PoseContent = new GUIContent("Matching pose",
            "Legs Spread turns the upper legs outward on a hidden copy of the skeletons " +
            "(the scene does not move) while matching and smoothing, so clothing " +
            "between the thighs follows its own leg instead of being averaged across " +
            "both. Clipping is still judged where the meshes really are. Needs " +
            "Transform mode Bind Pose. Bind Pose: the meshes as they are (the default).");
        static readonly GUIContent[] PoseOptions =
        {
            new GUIContent("Bind Pose", "As the meshes are (the default)"),
            new GUIContent("Legs Spread", "Rotates the upper legs outward during matching and smoothing."),
        };
        static readonly GUIContent SpreadContent = new GUIContent("Spread angle", "How far each upper leg (the body's and the clothing's) turns outward");
        static readonly GUIContent FadeContent = new GUIContent("Fade far from the source",
            "Fade offsets toward zero for target vertices farther than this from the nearest source vertex, in centimeters.");
        static readonly GUIContent CentreContent = new GUIContent("Center plane",
            "Near the center plane of this axis (X = 0 for left and right), fade the offset along the axis to zero, so vertices " +
            "on the plane stay on it. 'Within' is the distance from the plane, in centimeters. Off: no center plane.");
        static readonly GUIContent LimitContent = new GUIContent("Limit to",
            "Limit each target vertex's offset to this many times the offset of its nearest source vertex. Try 1.5 to 3.");
        internal static readonly GUIContent PenetrationContent = new GUIContent("Correct penetration",
            "After smoothing, push target vertices that end up inside the moved source surface back out.\n\nSmart: leave " +
            "vertices that are already inside the source at rest. Always Correct: push out every one.");
        internal static readonly GUIContent NormalsContent = new GUIContent("Recalculate normals",
            "Experimental: keep Off for legacy or custom normals. On recomputes normal deltas from displaced geometry; " +
            "Off leaves them zeroed (like Unity's Legacy Blendshape Normals, recommended for most VRChat avatars).");
        static readonly GUIContent SkipEmptyContent = new GUIContent("Skip empty shapes",
            "Leave out a transferred shape whose largest offset on a target is below this, in millimeters.");
        static readonly GUIContent FolderContent = new GUIContent("Save folder",
            "Destination folder for generated meshes. Leave empty " +
            "to save in a Bavi-Generated folder beside each model.");
        static readonly GUIContent[] CentreAxes =
        {
            new GUIContent("Off", "No center plane."), new GUIContent("X", "The plane X = 0 (left and right)."),
            new GUIContent("Y", "The plane Y = 0."), new GUIContent("Z", "The plane Z = 0."),
        };
        static readonly GUIContent ProjectionCaption = new GUIContent("Surface Projection",
            "Surface Projection's own settings: how near a target vertex must be to take the source's deltas, and whether hidden projections are dropped.");
        static readonly GUIContent HeatCaption = new GUIContent("Point Cloud Heat", "Point Cloud Heat's own settings.");
        static readonly GUIContent[] MethodItems =
        {
            new GUIContent("Surface Projection", "Preferred: the source's deltas at the nearest point of its surface; vertices too far from it are filled by a smooth solve."),
            new GUIContent("Point Cloud Heat", "Second choice: heat diffusion over the points of both meshes."),
        };
        static readonly GUIContent[] PenetrationModes =
        {
            new GUIContent("Smart", "Leave vertices that are already inside the source at rest."),
            new GUIContent("Always Correct", "Push out every vertex that ends up inside."),
        };
        static readonly GUIContent PassesContent = new GUIContent("Passes", "Smoothing passes (1 to 10)");
        static readonly GUIContent FalloffContent = new GUIContent("Falloff",
            "How the strength grows between the two distances. 0: late, most of it near the second distance. 1: early, much of it " +
            "near the first. 0.5 (default) in between.");
        static readonly GUIContent SpatialPassesContent = new GUIContent("Passes", SpatialContent.tooltip);
        static readonly GUIContent FadeFalloffContent = new GUIContent("Falloff", "How the fade far from the source starts. 0: a sharp cut-off. 1: a gradual one.");
        static readonly GUIContent LimitsCaption = new GUIContent("Limits",
            "Three ways to keep the offsets in check: fade them far from the source, hold the center plane, cap their size.");
        static readonly GUIContent ClearanceContent = new GUIContent("Clearance", "The gap to keep, in millimeters; raise it in small steps");
        static readonly GUIContent ModeContent = new GUIContent("Mode",
            "Smart: leave vertices that are already inside the source at rest. Always Correct: push out every one.");

        static SerializedProperty F(FindSetting find, string name) => find(name);

        // ── Blocks ──

        /// <summary>
        /// The method as joined buttons, then its own settings in a box. The anchors eye on that box's caption was removed
        /// on 2026-11-20 (the owner: deprecated; the Viewer is where a transfer is judged).
        /// </summary>
        public static void Method(FindSetting find)
        {
            SerializedProperty method = F(find, "transferMethod");
            var row = SettingRows.Row(MethodContent);
            bool surface = method.intValue == (int)TransferMethod.SurfaceProjection;
            Rect r = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
            EditorGUI.BeginProperty(r, GUIContent.none, method);
            int picked = BaviGui.Segments(r, surface ? 0 : 1, MethodItems);
            if (picked != (surface ? 0 : 1))
            {
                method.intValue = picked == 0 ? (int)TransferMethod.SurfaceProjection : (int)TransferMethod.PointCloudHeat;
                surface = picked == 0;
            }
            EditorGUI.EndProperty();
            if (!NativeSolvers.IsAvailable)
                SettingRows.Warning("GeometrySolvers.dll is not loaded: both methods need it, so a transfer fails.");

            if (surface)
            {
                if (BaviGui.BeginBox(ProjectionCaption, openByDefault: false))
                {
                    SerializedProperty distance = F(find, "anchorDistance");
                    SerializedProperty multiplier = F(find, "anchorAutoMultiplier");
                    row = SettingRows.Row(AnchorContent);
                    bool auto = distance.floatValue <= 0f;
                    Rect mode = BaviGui.Middle(row.Left(BaviGui.SegmentsWidth(AnchorModes)), BaviGui.LineHeight);
                    EditorGUI.BeginProperty(mode, GUIContent.none, distance);
                    int chosen = BaviGui.Segments(mode, auto ? 0 : 1, AnchorModes);
                    if (chosen != (auto ? 0 : 1))
                    {
                        distance.floatValue = chosen == 0 ? 0f : 0.02f;
                        auto = chosen == 0;
                    }
                    EditorGUI.EndProperty();
                    if (auto)
                    {
                        // As Weight Transfer's row (2.1.0, N-1): "×" after the number, the number's name before the slider.
                        SettingRows.Unit(ref row, "×");
                        if (row.Rest.width - BaviGui.Fit(BaviGui.DimMiniStyle, "scale", 2f) >= 110f)   // room for the slider too
                            SettingRows.Word(ref row, "scale", "Auto's anchor distance: the 75th-percentile distance from the target to the source, times this number");
                        SettingRows.Slider(row.Rest, multiplier, 1f, 6f);
                    }
                    else SettingRows.LengthSlider(row.Rest, distance, 0.001f, 0.2f, "cm");
                    SettingRows.SwitchRow(F(find, "visibilityFiltering"), VisibilityContent);
                }
                BaviGui.EndGroup();
            }
            else
            {
                if (BaviGui.BeginBox(HeatCaption, openByDefault: false))
                {
                    row = SettingRows.Row(NeighboursContent);
                    SettingRows.IntSlider(row.Rest, F(find, "nNeighbors"), 10, 120);
                    row = SettingRows.Row(DiffusionContent);
                    SettingRows.Double(ref row, F(find, "tCoef"), 0.001, DiffusionContent.tooltip);
                }
                BaviGui.EndGroup();
            }
        }

        /// <summary>
        /// Weight-aware matching, in a box that folds, its switch on the caption (2.0.91). The whole box greys while
        /// Point Cloud Heat is chosen (it does not use it); its values grey while it is off; the penalized bones list
        /// shows while it is on, under its heading row, which always stays. The similarity eye on the caption was removed
        /// on 2026-11-20 (the owner: deprecated).
        /// </summary>
        public static void WeightMatching(FindSetting find, bool surfaceProjection, Transform[] sourceBones, FixedList boneList)
        {
            using (new EditorGUI.DisabledScope(!surfaceProjection))
            {
                bool open = SettingRows.BeginSwitchBox(F(find, "weightAwareMatching"), WeightContent, out bool on, openByDefault: false);
                if (open)
                {
                    if (!surfaceProjection) SettingRows.Warning("Surface Projection only: Point Cloud Heat does not use it.");
                    using (new EditorGUI.DisabledScope(!on))
                    {
                        var row = SettingRows.Row(ThresholdContent);
                        SettingRows.Slider(row.Rest, F(find, "weightMatchThreshold"), 0f, 1f);
                        row = SettingRows.Row(PenaltyContent);
                        SettingRows.Slider(row.Rest, F(find, "weightMatchForeignPenalty"), 1f, 10f);
                        PenalizedBones.Draw(F(find, "weightMatchPenalizedBones"), sourceBones, boneList, showList: on);
                    }
                }
                BaviGui.EndGroup();
            }
        }

        /// <summary>Where positions are measured, welding and the transfer pose (Legs spread, 2.1.0): the rows only (the caller puts them in a box).</summary>
        public static void Positions(FindSetting find)
        {
            var row = SettingRows.Row(TransformContent);
            SettingRows.Enum(row.Rest, F(find, "vertexTransformMode"));
            SerializedProperty weld = F(find, "weldVertices");
            row = SettingRows.SwitchRow(weld, WeldContent);
            using (new EditorGUI.DisabledScope(!weld.boolValue))
            {
                SettingRows.Word(ref row, "within");
                SettingRows.Length(ref row, F(find, "weldDistance"), 0f, 1f, "mm", "How close two split vertices must be to weld, in millimeters");
            }
            // 2.1.0 (the owner): Weight Transfer's Transfer pose row, with Legs spread. Bind Pose only.
            SerializedProperty legs = F(find, "legsSpread");
            using (new EditorGUI.DisabledScope(F(find, "vertexTransformMode").intValue != (int)VertexTransformMode.BindPose))
            {
                row = SettingRows.Row(PoseContent);
                Rect seg = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
                EditorGUI.BeginProperty(seg, GUIContent.none, legs);
                int now = legs.boolValue ? 1 : 0;
                int picked = BaviGui.Segments(seg, now, PoseOptions);
                if (picked != now) legs.boolValue = picked == 1;
                EditorGUI.EndProperty();
                if (legs.boolValue)
                {
                    row = SettingRows.Row(SpreadContent, indent: true);
                    SettingRows.Slider(row.Rest, F(find, "legSpreadDegrees"), 2f, 30f, "°");
                }
            }
        }

        /// <summary>
        /// Outfit as one mesh (2.1.0, seventh round): one row with its switch, under the Positions box, in sight while the
        /// boxes are folded. Its field is in the Positions block of <see cref="GroupSettings"/>.
        /// </summary>
        public static void OutfitAsOneMesh(FindSetting find) => SettingRows.SwitchRow(F(find, "outfitAsOneMesh"), OutfitContent);

        /// <summary>
        /// The smoothing steps as two boxes (2.0.95): spatial smoothing and smoothing far from the source, each with its
        /// switch on the caption. The boxes start folded; their switches stay in sight. The limits are <see cref="Limits"/>,
        /// drawn after Correct penetration since 2.1.0.
        /// </summary>
        public static void Smoothing(FindSetting find)
        {
            // Spatial smoothing is off at 0 passes; its switch turns it on at 2.
            SerializedProperty passes = F(find, "smoothIterations");
            bool spatial = passes.intValue > 0, wasSpatial = spatial;
            bool open = BaviGui.BeginBox(SpatialContent, ref spatial, true, null, null, null, openByDefault: false);
            if (spatial != wasSpatial) passes.intValue = spatial ? 2 : 0;
            if (open)
            {
                using (new EditorGUI.DisabledScope(!spatial))
                {
                    var row = SettingRows.Row(SpatialPassesContent);
                    if (spatial) SettingRows.IntSlider(row.Rest, passes, 1, 10);
                    else EditorGUI.IntSlider(BaviGui.Middle(row.Rest, BaviGui.LineHeight), 2, 1, 10);
                    row = SettingRows.Row(StrengthContent);
                    SettingRows.Slider(row.Rest, F(find, "smoothStrength"), 0f, 1f);
                }
            }
            BaviGui.EndGroup();

            if (SettingRows.BeginSwitchBox(F(find, "distanceSmoothEnabled"), FarContent, out bool far, openByDefault: false))
            {
                using (new EditorGUI.DisabledScope(!far))
                {
                    SettingRows.LengthRangeRow(FarRangeContent, F(find, "distanceSmoothStart"), F(find, "distanceSmoothRadius"),
                        0f, 0.05f, 1f, "cm", FarFromTip, FarToTip);
                    var row = SettingRows.Row(PassesContent);
                    SettingRows.IntSlider(row.Rest, F(find, "distanceSmoothIterations"), 1, 10);
                    row = SettingRows.Row(FalloffContent);
                    SettingRows.Slider(row.Rest, F(find, "distanceSmoothFalloff"), 0f, 1f);
                }
            }
            BaviGui.EndGroup();
        }

        /// <summary>
        /// The limits (fade far from the source, the centre plane, the limit to the source's offset), each row with its own
        /// switch, in a box that starts folded. Drawn under Correct penetration since 2.1.0 (the owner); it sat under the
        /// smoothing boxes before. Only the place on screen moved: the steps run in the order page 05 gives.
        /// </summary>
        public static void Limits(FindSetting find)
        {
            if (BaviGui.BeginBox(LimitsCaption, openByDefault: false))
            {
                bool fading = ZeroOffRow(FadeContent, F(find, "distanceAttenuationRadius"), 0.05f, "cm", 10f);
                using (new EditorGUI.DisabledScope(!fading))
                {
                    var row = SettingRows.Row(FadeFalloffContent, indent: true);
                    SettingRows.Slider(row.Rest, F(find, "distanceAttenuationFalloff"), 0f, 1f);
                }
                CentrePlaneRow(F(find, "centerSmoothAxis"), F(find, "centerSmoothFalloff"));
                ZeroOffRow(LimitContent, F(find, "sourceClampFactor"), 2f, "× source offset", 100f);
            }
            BaviGui.EndGroup();
        }

        /// <summary>
        /// A setting that is off at 0 (2.0.95; it said "0: off" in grey): its name, an On/Off switch, then its value
        /// greyed while off. On puts <paramref name="onValue"/> back when the value is 0; Off sets 0. Returns whether it is on.
        /// </summary>
        static bool ZeroOffRow(GUIContent label, SerializedProperty prop, float onValue, string unit, float max)
        {
            var row = SettingRows.Row(label);
            Rect sw = BaviGui.Middle(row.Left(BaviGui.SwitchWidth), BaviGui.LineHeight);
            bool on = prop.floatValue > 0f;
            EditorGUI.BeginProperty(sw, GUIContent.none, prop);
            bool now = BaviGui.Switch(sw, on, label.tooltip);
            if (now != on) prop.floatValue = now ? onValue : 0f;
            EditorGUI.EndProperty();
            using (new EditorGUI.DisabledScope(!now))
            {
                // A length is shown in its unit, kept in metres (2.1.0); "× source offset" is a plain number.
                if (SettingRows.LengthScale(unit) != 1.0) SettingRows.Length(ref row, prop, 0f, max, unit, label.tooltip);
                else
                {
                    SettingRows.Float(ref row, prop, 0f, max, label.tooltip);
                    SettingRows.Word(ref row, unit);
                }
            }
            return now;
        }

        /// <summary>Centre plane [Off | X | Y | Z] within [1] cm. Off is a distance of 0; an axis puts 1 cm back when it was 0.</summary>
        static void CentrePlaneRow(SerializedProperty axis, SerializedProperty within)
        {
            var row = SettingRows.Row(CentreContent);
            Rect seg = BaviGui.Middle(row.Left(BaviGui.SegmentsWidth(CentreAxes)), BaviGui.LineHeight);
            bool on = within.floatValue > 0f;
            int now = on ? Mathf.Clamp(axis.intValue, 0, 2) + 1 : 0;
            EditorGUI.BeginProperty(seg, GUIContent.none, axis);
            int picked = BaviGui.Segments(seg, now, CentreAxes);
            if (picked != now)
            {
                if (picked == 0) within.floatValue = 0f;
                else
                {
                    axis.intValue = picked - 1;
                    if (within.floatValue <= 0f) within.floatValue = 0.01f;
                }
            }
            EditorGUI.EndProperty();
            using (new EditorGUI.DisabledScope(picked == 0))
            {
                // "within" only where the field and its unit still fit after it (2.1.0: at the window's smallest width
                // the four axis buttons left so little that "cm" was cut off).
                if (row.Rest.width - BaviGui.Fit(BaviGui.DimMiniStyle, "within", 2f) >= BaviGui.NumberFieldWidth + 30f)
                    SettingRows.Word(ref row, "within");
                SettingRows.Length(ref row, within, 0f, 10f, "cm", CentreContent.tooltip);
            }
        }

        /// <summary>Correct penetration, in a box that folds, its switch on the caption.</summary>
        public static void Penetration(FindSetting find)
        {
            if (SettingRows.BeginSwitchBox(F(find, "correctPenetration"), PenetrationContent, out bool on, openByDefault: false))
            {
                using (new EditorGUI.DisabledScope(!on))
                {
                    var row = SettingRows.Row(ClearanceContent);
                    SettingRows.Length(ref row, F(find, "penetrationClearance"), 0f, 1f, "mm", ClearanceContent.tooltip);
                    row = SettingRows.Row(ModeContent);
                    SettingRows.Segments(BaviGui.Middle(row.Rest, BaviGui.LineHeight), F(find, "penetrationMode"), PenetrationModes);
                }
            }
            BaviGui.EndGroup();
        }

        public static void Normals(FindSetting find) => SettingRows.SwitchRow(F(find, "recalculateNormals"), NormalsContent);

        /// <summary>Skip empty shapes [On] below [0.1] mm; the threshold greys while off.</summary>
        public static void SkipEmpty(FindSetting find)
        {
            SerializedProperty on = F(find, "stripEmptyShapes");
            var row = SettingRows.SwitchRow(on, SkipEmptyContent);
            using (new EditorGUI.DisabledScope(!on.boolValue))
            {
                SettingRows.Word(ref row, "below");
                SettingRows.Length(ref row, F(find, "emptyThreshold"), 0f, 1f, "mm", SkipEmptyContent.tooltip);
            }
        }

        /// <summary>The save folder (the shared row: Weight Transfer draws the same).</summary>
        public static void Folder(FindSetting find)
        {
            SerializedProperty prop = F(find, "outputFolder");
            var later = SettingRows.Later(prop);
            SettingRows.FolderRow(FolderContent, prop.stringValue, folder => later(p => p.stringValue = folder));
        }
    }
}
