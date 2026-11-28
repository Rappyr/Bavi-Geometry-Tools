using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// THE VIEWER (2.0.107, Docs/38; the owner: "a visual overlay/view section similar to simple shape transfer", "color
    /// highlight distinction for clipping different colors for different meshes", and "a heatmap of the displacement").
    /// Its own picture (<see cref="PreviewPane"/>), never the Scene view: the body and the ticked targets with one body
    /// blendshape at a weight, each target checked against the body (<see cref="ClippingCheck"/>).
    ///
    /// | Row | What |
    /// |---|---|
    /// | Shape | The source mesh's blendshape on show; ticked ones first; None (the meshes as they are) until something is generated (2.1.0, the owner: the first shape "shows clipping and might confuse the user"). Its menu names how many meshes each generated shape makes clip (Previous's too), and holds "Count Clipping Before a Transfer" (off) |
    /// | Weight | 0 to 100. While it is dragged the meshes move; the check runs on release when it takes longer than 50 ms |
    /// | Target Meshes | Generated, Previous, Current Mesh (2.0.108; <see cref="ShapeTransferWindow.Generate"/>). Previous names what differs from Generated, with Use These Settings; Generated says what changed since it was made |
    /// | Colour | Clipping (each clipping mesh's areas in its own colour, a dot on an area too small to see, faint where something is in front), Displacement (how far the shape moves each vertex), Correction (how far Correct penetration moved it) |
    /// | Source Mesh | Solid (the default since 2.1.0, the owner: "the more useful mode"), See-through, Hidden |
    /// | Overlays (closed) | Wireframe; Clipping Without the Shape (clipping a target has without the shape; off; "Original Clipping" until 2.1.0's Restore, where "original" came to mean the original mesh) |
    /// | Under the picture | The area last framed; Next Area, Frame |
    /// | The list | A colour chip (hollow while it does not clip), the name (a click frames its next area), how many vertices clip and how deep; an eye, ⋮ |
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | A target that has a shape of the body shape's name is checked with it at the same weight; one that lacks it, without | One rule before and after a run, with nothing kept from Last run (a script reload empties it) |
    /// | Rebuilt when a mesh's vertices, shapes or readability change, or the matrix of the window's Positions mode moves | A reimported mesh keeps its instance id; a posed avatar in Bind pose moves its matrix (a review found both left stale) |
    /// | A mesh whose box does not meet the body's (grown by 5 cm) is "not on the body" and left out of the counts | In Rest pose, meshes merged by an optimiser lie in other spaces; their numbers would mean nothing |
    /// | Only a mesh that clips takes a palette colour (and keeps it while ticked) | A colour names something in the picture (Docs/37 rule 11's exception) |
    /// </summary>
    public partial class ShapeTransferWindow
    {
        const float WideLayoutWidth = 820f;
        /// <summary>A check slower than this waits for the slider's release; the meshes still move while it is dragged.</summary>
        const double LiveCheckMs = 50.0;
        /// <summary>How far outside the body's box a mesh may lie and still be on the body (metres).</summary>
        const float OnBodyMargin = 0.05f;
        /// <summary>At most this many areas of one mesh are marked in the picture (the largest).</summary>
        const int MostRings = 12;
        /// <summary>An area smaller than this on screen (its radius, in pixels) gets a dot: a larger one shows by its colour.</summary>
        const float DotBelowPixels = 10f;
        /// <summary>How long the outline of an area Show Next or Next Area framed stays (seconds; it fades in the last half).</summary>
        const double FocusSeconds = 2.0;

        [SerializeField] string _viewShape = "";
        // The user picked None: kept after a Generate (a new generation otherwise shows its first shape).
        [SerializeField] bool _viewShapeNone;
        static readonly GUIContent NoneShapeContent = new GUIContent("None", "Shows the source and target meshes with no shape applied.");
        [SerializeField] float _viewWeight = 100f;
        readonly ReleaseSlider _viewWeightSlider = new ReleaseSlider();
        // 0 see-through, 1 solid, 2 hidden. 2.1.0: Solid by default (the owner); a new name, so a window saved on See-through starts Solid.
        [SerializeField] int _viewSourceLook = 1;
        [SerializeField] int _viewColour;     // ColClipping … ColSmoothing (the View pull-down; 2.1.0: three more)
        [SerializeField] int _viewSmoothStep; // Smoothing change's step (SmoothingSteps: All, Spatial, Far, Limits)

        // The views (2.1.0, the owner: what was copied, filled in or smoothed, and the distance to the source, as Weight Transfer's
        // viewer shows them; one pull-down named View, as Weight Transfer's). The stored numbers of the first three are unchanged.
        const int ColClipping = 0, ColDisplacement = 1, ColCorrection = 2, ColOrigin = 3, ColDistance = 4, ColSmoothing = 5;

        /// <summary>The colour drawn: Correction only while the generation on show has one (else Clipping; the choice is kept).</summary>
        int ViewColourNow => _viewColour == ColCorrection && (GenShown == null || !GenShown.Settings.CorrectPenetration) ? ColClipping
            : _viewColour < 0 || _viewColour > ColSmoothing ? ColClipping : _viewColour;

        /// <summary>The views that colour by a log heatmap of a length (and draw its scale under the strip).</summary>
        bool HeatView => ViewColourNow == ColDisplacement || ViewColourNow == ColCorrection || ViewColourNow == ColSmoothing;
        // Clipping without the shape: clipping the clothing has without the shape. Off (2.0.108, the owner: "off by default"); a new
        // name, so a window saved with the old switch On starts Off.
        [SerializeField] bool _viewOriginal;
        [SerializeField] bool _viewCountBefore;   // the Shape list's counts before a transfer (off)
        [SerializeField] bool _viewWire;          // the wireframe over the picture
        // Clipping drawn faintly through the target meshes in front of it. Off (2.0.108, the owner: drawn through
        // everything, "you lose the sense of depth and whether or not it is actually clipping").
        [SerializeField] bool _viewThrough;
        [SerializeField] int _viewTargets;    // 0 Generated, 1 Previous, 2 Current Mesh (2.0.108; a new name, so old windows start on Generated)

        static readonly GUIContent ViewerTitle = new GUIContent("Viewer",
            "The source mesh and the ticked target meshes with one source blendshape applied. It never changes the avatar.");
        static readonly GUIContent ViewShapeContent = new GUIContent("Shape",
            "The source mesh's blendshape shown; the ticked ones first. The menu names how many meshes each generated shape makes clip.");
        static readonly GUIContent ViewWeightContent = new GUIContent("Weight", "The blendshape's weight on the source mesh and on the target meshes");
        static readonly GUIContent ViewColourContent = new GUIContent("Color", "What the colors on the meshes report");
        static readonly GUIContent[] ViewColourItems =
        {
            new GUIContent("Clipping", "Highlights target vertices inside the source mesh using each mesh's assigned color (with dots on tiny areas, dimmed when occluded)."),
            new GUIContent("Displacement", "Shows blendshape displacement per vertex at this weight on a purple-to-yellow log scale, with unmoved areas in gray."),
            new GUIContent("Correction", "How far Correct penetration moved each target vertex at this weight (recorded in the same run), on the same scale"),
            new GUIContent("Copied or Filled In", "Shows how Surface Projection assigned each vertex's offset: copied " +
                "from the nearest source point, smoothly filled in, isolated without " +
                "anchors, or kept unchanged by the mask. Applies across all shapes."),
            new GUIContent("Distance to Source", "Shows each target vertex's distance to the source surface from 0 to the " +
                "anchor distance on a gradient, with farther vertices shown in a solid color."),
            new GUIContent("Smoothing Change", "Shows how far smoothing changed each target vertex's offset at this weight, " +
                "either across all steps or for an individual step, using the displacement scale."),
        };
        static readonly GUIContent ViewModeTip = new GUIContent("View",
            "Selects what the colors show: Clipping (target vertices inside the source), Displacement (how far " +
            "each vertex moves), Correction (what Correct penetration moved), Copied or Filled In (how each vertex " +
            "got its offset), Distance to Source, or Smoothing Change (what smoothing moved, in all or by step).");
        static readonly string[] SmoothStepNames = { "All smoothing", "Spatial smoothing", "Smooth far from the source", "Limits" };

        // Copied or filled in: one colour per way (Weight Transfer's Anchors colours, so the two viewers read alike).
        static readonly Color32 CopiedColour = new Color32(190, 190, 190, 255);
        static readonly Color32 CopiedWeightColour = new Color32(150, 170, 200, 255);
        static readonly Color32 TooFarColour = new Color32(40, 176, 166, 255);
        static readonly Color32 HiddenColour = new Color32(132, 206, 92, 255);
        static readonly Color32 WeightFilledColour = new Color32(240, 150, 40, 255);
        static readonly Color32 NoAnchorColour = new Color32(245, 215, 70, 255);
        static readonly Color32 KeptMaskColour = new Color32(90, 140, 240, 255);
        static readonly GUIContent ViewTargetsContent = new GUIContent("Target meshes", "Selects which target meshes appear in the preview and list.");
        static readonly GUIContent[] ViewTargetsItems =
        {
            new GUIContent("Generated", "The last Generate: what Apply writes"),
            new GUIContent("Previous", "The previous generation, for comparison."),
            new GUIContent("Current Mesh", "The target meshes as they are in the scene, with their own blendshape of this name if they have one"),
        };
        static readonly GUIContent ViewWireButton = new GUIContent("Wireframe", "The meshes' edges over the colors (the source mesh's while it is Solid)");
        static readonly GUIContent ViewDisplayMenuTip = new GUIContent("", "Less used: Clipping Without the Shape, Clipping Through Other Meshes, Count Clipping Before a Transfer");
        const string OriginalItem = "Clipping Without the Shape";
        const string ThroughItem = "Clipping Through Other Meshes";
        static readonly GUIContent ViewWireContent = new GUIContent("Wireframe", "Draws mesh wireframe edges over the preview (including the source mesh when Solid).");
        static readonly GUIContent ViewOriginalContent = new GUIContent("Clipping Without the Shape",
            "Clipping already present on a target mesh at weight 0, such as a fitting issue or an " +
            "intentionally tucked garment. When off, baseline clipping is excluded from colors and counts.");
        const string CountBeforeItem = "Count Clipping Before a Transfer";
        static readonly GUIContent ViewBodyContent = new GUIContent("Source Mesh", "How the source mesh is drawn");
        static readonly GUIContent[] ViewBodyItems =
        {
            new GUIContent("See-through", "Renders the source mesh semi-transparently so target meshes underneath remain visible."),
            new GUIContent("Solid", "The source mesh solid; clipping inside it still shows, faintly"),
            new GUIContent("Hidden", "The target meshes alone"),
        };
        static readonly GUIContent ViewFrameContent = new GUIContent("Focus All", "Focus the picture on the source and target meshes (F).");
        static readonly GUIContent ViewNextAreaContent = new GUIContent("Next Area", "Focus the picture on the next clipping area, deepest first");
        static readonly GUIContent ViewScaleContent = new GUIContent("Scale", "The heatmap's colors: a vertex the shape moves this far, on a log scale");

        /// <summary>What a target shows in the picture.</summary>
        enum ClothingState
        {
            Plain,          // no shape: it lacks one (Current Mesh), or the generation gives it nothing
            Own,            // Current Mesh: its own shape of this name
            Result,         // the generation's shape
            Kept,           // Replace existing shapes is Off and it has this shape: a write keeps its own
            OutOfDate,      // the generation was made on another source mesh, or this mesh has other vertices now
            NotGenerated,   // nothing generated, or not this shape or this mesh
        }

        /// <summary>One ticked target in the viewer.</summary>
        sealed class ViewMesh
        {
            public SkinnedMeshRenderer Renderer;
            public string Key;
            public string Topo;               // the key without its active shapes: the same weld and bones
            // What its last check was made with (2.1.0: an unchanged mesh is not checked again).
            public ClippingBody CheckedBody;
            public ClippingMesh CheckedData;
            public float CheckedWeight;
            public string CheckedShape;
            public int Colour = -1;           // -1: none yet (it has not clipped)
            public ClippingMesh Data;
            public string Problem;
            public bool HasShape;
            public string ClothingKey;        // what its shape came from (before, or which preview)
            public ClothingState Clothing;    // what the picture shows of it
            public Vector3[] CorrectionWelded; // what Correct penetration moved, welded, in the check's space (at the frame's weight)
            public float CorrectionFrame = 100f;
            // 2.1.0, the views: how each welded vertex got its offset, its distance to the source, what each smoothing step moved.
            public byte[] OriginWelded;
            public float[] DistanceWelded;
            public float AnchorDistance;
            public float[][] SmoothWelded;
            public bool OffBody;
            public ClippingResult Result, AtZero;
            public Vector3[] Positions;
            public int[] SplitTriangles;
            public Mesh Display;
            public bool Hidden;
            public int NextArea;
            // What the list shows (with or without the clipping at weight 0).
            public int Count;
            public float Deepest;
            public readonly List<ClippingResult.Area> Areas = new List<ClippingResult.Area>();
        }

        PreviewPane _pane;
        Material _viewSolid, _viewSeeThrough, _viewBehind, _viewWireMaterial;
        ClippingBody _viewBodyData;
        string _viewBodyKey, _viewProblem, _viewShapeShown;
        string _viewBodyBase, _viewBodyHeld;   // 2.1.0: the body's key without its active shapes, and those shapes
        int[] _bodySplitTriangles;
        Bounds _bodyBounds;
        Mesh _bodyDisplay;
        Vector3[] _bodyMoved;                 // the body's positions while the slider is dragged (no check)
        readonly List<ViewMesh> _viewMeshes = new List<ViewMesh>();
        readonly Dictionary<SkinnedMeshRenderer, int> _viewColours = new Dictionary<SkinnedMeshRenderer, int>();
        bool _viewDirty = true;
        float _checkedWeight = -1f, _movedWeight = -1f;
        double _viewMs;
        string _viewTimes;
        float _heatTop;
        FixedList _viewList;
        readonly List<int> _viewOrder = new List<int>();
        int _nextAreaAll;
        bool _framePending;
        Vector2 _viewScroll;

        // ── What the viewer shows of a generation (ShapeTransferWindow.Generate.cs makes them) ──

        // The area Show Next or Next Area framed, outlined for a moment.
        ViewMesh _focusMesh;
        ClippingResult.Area _focusArea;
        double _focusAt = -100.0;

        /// <summary>The generation on show: Generated, Previous, or none (Current Mesh).</summary>
        Generation GenShown => _viewTargets == 0 ? _generated : _viewTargets == 1 ? _previous : null;

        /// <summary>The words for the window's mask.</summary>
        string MaskWords() => string.IsNullOrEmpty(maskName) ? "none" : maskName + (maskInvert ? " (inverted)" : "") + (maskSkipMissing ? ", skipping meshes without it" : "");

        /// <summary>
        /// Each setting that differs between two sets of settings, by the window's own names, with both values
        /// ("Spatial smoothing ▸ Passes 0 → 2"); the mask too.
        /// </summary>
        internal static List<string> SettingDifferences(ShapeTransferSettings was, ShapeTransferSettings now, string wasMask, string nowMask)
        {
            var differences = new List<string>();
            foreach (var (name, a, b) in SettingChanges(was, now, wasMask, nowMask)) differences.Add($"{name} {a} → {b}");
            return differences;
        }

        /// <summary>Each setting that differs, as its name and both values.</summary>
        internal static List<(string Name, string Was, string Now)> SettingChanges(ShapeTransferSettings was, ShapeTransferSettings now, string wasMask, string nowMask)
        {
            var changes = new List<(string, string, string)>();
            foreach (var (field, name) in SettingNames)
            {
                var info = typeof(ShapeTransferSettings).GetField(field);
                string a = SettingText(info.GetValue(was)), b = SettingText(info.GetValue(now));
                if (a != b) changes.Add((name, a, b));
            }
            if (wasMask != nowMask) changes.Add(("Mask", wasMask, nowMask));
            return changes;
        }

        static string SettingText(object value) => value switch
        {
            bool b => b ? "On" : "Off",
            float f => f.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture),
            double d => d.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture),
            string t => string.IsNullOrEmpty(t) ? "none" : t,
            null => "none",
            _ => System.Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
        };

        /// <summary>The settings a result depends on, by the names the window shows them under (Matching, Smoothing, Output).</summary>
        internal static readonly (string Field, string Name)[] SettingNames =
        {
            ("Method", "Method"),
            ("AnchorDistance", "Anchor distance"),
            ("AnchorAutoMultiplier", "Anchor distance (Auto)"),
            ("VisibilityFiltering", "Occlusion check"),
            ("NNeighbors", "Neighbors (K)"),
            ("TCoef", "Diffusion time"),
            ("WeightAwareMatching", "Weight-aware matching"),
            ("WeightMatchThreshold", "Similarity threshold"),
            ("WeightMatchForeignPenalty", "Penalty multiplier"),
            ("WeightMatchPenalizedBones", "Penalized bones"),
            ("TransformMode", "Positions"),
            ("WeldVertices", "Weld split vertices"),
            ("WeldDistance", "Weld distance"),
            ("OutfitAsOneMesh", "Outfit as one mesh"),
            ("LegsSpread", "Matching pose"),
            ("LegSpreadDegrees", "Matching pose ▸ Spread angle"),
            ("SmoothIterations", "Spatial smoothing ▸ Passes"),
            ("SmoothStrength", "Spatial smoothing ▸ Strength"),
            ("DistanceSmoothEnabled", "Smooth far from the source"),
            ("DistanceSmoothRadius", "Smooth far from the source ▸ Full strength at"),
            ("DistanceSmoothStart", "Smooth far from the source ▸ Starts at"),
            ("DistanceSmoothIterations", "Smooth far from the source ▸ Passes"),
            ("DistanceSmoothFalloff", "Smooth far from the source ▸ Falloff"),
            ("DistanceAttenuationRadius", "Fade far from the source"),
            ("DistanceAttenuationFalloff", "Fade far from the source ▸ Falloff"),
            ("CenterSmoothAxis", "Center plane"),
            ("CenterSmoothFalloff", "Center plane ▸ Falloff"),
            ("SourceClampFactor", "Limit to"),
            ("CorrectPenetration", "Correct penetration"),
            ("PenetrationClearance", "Correct penetration ▸ Clearance"),
            ("PenetrationMode", "Correct penetration ▸ Mode"),
            ("RecalculateNormals", "Recalculate normals"),
            ("StripEmptyShapes", "Skip empty shapes"),
            ("EmptyThreshold", "Skip empty shapes ▸ Threshold"),
            ("OverrideExisting", "Replace existing shapes"),
        };

        /// <summary>The stamp, from its parts (a pure function: the tests call it).</summary>
        internal static string PreviewStampOf(ShapeTransferSettings settings, string basis, string mask, bool maskInvert, bool maskSkipMissing,
                                              bool withoutCorrection, IEnumerable<string> targetKeys)
        {
            var text = new System.Text.StringBuilder();
            foreach (var field in typeof(ShapeTransferSettings).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                text.Append(field.Name).Append('=').Append(System.Convert.ToString(field.GetValue(settings), System.Globalization.CultureInfo.InvariantCulture)).Append(';');
            text.Append("|basis=").Append(basis).Append("|mask=").Append(mask).Append(maskInvert).Append(maskSkipMissing)
                .Append("|without=").Append(withoutCorrection);
            foreach (string key in targetKeys) text.Append('|').Append(key);
            return text.ToString();
        }

        // The vertex-group file a mesh's mask comes from, by mesh version; a missing one is looked for again after 2 s
        // (a review: a mask painted later was missed, and the result stamped current without it).
        readonly Dictionary<string, (string Path, double At)> _maskFiles = new Dictionary<string, (string, double)>();

        /// <summary>The mask file of a target's mesh, by its edits and its save time (repainting the mask changes it).</summary>
        string MaskFileStamp(SkinnedMeshRenderer renderer)
        {
            Mesh mesh = renderer.sharedMesh;
            string meshKey = MeshStamp(mesh);
            double now = EditorApplication.timeSinceStartup;
            if (!_maskFiles.TryGetValue(meshKey, out var known) || (known.Path == "" && now - known.At > 2.0)
                || (known.Path != "" && AssetDatabase.LoadMainAssetAtPath(known.Path) == null))
            {
                known = (mesh != null ? VertexGroupAsset.Read(mesh).Path ?? "" : "", now);
                _maskFiles[meshKey] = known;
            }
            if (known.Path == "") return "no file";
            Object asset = AssetDatabase.LoadMainAssetAtPath(known.Path);
            string full = System.IO.Path.GetFullPath(known.Path);
            return $"{known.Path}:{(asset != null ? EditorUtility.GetDirtyCount(asset) : -1)}:{(System.IO.File.Exists(full) ? System.IO.File.GetLastWriteTimeUtc(full).Ticks : 0)}";
        }

        /// <summary>
        /// A target's shape for the picture: Current Mesh, its own shape of this name; Generated or Previous, the
        /// generation's (in the check's space, welded), with what Correct penetration moved. Null: none.
        /// </summary>
        BlendShapeOffsets ClothingShape(ViewMesh m, out string key, out ClothingState state)
        {
            Mesh mesh = m.Renderer != null ? m.Renderer.sharedMesh : null;
            m.CorrectionWelded = null;
            m.OriginWelded = null;
            m.DistanceWelded = null;
            m.SmoothWelded = null;
            BlendShapeOffsets Own(out ClothingState ownState, ClothingState whenOwn)
            {
                int own = mesh == null || string.IsNullOrEmpty(_viewShape) ? -1 : mesh.GetBlendShapeIndex(_viewShape);
                ownState = own >= 0 ? whenOwn : ClothingState.Plain;
                return own >= 0 ? BlendShapeOffsets.Read(mesh, own, MeshDataExtractor.MeshToWorld(m.Renderer, vertexTransformMode), m.Data.Weld) : null;
            }
            if (_viewTargets == 2)
            {
                key = "current|" + _viewShape;
                return Own(out state, ClothingState.Own);
            }
            Generation gen = GenShown;
            // Whether the generation is of the body drawn now is in the key (a review: an Active shapes change no longer
            // rebuilds every mesh, so a generation going out of date, or current again, must say so itself).
            bool current = gen != null && gen.SourceKey == _viewBodyKey;
            key = "gen|" + _viewTargets + "|" + (gen != null ? gen.GetHashCode() : 0) + "|" + _viewShape + "|" + current;
            state = ClothingState.NotGenerated;
            if (gen == null || !gen.Shapes.Contains(_viewShape) || !gen.ByTarget.TryGetValue(m.Renderer, out TargetPreview target)) return null;
            if (!current)
            {
                state = ClothingState.OutOfDate;
                return null;
            }
            if (target.KeptShapes.Contains(_viewShape))
            {
                // Its own shape as the mesh shows it: Apply writes onto that mesh and leaves this shape as it is (2026-11-20;
                // until then Apply went back to the mesh before the transfers, and the shape was read from there). A mesh
                // that does not show it (put back by hand since Generate) falls back to that earlier mesh.
                Mesh from = mesh != null && mesh.GetBlendShapeIndex(_viewShape) >= 0 ? mesh : target.StartMesh;
                int own = from == null ? -1 : from.GetBlendShapeIndex(_viewShape);
                state = ClothingState.Kept;
                return own >= 0 && mesh != null && from.vertexCount == mesh.vertexCount
                    ? BlendShapeOffsets.Read(from, own, MeshDataExtractor.MeshToWorld(m.Renderer, vertexTransformMode), m.Data.Weld) : null;
            }
            // How each vertex got its offset and its distance: the mesh's, the same for every shape.
            if (m.Data.Weld != null && target.Origin != null && target.Origin.Length == m.Data.Weld.OriginalToWelded.Length)
            {
                m.OriginWelded = new byte[m.Data.Weld.WeldedCount];
                m.DistanceWelded = target.Distance != null ? new float[m.OriginWelded.Length] : null;
                for (int w = 0; w < m.OriginWelded.Length; w++)
                {
                    int o = m.Data.Weld.WeldedToOriginal[w][0];
                    m.OriginWelded[w] = target.Origin[o];
                    if (m.DistanceWelded != null) m.DistanceWelded[w] = target.Distance[o];
                }
                m.AnchorDistance = target.AnchorDistance;
            }
            PreviewShape shape = target.Shapes.Find(x => x.Name == _viewShape);
            state = ClothingState.Plain;
            if (shape == null) return null;   // the generation gives this mesh nothing for this shape
            if (m.Data.Weld == null || shape.Deltas.Length != m.Data.Weld.OriginalToWelded.Length)
            {
                state = ClothingState.OutOfDate;
                return null;
            }
            state = ClothingState.Result;
            Matrix4x4 toSpace = MeshDataExtractor.MeshToWorld(m.Renderer, vertexTransformMode);
            var welded = new Vector3[m.Data.Weld.WeldedCount];
            for (int w = 0; w < welded.Length; w++) welded[w] = toSpace.MultiplyVector(shape.Deltas[m.Data.Weld.WeldedToOriginal[w][0]]);
            if (shape.Correction != null && shape.Correction.Length == shape.Deltas.Length)
            {
                m.CorrectionWelded = new Vector3[welded.Length];
                for (int w = 0; w < welded.Length; w++) m.CorrectionWelded[w] = toSpace.MultiplyVector(shape.Correction[m.Data.Weld.WeldedToOriginal[w][0]]);
                m.CorrectionFrame = shape.Weight > 0f ? shape.Weight : 100f;
            }
            if (shape.Smoothing != null)
            {
                m.SmoothWelded = new float[shape.Smoothing.Length][];
                for (int k = 0; k < shape.Smoothing.Length; k++)
                {
                    float[] split = shape.Smoothing[k];
                    if (split == null || split.Length != shape.Deltas.Length) continue;
                    var welded2 = new float[welded.Length];
                    for (int w = 0; w < welded2.Length; w++) welded2[w] = split[m.Data.Weld.WeldedToOriginal[w][0]];
                    m.SmoothWelded[k] = welded2;
                }
                m.CorrectionFrame = shape.Weight > 0f ? shape.Weight : 100f;
            }
            return new BlendShapeOffsets(new[] { shape.Weight > 0f ? shape.Weight : 100f }, new[] { welded });
        }

        // ── Opening and closing ──

        void EnableViewer()
        {
            _viewList = new FixedList(Prefs + "ViewListLimit2", 8) { Searchable = false, EmptyText = "No target is ticked in Meshes." };
            EditorApplication.update += CountTick;
        }

        void DisableViewer()
        {
            EditorApplication.update -= CountTick;
            _pane?.Dispose();
            _pane = null;
            foreach (ViewMesh m in _viewMeshes) DestroyCopy(m.Display);
            _viewMeshes.Clear();
            DestroyCopy(_bodyDisplay);
            DestroyCopy(_viewSolid);
            DestroyCopy(_viewSeeThrough);
            DestroyCopy(_viewBehind);
            DestroyCopy(_viewWireMaterial);
            _viewSolid = _viewSeeThrough = _viewBehind = _viewWireMaterial = null;
            _bodyDisplay = null;
            _viewBodyData = null;
            _viewBodyKey = _viewBodyBase = _viewBodyHeld = null;
            _countBody = null;
        }

        static void DestroyCopy(Object o)
        {
            if (o != null) DestroyImmediate(o);
        }

        // Open by default (2.1.0, eleventh round, the owner: "It should be open by default… It's a nearly immediate feedback").
        bool ViewerShown => position.width >= WideLayoutWidth || IsOpen("Viewer", true);

        // ── Keeping it current (on the layout event, so a pass never changes half-way) ──

        float ViewWeld => weldVertices ? Mathf.Max(weldDistance, 1e-6f) : 1e-6f;

        /// <summary>What a cached copy of a mesh depends on: its instance, vertices, shapes, readability and edits.</summary>
        static string MeshStamp(Mesh mesh) => mesh == null ? "none"
            : $"{mesh.GetInstanceID()}:{mesh.vertexCount}:{mesh.blendShapeCount}:{mesh.isReadable}:{EditorUtility.GetDirtyCount(mesh)}";

        /// <summary>The matrix of the window's Positions mode for a renderer (identity in Rest pose).</summary>
        string MatrixStamp(SkinnedMeshRenderer renderer) =>
            vertexTransformMode == VertexTransformMode.RestPose ? "rest" : MeshDataExtractor.MeshToWorld(renderer, vertexTransformMode).ToString("F5");

        /// <summary>
        /// The shape the viewer shows when none is picked: none before anything is generated (2.1.0, the owner: the first
        /// ticked shape "shows clipping and might confuse the user"), else the first shape the generation made.
        /// </summary>
        /// <summary>
        /// The body's offsets for a shape the Viewer shows: the source's own shape, or for an inverted shape the shape it
        /// inverts, as the way back from its weight to 0 (Transfer Inverted). Null when the source has neither.
        /// </summary>
        BlendShapeOffsets BodyShapeFor(Mesh sourceMesh, string name, WeldMap weld)
        {
            if (sourceMesh == null || string.IsNullOrEmpty(name)) return null;
            Matrix4x4 toSpace = MeshDataExtractor.MeshToWorld(_sourceRenderer, vertexTransformMode);
            int index = sourceMesh.GetBlendShapeIndex(name);
            if (index >= 0) return BlendShapeOffsets.Read(sourceMesh, index, toSpace, weld);
            string origin = InvertedOrigin(name);
            index = origin != null ? sourceMesh.GetBlendShapeIndex(origin) : -1;
            return index >= 0 ? BlendShapeOffsets.Read(sourceMesh, index, toSpace, weld)?.Inverted(InvertedWeight(origin)) : null;
        }

        /// <summary>A name the Viewer can show: a shape of the source, or an inverted shape's written name.</summary>
        bool IsViewable(Mesh sourceMesh, string name) =>
            sourceMesh != null && !string.IsNullOrEmpty(name) && (sourceMesh.GetBlendShapeIndex(name) >= 0 || InvertedOrigin(name) != null);

        string DefaultViewShape()
        {
            Mesh mesh = _sourceRenderer != null ? _sourceRenderer.sharedMesh : null;
            if (mesh == null || mesh.blendShapeCount == 0 || _generated == null) return "";
            foreach (string name in _shapeNames) if (_generated.Shapes.Contains(name) && mesh.GetBlendShapeIndex(name) >= 0) return name;
            foreach (string name in _shapeNames) if (_generated.Shapes.Contains(name + InvertedSuffix) && IsViewable(mesh, name + InvertedSuffix)) return name + InvertedSuffix;
            foreach (string name in _shapeNames) if (_tickedShapes.Contains(name) && !IsHeld(name)) return name;
            // With nothing ticked, the first shape that is neither active nor a shrink key (a shrink key would show the body pulled in).
            for (int i = 0; i < mesh.blendShapeCount; i++)
                if (!IsHeld(mesh.GetBlendShapeName(i)) && !IsShrinkKey(mesh.GetBlendShapeName(i))) return mesh.GetBlendShapeName(i);
            return mesh.GetBlendShapeName(0);
        }

        void SyncViewer()
        {
            Mesh sourceMesh = _sourceRenderer != null ? _sourceRenderer.sharedMesh : null;
            if (sourceMesh == null)
            {
                _viewProblem = "Pick the source renderer in Meshes.";
                _viewBodyData = null;
                _viewBodyKey = _viewBodyBase = _viewBodyHeld = null;
                return;
            }
            // None stays none until a generation exists; a name the source lacks goes back to the default.
            if (!string.IsNullOrEmpty(_viewShape) && !IsViewable(sourceMesh, _viewShape)) _viewShape = DefaultViewShape();
            if (string.IsNullOrEmpty(_viewShape) && _generated != null && !_viewShapeNone) _viewShape = DefaultViewShape();
            // A generation the window does not have (none yet, or a script reload emptied them): the meshes as they are.
            if (_viewTargets == 1 && _previous == null) _viewTargets = _generated != null ? 0 : 2;
            if (_viewTargets == 0 && _generated == null) _viewTargets = 2;

            // The body: rebuilt when the source, its mesh, the space or the weld change; a new shape only moves it.
            // 2.1.0: the held shapes are part of the key (the body is measured with them, as the transfer measures it); while
            // a held weight's slider is dragged the body waits for the release, as a rebuild takes a moment.
            // 2.1.0: an active weight alone (the owner: "it stalls for a second whenever you change the value") moves the body
            // and keeps its weld and bones; the targets' rows touch only their own meshes (they were part of the body's key,
            // so one target weight rebuilt every mesh: 4.3 s on a 13-mesh avatar of 275,000 vertices).
            string baseKey = BodyKey();
            string heldKey = SourceHeldKey();
            bool waiting = _viewBodyData != null && GUIUtility.hotControl != 0;
            if (!waiting && _viewBodyData != null && baseKey == _viewBodyBase && heldKey != _viewBodyHeld)
            {
                _viewBodyHeld = heldKey;
                _viewBodyData = _viewBodyData.WithRest(ClippingMesh.WeldedRest(_sourceRenderer, vertexTransformMode, _viewBodyData.Weld, HeldForViewer()));
                _bodyBounds = BodyBounds(_viewBodyData);
                foreach (ViewMesh m in _viewMeshes)
                {
                    m.Result = m.AtZero = null;
                    m.OffBody = m.Data != null && OffBody(m.Data);
                }
                _viewDirty = true;
                _countBody = null;
                ResetCounts();
            }
            if (baseKey != _viewBodyBase && (_viewBodyData == null || GUIUtility.hotControl == 0))
            {
                _viewBodyBase = baseKey;
                _viewBodyHeld = heldKey;
                _viewBodyData = ClippingBody.From(_sourceRenderer, vertexTransformMode, ViewWeld, _viewShape, out _viewProblem, HeldForViewer());
                _viewShapeShown = _viewShape;
                _bodySplitTriangles = _viewBodyData != null ? sourceMesh.triangles : null;
                if (_viewBodyData != null) _bodyBounds = BodyBounds(_viewBodyData);
                DestroyCopy(_bodyDisplay);
                _bodyDisplay = null;
                foreach (ViewMesh m in _viewMeshes) m.Key = null;   // their bones are named in the body's terms
                _viewDirty = true;
                _countBody = null;
                _framePending = true;
                ResetCounts();
            }
            // What a generation's key is compared with: the body as it is drawn (the targets' rows included).
            if (baseKey == _viewBodyBase && heldKey == _viewBodyHeld) _viewBodyKey = baseKey == "none" ? baseKey : baseKey + "|" + HeldKey();
            if (_viewBodyData == null) return;
            if (_viewShapeShown != _viewShape)
            {
                _viewShapeShown = _viewShape;
                _viewBodyData.SetShape(BodyShapeFor(sourceMesh, _viewShape, _viewBodyData.Weld));
                foreach (ViewMesh m in _viewMeshes) m.ClothingKey = null;   // below: the shape of the new name
                _viewDirty = true;
            }

            // The ticked targets, in the Meshes list's order.
            List<TargetInfo> enabled = EnabledTargets();
            var keep = new HashSet<SkinnedMeshRenderer>();
            foreach (TargetInfo t in enabled) keep.Add(t.Renderer);
            for (int i = _viewMeshes.Count - 1; i >= 0; i--)
                if (!keep.Contains(_viewMeshes[i].Renderer))
                {
                    DestroyCopy(_viewMeshes[i].Display);
                    _viewColours.Remove(_viewMeshes[i].Renderer);
                    _viewMeshes.RemoveAt(i);
                    _viewDirty = true;
                }
            var ordered = new List<ViewMesh>();
            List<TargetShapeActivation> targetRows = TargetsForRequest();
            HashSet<string> transferredNames = TransferredNames();
            foreach (TargetInfo t in enabled)
            {
                ViewMesh m = _viewMeshes.Find(v => v.Renderer == t.Renderer);
                if (m == null)
                {
                    m = new ViewMesh { Renderer = t.Renderer };
                    _viewDirty = true;
                }
                Mesh mesh = t.Renderer.sharedMesh;
                // 2.1.0: measured with its active shapes on, as the transfer measures it (a name the transfer writes stays at 0).
                // The names the run writes onto this mesh, as the service counts them (a review): with Replace existing
                // shapes off, a name the start mesh has is kept, not written, so it may be on.
                var written = transferredNames;
                if (!overrideExistingBlendshapes)
                {
                    Mesh start = StartMeshOf(t.Renderer);
                    written = new HashSet<string>(transferredNames);
                    for (int s = 0; start != null && s < start.blendShapeCount; s++) written.Remove(start.GetBlendShapeName(s));
                }
                List<BlendShapeActivation> active = ActiveShapes.Target(t.Renderer, targetRows, written, byName: DropShrinkByName);
                // Its bones are named in the body's terms: a new body (not a new active weight) builds it again.
                // The body as built (a review: while a drag holds the body back, a new base key rebuilt every mesh against it).
                string topo = $"{MeshStamp(mesh)}|{MatrixStamp(t.Renderer)}|{_viewBodyBase}";
                string key = topo + "|" + ActiveShapes.Describe(active);
                if (m.Key != key && m.Data != null && m.Topo == topo)
                {
                    // 2.1.0: only its active shapes changed: the same weld and bones at the new positions.
                    m.Key = key;
                    m.Data = m.Data.WithRest(ClippingMesh.WeldedRest(t.Renderer, vertexTransformMode, m.Data.Weld, active));
                    m.ClothingKey = null;
                    m.Result = m.AtZero = null;
                    m.OffBody = OffBody(m.Data);
                    _viewDirty = true;
                    ResetCounts();
                }
                if (m.Key != key)
                {
                    m.Key = key;
                    m.Topo = topo;
                    m.Data = ClippingMesh.From(t.Renderer, vertexTransformMode, ViewWeld, _viewBodyData, null, out m.Problem, active);
                    m.HasShape = false;
                    m.ClothingKey = null;
                    m.SplitTriangles = m.Data != null ? mesh.triangles : null;
                    m.Result = m.AtZero = null;
                    m.Positions = null;
                    m.OffBody = m.Data != null && OffBody(m.Data);
                    DestroyCopy(m.Display);
                    m.Display = null;
                    _viewDirty = true;
                    ResetCounts();
                }
                ordered.Add(m);
            }
            _viewMeshes.Clear();
            _viewMeshes.AddRange(ordered);

            // The result is computed only on Compute or Update (2.0.108, the owner: "make it clear to the user when it
            // generates"): opening the viewer, a setting or another shape never starts a run.
            // Each mesh's shape: before, its own; for the result, the preview's. Clipping at 0 stays (it has no shape).
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Data == null) continue;
                BlendShapeOffsets shape = ClothingShape(m, out string clothingKey, out ClothingState state);
                if (clothingKey == m.ClothingKey) continue;
                m.ClothingKey = clothingKey;
                m.Data = m.Data.WithShape(shape);
                m.HasShape = shape != null;
                m.Clothing = state;
                m.Result = null;
                _viewDirty = true;
            }

            bool dragging = GUIUtility.hotControl != 0;
            // Moved without a check counts too (a review: a drag back to the checked weight left the mid-drag positions).
            bool weightMoved = !Mathf.Approximately(_checkedWeight, _viewWeight) || !Mathf.Approximately(_movedWeight, _checkedWeight);
            if (_viewDirty || (weightMoved && !(dragging && _viewMs > LiveCheckMs))) RunViewerChecks();
            else if (weightMoved && !Mathf.Approximately(_movedWeight, _viewWeight)) MoveViewerMeshes();
        }

        /// <summary>The body's box, grown by the on-body margin (a mesh whose box misses it is not checked).</summary>
        static Bounds BodyBounds(ClippingBody body)
        {
            var box = new Bounds(body.Rest.Length > 0 ? body.Rest[0] : Vector3.zero, Vector3.zero);
            foreach (Vector3 p in body.Rest) box.Encapsulate(p);
            box.Expand(OnBodyMargin * 2f);
            return box;
        }

        /// <summary>
        /// Not on the body: its box misses the body's (grown by 5 cm). In Rest pose an optimiser's merged mesh can lie in a
        /// space of its own.
        /// </summary>
        bool OffBody(ClippingMesh data)
        {
            var box = new Bounds(data.Rest.Length > 0 ? data.Rest[0] : Vector3.zero, Vector3.zero);
            foreach (Vector3 p in data.Rest) box.Encapsulate(p);
            return !box.Intersects(_bodyBounds);
        }

        void RunViewerChecks()
        {
            var watch = Stopwatch.StartNew();
            ClippingBody body = _viewBodyData;
            // Clipping with the shape at 0 does not depend on the shape: once per mesh.
            bool zeroNeeded = false;
            foreach (ViewMesh m in _viewMeshes) zeroNeeded |= m.Data != null && !m.OffBody && m.AtZero == null;
            if (zeroNeeded)
            {
                body.SetWeight(0f, force: true);
                foreach (ViewMesh m in _viewMeshes)
                {
                    if (m.Data == null || m.OffBody || m.AtZero != null) continue;
                    Vector3[] scratch = null;
                    m.AtZero = ClippingCheck.Run(body, m.Data, 0f, ref scratch);
                }
            }
            double t0 = watch.Elapsed.TotalMilliseconds;
            body.SetWeight(_viewWeight, force: true);
            double t1 = watch.Elapsed.TotalMilliseconds;
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Data == null) continue;
                if (m.OffBody)
                {
                    // Not on the body: no check, only drawn where it is.
                    m.Positions ??= new Vector3[m.Data.VertexCount];
                    if (m.Data.OwnShape != null) m.Data.OwnShape.Apply(m.Data.Rest, _viewWeight, m.Positions);
                    else System.Array.Copy(m.Data.Rest, m.Positions, m.Positions.Length);
                    m.Result = null;
                    continue;
                }
                // 2.1.0: a mesh whose inputs are as at its last check keeps its result (one target's active weight
                // rechecks that mesh only).
                if (m.Result != null && m.CheckedBody == body && m.CheckedData == m.Data && m.CheckedWeight == _viewWeight
                    && m.CheckedShape == _viewShapeShown) continue;
                // Nothing moves (no shape on show, the default before Generate, or the weight at 0): the check at 0 is
                // the answer, so it is not run twice.
                if (m.AtZero != null && (_viewWeight == 0f || (body.Shape == null && m.Data.OwnShape == null)))
                {
                    if (m.Positions == null || m.Positions.Length != m.Data.VertexCount) m.Positions = new Vector3[m.Data.VertexCount];
                    System.Array.Copy(m.Data.Rest, m.Positions, m.Positions.Length);
                    m.Result = new ClippingResult
                    {
                        Inside = m.AtZero.Inside, Depth = m.AtZero.Depth, Areas = m.AtZero.Areas, InsideCount = m.AtZero.InsideCount,
                        Deepest = m.AtZero.Deepest, Milliseconds = 0,
                    };
                }
                else m.Result = ClippingCheck.Run(body, m.Data, _viewWeight, ref m.Positions);
                ClippingCheck.MarkInsideAtZero(m.Result, m.AtZero);
                m.CheckedBody = body;
                m.CheckedData = m.Data;
                m.CheckedWeight = _viewWeight;
                m.CheckedShape = _viewShapeShown;
            }
            double t2 = watch.Elapsed.TotalMilliseconds;
            _bodyMoved = null;
            UpdateViewStats();
            UpdateViewDisplays();
            _viewTimes = $"zero {t0:0} ms, body {t1 - t0:0} ms, checks {t2 - t1:0} ms, drawn {watch.Elapsed.TotalMilliseconds - t2:0} ms";
            _checkedWeight = _movedWeight = _viewWeight;
            _viewDirty = false;
            _viewMs = watch.Elapsed.TotalMilliseconds;
            // The Shape list's count for the generation on show: the meshes it makes clip at 100 (by the Clipping Without the Shape switch).
            Generation shownGen = GenShown;
            if (shownGen != null && shownGen.Shapes.Contains(_viewShape) && shownGen.SourceKey == _viewBodyKey && Mathf.Approximately(_viewWeight, 100f))
            {
                // Only the meshes the generation made (a review: meshes ticked since were counted too).
                int clipping = 0;
                foreach (ViewMesh m in _viewMeshes)
                    if (!m.OffBody && m.Count > 0 && shownGen.Targets.Contains(m.Renderer)
                        && (m.Clothing == ClothingState.Result || m.Clothing == ClothingState.Kept)) clipping++;
                shownGen.ClippingMeshes[_viewShape + "|" + _viewOriginal] = clipping;
            }
        }

        /// <summary>
        /// While the slider is dragged and a check is slow: the meshes move to the weight (one multiply-add a vertex) and
        /// keep the last check's colours; the check runs on release.
        /// </summary>
        void MoveViewerMeshes()
        {
            ClippingBody body = _viewBodyData;
            _bodyMoved ??= new Vector3[body.VertexCount];
            if (body.Shape != null) body.Shape.Apply(body.Rest, _viewWeight, _bodyMoved);
            else System.Array.Copy(body.Rest, _bodyMoved, _bodyMoved.Length);
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Data == null || m.Positions == null) continue;
                if (m.Data.OwnShape != null) m.Data.OwnShape.Apply(m.Data.Rest, _viewWeight, m.Positions);
                m.CheckedBody = null;   // its positions no longer match its last check
            }
            UpdateViewDisplays();
            _movedWeight = _viewWeight;
        }

        void UpdateViewStats()
        {
            _focusText = null;   // the areas are rebuilt: the line under the picture names none of them now
            foreach (ViewMesh m in _viewMeshes)
            {
                m.Count = 0;
                m.Deepest = 0f;
                m.Areas.Clear();
                if (m.Result == null) continue;
                for (int v = 0; v < m.Result.Inside.Length; v++)
                    if (m.Result.Counts(v, _viewOriginal))
                    {
                        m.Count++;
                        m.Deepest = Mathf.Max(m.Deepest, m.Result.Depth[v]);
                    }
                foreach (ClippingResult.Area area in m.Result.Areas)
                    foreach (int v in area.Vertices)
                        if (m.Result.Counts(v, _viewOriginal))
                        {
                            m.Areas.Add(area);
                            break;
                        }
                if (m.NextArea >= m.Areas.Count) m.NextArea = 0;
                // A colour once it clips, kept while it stays ticked: the colour fewest meshes have.
                if (m.Count > 0 && !_viewColours.ContainsKey(m.Renderer))
                {
                    var uses = new int[PreviewPalette.Count];
                    foreach (int used in _viewColours.Values) uses[used]++;
                    int colour = 0;
                    for (int c = 1; c < uses.Length; c++) if (uses[c] < uses[colour]) colour = c;
                    _viewColours[m.Renderer] = colour;
                }
                m.Colour = _viewColours.TryGetValue(m.Renderer, out int kept) ? kept : -1;
            }
            // The list: the meshes that clip first, the most first; the rest in the Meshes list's order. Sorted only
            // after a check, so the rows stay still while the slider is held.
            _viewOrder.Clear();
            for (int i = 0; i < _viewMeshes.Count; i++) _viewOrder.Add(i);
            _viewOrder.Sort((x, y) =>
            {
                // Away from the source mesh last; then the meshes that clip, the most first; then the Meshes list's order.
                int away = _viewMeshes[x].OffBody.CompareTo(_viewMeshes[y].OffBody);
                if (away != 0) return away;
                int c = _viewMeshes[y].Count.CompareTo(_viewMeshes[x].Count);
                return c != 0 ? c : x.CompareTo(y);
            });
            if (_viewList != null) _viewList.Searchable = _viewMeshes.Count > 8;
        }

        // ── The meshes drawn ──

        void UpdateViewDisplays()
        {
            ClippingBody body = _viewBodyData;
            Vector3[] bodyNow = _bodyMoved ?? body.Positions;
            // The heatmap's top: the largest displacement on show (1 mm while nothing moves).
            float top = 0f;
            int mode = ViewColourNow;
            bool correction = mode == ColCorrection, smoothing = mode == ColSmoothing;
            int step = Mathf.Clamp(_viewSmoothStep, 0, SmoothingSteps.Count - 1);
            if (mode == ColDisplacement)
                for (int i = 0; i < body.VertexCount; i++) top = Mathf.Max(top, (bodyNow[i] - body.Rest[i]).magnitude);
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Positions == null || m.OffBody) continue;
                float f = _viewWeight / m.CorrectionFrame;
                if (mode == ColDisplacement)
                    for (int i = 0; i < m.Positions.Length; i++) top = Mathf.Max(top, (m.Positions[i] - m.Data.Rest[i]).magnitude);
                else if (correction && m.CorrectionWelded != null)
                    foreach (Vector3 c in m.CorrectionWelded) top = Mathf.Max(top, c.magnitude * f);
                else if (smoothing && m.SmoothWelded != null && m.SmoothWelded[step] != null)
                    foreach (float s in m.SmoothWelded[step]) top = Mathf.Max(top, s * f);
            }
            _heatTop = top > 0f ? top : 0.001f;
            bool heat = mode != ColClipping;

            _bodyDisplay = Display(_bodyDisplay, "Bavi Viewer Body", body.Weld, bodyNow, _bodySplitTriangles,
                w => mode == ColDisplacement ? Heat(bodyNow[w] - body.Rest[w], PreviewPalette.BodyGrey) : PreviewPalette.BodyGrey, null,
                _viewWire ? Edges(_bodySplitTriangles, body.Weld) : null);
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Data == null || m.Positions == null) continue;
                ViewMesh mesh = m;
                Color32 own = m.Colour >= 0 ? PreviewPalette.Mesh(m.Colour) : (Color32)PreviewPalette.ClothingGrey;
                System.Func<int, bool> clips = w => mesh.Result != null && mesh.Result.Counts(w, _viewOriginal);
                float scale = _viewWeight / mesh.CorrectionFrame;
                float[] smoothed = smoothing && mesh.SmoothWelded != null ? mesh.SmoothWelded[step] : null;
                m.Display = Display(m.Display, "Bavi Viewer " + m.Renderer.name, m.Data.Weld, m.Positions, m.SplitTriangles,
                    w => mode switch
                    {
                        ColCorrection => mesh.CorrectionWelded != null ? Heat(mesh.CorrectionWelded[w] * scale, PreviewPalette.ClothingGrey) : PreviewPalette.ClothingGrey,
                        ColDisplacement => Heat(mesh.Positions[w] - mesh.Data.Rest[w], PreviewPalette.ClothingGrey),
                        ColSmoothing => smoothed != null ? HeatOf(smoothed[w] * scale, PreviewPalette.ClothingGrey) : PreviewPalette.ClothingGrey,
                        ColOrigin => mesh.OriginWelded != null ? OriginColour(mesh.OriginWelded[w]) : PreviewPalette.ClothingGrey,
                        ColDistance => mesh.DistanceWelded != null ? DistanceColour(mesh.DistanceWelded[w], mesh.AnchorDistance) : PreviewPalette.ClothingGrey,
                        _ => clips(w) ? own : PreviewPalette.ClothingGrey,
                    },
                    heat ? null : clips, _viewWire ? Edges(m.SplitTriangles, m.Data.Weld) : null);
            }
        }

        /// <summary>
        /// A displacement's colour: the Mesh Editor's ramp; exactly 0 in the mesh's grey (a review: 0 as black made the
        /// avatar a silhouette, where Simple Shape Transfer's viewer draws it grey).
        /// </summary>
        Color32 Heat(Vector3 offset, Color32 grey) => HeatOf(offset.magnitude, grey);

        Color32 HeatOf(float d, Color32 grey) => d <= 1e-7f ? grey : (Color32)HeatRamp.Of(d, _heatTop, log: true);

        static Color32 OriginColour(byte origin) => (OffsetOrigin)origin switch
        {
            OffsetOrigin.CopiedWeightAware => CopiedWeightColour,
            OffsetOrigin.FilledTooFar => TooFarColour,
            OffsetOrigin.FilledHidden => HiddenColour,
            OffsetOrigin.FilledWeightAware => WeightFilledColour,
            OffsetOrigin.NoAnchor => NoAnchorColour,
            OffsetOrigin.KeptMask => KeptMaskColour,
            _ => CopiedColour,
        };

        /// <summary>Distance to source: the ramp from 0 to the anchor distance; past it (filled in), Anchor distance's teal.</summary>
        static Color32 DistanceColour(float d, float anchor)
        {
            if (anchor <= 0f) return PreviewPalette.ClothingGrey;
            if (d > anchor) return TooFarColour;
            return HeatRamp.At(HeatRamp.FirstShade + (1f - HeatRamp.FirstShade) * Mathf.Clamp01(d / anchor));
        }

        // 2.1.0, thirteenth round: the drawn copy and its edges are shared with Weight Transfer's viewer (PreviewMeshes).
        static Mesh Display(Mesh display, string name, WeldMap weld, Vector3[] welded, int[] splitTriangles,
            System.Func<int, Color32> colour, System.Func<int, bool> marked, int[] lines)
            => PreviewMeshes.Display(display, name, weld, welded, splitTriangles, colour, marked, lines);

        /// <summary>A mesh's edges (<see cref="PreviewMeshes.Edges"/>).</summary>
        internal static int[] Edges(int[] splitTriangles, WeldMap weld) => PreviewMeshes.Edges(splitTriangles, weld);

        /// <summary>
        /// The picture's turn. In Rest pose the meshes are in their own space, which an import may have lying down (a
        /// Z-up FBX); the source renderer's rotation stands them up, as Simple Shape Transfer's viewer does. The other modes
        /// are in the scene's space already. The check never sees this turn.
        /// </summary>
        Matrix4x4 ViewModel => vertexTransformMode == VertexTransformMode.RestPose && _sourceRenderer != null
            ? Matrix4x4.Rotate(_sourceRenderer.transform.rotation) : Matrix4x4.identity;

        void RenderViewer(PreviewRenderUtility view)
        {
            if (_viewSolid == null)
            {
                _viewSolid = PreviewMaterials.Solid();
                _viewSeeThrough = PreviewMaterials.SeeThrough(0.28f);
                _viewBehind = PreviewMaterials.Behind(0.4f);
                _viewWireMaterial = PreviewMaterials.Wire(new Color(0.08f, 0.08f, 0.08f, 0.22f));
            }
            Matrix4x4 model = ViewModel;
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Hidden || m.Display == null) continue;
                view.DrawMesh(m.Display, model, _viewSolid, 0);
                if (_viewThrough && ViewColourNow == ColClipping && m.Display.subMeshCount > 1 && m.Display.GetIndexCount(1) > 0) view.DrawMesh(m.Display, model, _viewBehind, 1);
                if (_viewWire && m.Display.subMeshCount > 2) view.DrawMesh(m.Display, model, _viewWireMaterial, 2);
            }
            if (_bodyDisplay != null && _viewSourceLook != 2) view.DrawMesh(_bodyDisplay, model, _viewSourceLook == 1 ? _viewSolid : _viewSeeThrough, 0);
            // The body's edges only while it is solid: see-through, its far side's edges would show through it.
            if (_viewWire && _bodyDisplay != null && _viewSourceLook == 1 && _bodyDisplay.subMeshCount > 2) view.DrawMesh(_bodyDisplay, model, _viewWireMaterial, 2);
        }

        /// <summary>
        /// Over the picture (2.0.108, the owner: the rings were "a giant obnoxious circle"): a small dot in its mesh's colour
        /// on each clipping area too small on screen to see by its colour (the largest few of each mesh), and a thin outline
        /// round the area Show Next or Next Area framed, fading after a moment.
        /// </summary>
        void DrawMarkers(Rect picture)
        {
            if (ViewColourNow != ColClipping || Event.current.type != EventType.Repaint) return;
            Matrix4x4 model = ViewModel;
            GUI.BeginClip(picture);
            var local = new Rect(0f, 0f, picture.width, picture.height);
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Hidden || m.Colour < 0) continue;
                Color colour = PreviewPalette.Mesh(m.Colour);
                for (int a = 0; a < m.Areas.Count && a < MostRings; a++)
                {
                    ClippingResult.Area area = m.Areas[a];
                    if (!_pane.WorldToGui(local, model.MultiplyPoint3x4(area.Centre), out Vector2 at, out float perMetre)) continue;
                    if (area.Radius * perMetre >= DotBelowPixels) continue;
                    GUI.DrawTexture(new Rect(at.x - 5f, at.y - 5f, 10f, 10f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                        new Color(0.05f, 0.05f, 0.05f, 0.9f), 0f, 5f);
                    GUI.DrawTexture(new Rect(at.x - 4f, at.y - 4f, 8f, 8f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, colour, 0f, 4f);
                }
            }
            DrawFocusOutline(local, model);
            GUI.EndClip();
        }

        /// <summary>The framed area's outline (its vertices' hull on screen), solid for a second, then fading.</summary>
        void DrawFocusOutline(Rect local, Matrix4x4 model)
        {
            double age = EditorApplication.timeSinceStartup - _focusAt;
            if (_focusMesh == null || _focusMesh.Hidden || _focusMesh.Positions == null || age > FocusSeconds) return;
            var points = new List<Vector2>();
            foreach (int v in _focusArea.Vertices)
                if (v < _focusMesh.Positions.Length && _pane.WorldToGui(local, model.MultiplyPoint3x4(_focusMesh.Positions[v]), out Vector2 at, out _))
                    points.Add(at);
            List<Vector2> hull = Hull(points);
            if (hull.Count < 2) return;
            // Grown by 4 px from its centre, so the line lies round the area, not on it.
            Vector2 centre = Vector2.zero;
            foreach (Vector2 p in hull) centre += p;
            centre /= hull.Count;
            var line = new Vector3[hull.Count + 1];
            for (int i = 0; i <= hull.Count; i++)
            {
                Vector2 p = hull[i % hull.Count];
                Vector2 away = p - centre;
                line[i] = p + (away.sqrMagnitude > 0f ? away.normalized * 4f : Vector2.zero);
            }
            float alpha = age < FocusSeconds * 0.5 ? 1f : (float)(1.0 - (age - FocusSeconds * 0.5) / (FocusSeconds * 0.5));
            Color keep = Handles.color;
            Handles.color = new Color(1f, 1f, 1f, 0.9f * alpha);
            Handles.DrawAAPolyLine(2f, line);
            Handles.color = keep;
            Repaint();   // until it has faded
        }

        /// <summary>The convex hull of points on screen (<see cref="PreviewPane.Hull"/>, shared with Weight Transfer's viewer).</summary>
        internal static List<Vector2> Hull(List<Vector2> points) => PreviewPane.Hull(points);

        /// <summary>Frames an area and outlines it for a moment (Show Next, Next Area).</summary>
        void FocusArea(ViewMesh mesh, ClippingResult.Area area)
        {
            _pane?.Focus(ViewModel.MultiplyPoint3x4(area.Centre), area.Radius);
            _focusMesh = mesh;
            _focusArea = area;
            _focusAt = EditorApplication.timeSinceStartup;
        }

        IEnumerable<ViewMesh> OnBodyMeshes()
        {
            foreach (ViewMesh m in _viewMeshes) if (!m.OffBody) yield return m;
        }

        void FrameViewer()
        {
            if (_pane == null || _viewBodyData == null) return;
            Matrix4x4 model = ViewModel;
            Vector3[] body = _bodyMoved ?? _viewBodyData.Positions;
            var bounds = new Bounds(model.MultiplyPoint3x4(body.Length > 0 ? body[0] : Vector3.zero), Vector3.zero);
            foreach (Vector3 p in body) bounds.Encapsulate(model.MultiplyPoint3x4(p));
            foreach (ViewMesh m in OnBodyMeshes())
                if (!m.Hidden && m.Positions != null)
                    foreach (Vector3 p in m.Positions) bounds.Encapsulate(model.MultiplyPoint3x4(p));
            _pane.Frame(bounds);
        }

        void FrameMesh(ViewMesh m)
        {
            if (_pane == null || m.Positions == null || m.Positions.Length == 0) return;
            Matrix4x4 model = ViewModel;
            var bounds = new Bounds(model.MultiplyPoint3x4(m.Positions[0]), Vector3.zero);
            foreach (Vector3 p in m.Positions) bounds.Encapsulate(model.MultiplyPoint3x4(p));
            _pane.Focus(bounds.center, bounds.extents.magnitude * 0.5f);
        }

        /// <summary>Every visible clipping area of every mesh, deepest first.</summary>
        List<(ViewMesh mesh, ClippingResult.Area area)> AllAreas()
        {
            var all = new List<(ViewMesh, ClippingResult.Area)>();
            foreach (ViewMesh m in _viewMeshes)
                if (!m.Hidden)
                    foreach (ClippingResult.Area a in m.Areas) all.Add((m, a));
            all.Sort((x, y) => y.Item2.Depth.CompareTo(x.Item2.Depth));
            return all;
        }

        // ── Drawing the card ──

        string ViewerCount()
        {
            if (_viewBodyData == null || _viewMeshes.Count == 0) return null;
            int clipping = 0, on = 0;
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.OffBody || m.Data == null) continue;
                on++;
                if (m.Count > 0) clipping++;
            }
            int away = 0;
            foreach (ViewMesh m in _viewMeshes) if (m.OffBody) away++;
            return $"{clipping} of {on} {(on == 1 ? "mesh clips" : "meshes clip")}" + (away > 0 ? $" · {away} away from the source mesh" : "");
        }

        /// <summary>The narrow window's card, under the Result heading after Output (it shows a result).</summary>
        void DrawViewerCard()
        {
            bool open = Begin("Viewer", true, ViewerTitle, null);   // no counts in headers (2.1.0, eleventh round)
            // A square picture in the card, 320 to 480 px.
            if (open) DrawViewerBody(Mathf.Clamp(position.width - 40f, 320f, 480f));
            BaviGui.EndSection(open);
        }

        /// <summary>The wide window's pane at the right of the cards: the card, the picture taking the height left.</summary>
        void DrawViewerPane(Rect area)
        {
            GUILayout.BeginArea(area);
            _viewScroll = EditorGUILayout.BeginScrollView(_viewScroll);
            EditorGUILayout.BeginVertical(OuterStyle);
            BaviGui.BeginFixedSection(ViewerTitle);   // no counts in headers (2.1.0, eleventh round)
            // What is under and over the picture, as drawn: the rows (a line under Target Meshes when it says something),
            // the Show strip, the scale row in Displacement and Correction, the line under the picture, the divider and the
            // list, the card's header and margins.
            bool line = (_viewTargets == 1 && _previous != null) || (_viewTargets == 0 && _generated != null && !IsCurrent(_generated));
            float rows = (4 + (line ? 1f : 0f) + (ViewColourNow != ColClipping ? 1.5f : 0f)) * BaviGui.RowHeight + (StripTwoLines(true) ? 2f * StripHeight : StripHeight);
            float list = (_viewList != null ? _viewList.Limit : 8f * BaviGui.RowHeight) + DividerHeight + 4f + (_viewList != null && _viewList.Searchable ? BaviGui.RowHeight : 0f);
            DrawViewerBody(Mathf.Max(200f, area.height - rows - list - 24f - 46f), inPane: true);
            BaviGui.EndSection(true);
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        bool AnyOffBody()
        {
            foreach (ViewMesh m in _viewMeshes) if (m.OffBody) return true;
            return false;
        }

        void DrawViewerBody(float pictureHeight, bool inPane = false)
        {
            float labelWidth = EditorGUIUtility.labelWidth;
            bool hasShape = _sourceRenderer != null && _sourceRenderer.sharedMesh != null && !string.IsNullOrEmpty(_viewShape);
            bool anyShape = _sourceRenderer != null && _sourceRenderer.sharedMesh != null && _sourceRenderer.sharedMesh.blendShapeCount > 0;

            // Shape (the name alone: the counts are in the open menu)
            RowCutter row = BaviGui.LabelRow(ViewShapeContent, labelWidth);
            using (new EditorGUI.DisabledScope(_viewBodyData == null || !anyShape))
            {
                string shown = hasShape ? _viewShape : anyShape ? NoneShapeContent.text : "No blendshape on the source mesh";
                Rect r = BaviGui.Middle(row.Rest, BaviGui.LineHeight);
                if (EditorGUI.DropdownButton(r, new GUIContent(BaviGui.Ellipsize(shown, EditorStyles.popup, r.width - 18f), ViewShapeContent.tooltip),
                        FocusType.Keyboard, EditorStyles.popup))
                    ShowViewShapeMenu();
            }
            // Weight
            row = BaviGui.LabelRow(ViewWeightContent, labelWidth);
            using (new EditorGUI.DisabledScope(_viewBodyData == null || !hasShape))
            {
                EditorGUI.BeginChangeCheck();
                // Ends where the mouse is let go (2.1.0: a quick slide to 100 stopped short, ReleaseSlider).
                float weight = _viewWeightSlider.Draw(BaviGui.Middle(row.Rest, BaviGui.LineHeight), _viewWeight, 0f, 100f);
                if (EditorGUI.EndChangeCheck()) _viewWeight = weight;
                // Released with the check still behind (the slider moved the meshes only): one more pass runs it.
                if (_viewBodyData != null && hasShape && GUIUtility.hotControl == 0 && !Mathf.Approximately(_checkedWeight, _viewWeight))
                    Repaint();
            }
            // Target Meshes: Generated, Previous, Current Mesh (always three, a greyed one says why)
            row = BaviGui.LabelRow(ViewTargetsContent, labelWidth);
            bool previousHasShape = _previous != null && _previous.Shapes.Contains(_viewShape);
            var targetItems = new[]
            {
                new GUIContent(ViewTargetsItems[0].text, _generated == null ? "Nothing generated yet. Click Generate at the bottom of the window." : ViewTargetsItems[0].tooltip),
                new GUIContent(ViewTargetsItems[1].text, _previous == null ? "Previous becomes available after running Generate a second time."
                    : !previousHasShape ? $"Previous does not contain {_viewShape} because it was not ticked in that generation." : ViewTargetsItems[1].tooltip),
                ViewTargetsItems[2],
            };
            int targetsMode = BaviGui.Segments(row.Rest, _viewTargets, targetItems, new[] { _generated != null, _previous != null, true });
            if (targetsMode != _viewTargets)
            {
                _viewTargets = targetsMode;
                _viewDirty = true;
            }
            DrawGenerationLine(labelWidth);
            BaviGui.EndRows();

            // The Show strip on the picture: how the geometry is drawn (the owner: colour and wireframe are "information
            // pertaining to the geometry visually"), the source mesh's drawing, and ⋮ for the less used.
            DrawShowStrip(inPane);
            if (HeatView) DrawHeatScale(labelWidth);
            else if (ViewColourNow == ColOrigin) DrawOriginKey(labelWidth);
            else if (ViewColourNow == ColDistance) DrawDistanceKey(labelWidth);

            // The picture
            Rect picture = GUILayoutUtility.GetRect(0f, pictureHeight, GUILayout.ExpandWidth(true));
            if (_pane == null)
            {
                _pane = new PreviewPane();
                _pane.FrameRequested += FrameViewer;
                _pane.RepaintRequested += Repaint;
                _framePending = true;
            }
            if (_framePending && _viewBodyData != null && Event.current.type == EventType.Repaint)
            {
                _framePending = false;
                FrameViewer();
            }
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(picture, PreviewPalette.Background);
            if (_viewBodyData != null)
            {
                _pane.HandleInput(picture);
                _pane.Draw(picture, RenderViewer);
                DrawMarkers(picture);
            }
            else GUI.Label(picture, _viewProblem ?? "Pick the source renderer in Meshes.", CentredDim);
            BaviGui.DrawFrame(picture);
            GUI.Label(picture, new GUIContent(string.Empty, PreviewPane.Hint));
            DrawPictureFoot();

            // The list. In the pane its length is set by a divider above it (the picture takes the rest): a grip under it
            // could not follow the mouse down (the owner: "doesn't seem to have a adjustable length").
            if (_viewBodyData != null)
            {
                _viewList.ShowGrip = !inPane;
                if (inPane) DrawListDivider();
                if (_viewOrder.Count != _viewMeshes.Count) UpdateViewStats();
                // 2.1.0 (the owner: "select meshes they want to exclude… visually verify and remove and see immediate
                // results"): the meshes left out (unticked in Meshes) follow, dimmed, each with ↺ to bring it back.
                List<TargetInfo> leftOut = LeftOutTargets();
                int shown = _viewMeshes.Count;
                _viewList.Draw(shown + leftOut.Count,
                    (i, filter) => (i < shown ? MeshLabel(_viewMeshes[_viewOrder[i]]) : leftOut[i - shown].Renderer.name)
                        .IndexOf(filter, System.StringComparison.OrdinalIgnoreCase) >= 0,
                    (r, i) =>
                    {
                        if (i < shown) DrawViewRow(r, _viewOrder[i]);
                        else DrawLeftOutRow(r, leftOut[i - shown]);
                    });
            }
        }

        /// <summary>
        /// Under Target Meshes, only when there is something to say: on Previous, each setting that differs from Generated
        /// (Previous's value first) with Use These Settings; on Generated, what changed since it was made.
        /// </summary>
        void DrawGenerationLine(float labelWidth)
        {
            string text = null, tip = null;
            bool warning = false, useButton = false;
            if (_viewTargets == 1 && _previous != null && _generated != null)
            {
                var turned = new List<string>();
                foreach (var (name, generatedValue, previousValue) in SettingChanges(_generated.Settings, _previous.Settings, _generated.MaskWords, _previous.MaskWords))
                    turned.Add($"{name} {previousValue} (Generated {generatedValue})");
                if (!_previous.Shapes.SetEquals(_generated.Shapes)) turned.Add("other ticked shapes");
                text = turned.Count == 0 ? $"Previous: made at {_previous.At:HH:mm} with the same settings." : "Differs: " + string.Join(", ", turned) + ".";
                tip = text;
                useButton = true;
            }
            else if (_viewTargets == 0 && _generated != null && !IsCurrent(_generated))
            {
                text = "Changed since Generate: " + string.Join(", ", ChangesSince(_generated)) + ". Generate again before Apply.";
                tip = text;
                warning = true;
            }
            if (text == null) return;
            RowCutter row = new RowCutter(BaviGui.RowRect());
            row.Left(BaviGui.LabelInBox(labelWidth));
            if (useButton)
            {
                Rect use = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, UseSettingsContent.text, 14f)), BaviGui.LineHeight);
                if (GUI.Button(use, BaviGui.Tip(use, UseSettingsContent), EditorStyles.miniButton)) UsePrevious();
            }
            GUIStyle style = warning ? BaviGui.Tinted(EditorStyles.label, BaviGui.WarningText) : EditorStyles.label;
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), text, style, tip);
        }

        const float StripHeight = 24f;
        const float DividerHeight = 8f;

        /// <summary>
        /// The strip on top of the picture (a caption's fill, joined to the picture's frame): Colour [Clipping |
        /// Displacement | Correction], Wireframe (a button, blue while on), the source mesh's drawing (a pull-down),
        /// and ⋮ with the less used switches (blue dot while any is on).
        /// </summary>
        void DrawShowStrip(bool inPane)
        {
            // One line where the full words fit; two where they do not (the narrow card): the colour modes alone on the
            // first, Wireframe, the source mesh and ⋮ on the second. The words are never cut (decided from the window's
            // width, the same on the layout and the repaint pass).
            bool twoLines = StripTwoLines(inPane);
            Rect r = GUILayoutUtility.GetRect(0f, twoLines ? 2f * StripHeight - 2f : StripHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, BaviGui.CaptionFill);
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), BaviGui.FrameBorder);
                EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), BaviGui.FrameBorder);
                EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), BaviGui.FrameBorder);
            }
            var first = new RowCutter(new Rect(r.x + 4f, r.y + 1f, r.width - 6f, StripHeight - 1f));
            RowCutter row = twoLines ? new RowCutter(new Rect(r.x + 4f, r.y + StripHeight - 2f, r.width - 6f, StripHeight - 1f)) : first;

            // ⋮: the less used (a blue dot while any is on)
            bool anyOn = _viewOriginal || _viewThrough || _viewCountBefore;
            Rect menuRect = row.Right(18f);
            if (BaviGui.RowMenuButton(menuRect, anyOn ? "On: " + string.Join(", ", MenuOnItems()) : ViewDisplayMenuTip.tooltip)) ShowDisplayMenu();
            if (anyOn && Event.current.type == EventType.Repaint)
                GUI.DrawTexture(new Rect(menuRect.xMax - 6f, menuRect.y + 3f, 5f, 5f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                    BaviGui.ToggleOnTint, 0f, 2.5f);
            row.Right(4f);

            // The source mesh's drawing: a pull-down that names it
            string source = "Source: " + ViewBodyItems[Mathf.Clamp(_viewSourceLook, 0, 2)].text;
            Rect sourceRect = BaviGui.Middle(twoLines ? row.Left(BaviGui.Fit(EditorStyles.popup, source, 22f)) : row.Right(BaviGui.Fit(EditorStyles.popup, source, 22f)), BaviGui.LineHeight);
            if (EditorGUI.DropdownButton(sourceRect, new GUIContent(source, ViewBodyContent.tooltip), FocusType.Keyboard, EditorStyles.popup))
            {
                var menu = new GenericMenu();
                // Solid first, as in Weight Transfer's viewer (2.1.0); the stored index is unchanged.
                foreach (int i in new[] { 1, 0, 2 })
                {
                    int pick = i;
                    menu.AddItem(new GUIContent("Source Mesh/" + ViewBodyItems[i].text), _viewSourceLook == i, () => _viewSourceLook = pick);
                }
                menu.DropDown(sourceRect);
            }
            if (twoLines) row.Left(6f);
            else row.Right(6f);

            // Wireframe: its own button, apart from the colour choice it draws over
            float wireWidth = BaviGui.Fit(EditorStyles.miniButton, ViewWireButton.text, 14f);
            Rect wireRect = BaviGui.Middle(twoLines ? row.Left(wireWidth) : row.Right(wireWidth), BaviGui.LineHeight);
            Color background = GUI.backgroundColor;
            if (_viewWire) GUI.backgroundColor = BaviGui.ToggleOnTint;
            bool wire = GUI.Toggle(wireRect, _viewWire, BaviGui.Tip(wireRect, ViewWireButton), EditorStyles.miniButton);
            GUI.backgroundColor = background;
            if (wire != _viewWire)
            {
                _viewWire = wire;
                if (_viewBodyData != null) UpdateViewDisplays();
            }
            if (!twoLines) row.Right(6f);

            // View (2.1.0): one pull-down, as Weight Transfer's, named "View: …" so it reads as what the colours show (the owner: the
            // pull-down did not say it is a view). It takes the rest of its line.
            Rect viewRect = BaviGui.Middle(twoLines ? first.Rest : row.Rest, BaviGui.LineHeight);
            string label = "View: " + ViewModeName();
            if (EditorGUI.DropdownButton(viewRect, new GUIContent(BaviGui.Ellipsize(label, EditorStyles.popup, viewRect.width - 16f), ViewModeTip.tooltip),
                    FocusType.Keyboard, EditorStyles.popup))
                ShowViewMenu(viewRect);
        }

        /// <summary>The view on show, as the pull-down names it.</summary>
        string ViewModeName() => ViewColourNow == ColSmoothing
            ? "Smoothing Change ▸ " + SmoothStepNames[Mathf.Clamp(_viewSmoothStep, 0, SmoothStepNames.Length - 1)]
            : ViewColourItems[ViewColourNow].text;

        /// <summary>
        /// The View pull-down: Clipping, Displacement, Correction; how the offsets were made (Copied or filled in, Distance to
        /// source); Smoothing change by step. A view the generation on show cannot give is greyed with the reason.
        /// </summary>
        void ShowViewMenu(Rect r)
        {
            Generation gen = GenShown;
            bool generated = gen != null && _viewTargets != 2;
            var menu = new GenericMenu();
            void Pick(int mode, int smoothStep = -1)
            {
                _viewColour = mode;
                if (smoothStep >= 0) _viewSmoothStep = smoothStep;
                if (_viewBodyData != null) UpdateViewDisplays();
                Repaint();
            }
            void Item(string text, int mode, bool can, string why, int smoothStep = -1)
            {
                bool on = ViewColourNow == mode && (smoothStep < 0 || _viewSmoothStep == smoothStep);
                if (can) menu.AddItem(new GUIContent(text), on, () => Pick(mode, smoothStep));
                else menu.AddDisabledItem(new GUIContent(text + "  (" + why + ")"));
            }
            string needGen = _viewTargets == 2 ? "pick Generated or Previous" : "Generate first";
            Item("Clipping", ColClipping, true, null);
            Item("Displacement", ColDisplacement, true, null);
            Item("Correction", ColCorrection, generated && gen.Settings.CorrectPenetration, generated ? "Correct penetration was Off" : needGen);
            menu.AddSeparator("");
            bool surface = generated && gen.Settings.Method == TransferMethod.SurfaceProjection;
            string notSurface = generated ? "Surface Projection only" : needGen;
            Item("Copied or Filled In", ColOrigin, surface, notSurface);
            Item("Distance to Source", ColDistance, surface, notSurface);
            menu.AddSeparator("");
            bool[] ran = StepsRun(gen);
            for (int k = 0; k < SmoothStepNames.Length; k++)
            {
                Item("Smoothing Change/" + SmoothStepNames[k], ColSmoothing, generated && ran[k], generated ? "off" : needGen, k);
                if (k == 0) menu.AddSeparator("Smoothing Change/");
            }
            menu.DropDown(r);
        }

        /// <summary>Which smoothing steps a generation ran, by <see cref="SmoothingSteps"/> index (All: any of them).</summary>
        static bool[] StepsRun(Generation gen)
        {
            var ran = new bool[SmoothingSteps.Count];
            if (gen == null) return ran;
            ShapeTransferSettings s = gen.Settings;
            ran[SmoothingSteps.Spatial] = s.SmoothIterations > 0;
            ran[SmoothingSteps.Far] = s.DistanceSmoothEnabled && s.DistanceSmoothRadius > 0f;
            ran[SmoothingSteps.Limits] = s.SourceClampFactor > 0f || s.DistanceAttenuationRadius > 0f || s.CenterSmoothFalloff > 0f;
            ran[SmoothingSteps.All] = ran[1] || ran[2] || ran[3];
            return ran;
        }

        /// <summary>
        /// Copied or filled in's key (2.1.0): a chip for each way a vertex got its offset that some mesh shown has, named after
        /// the setting that decided it, as Weight Transfer's Anchors key. One line, the rest in the tooltip.
        /// </summary>
        void DrawOriginKey(float labelWidth)
        {
            Rect r = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight * 1.5f, GUILayout.ExpandWidth(true));
            var row = new RowCutter(r);
            Rect name = row.Left(BaviGui.LabelInBox(labelWidth));
            GUI.Label(new Rect(name.x, name.y, name.width, BaviGui.RowHeight), new GUIContent("Key", ViewColourItems[ColOrigin].tooltip), EditorStyles.label);
            var seen = new bool[7];
            bool any = false;
            foreach (ViewMesh m in _viewMeshes)
                if (!m.Hidden && m.OriginWelded != null)
                    foreach (byte b in m.OriginWelded) { if (b < seen.Length) seen[b] = true; any = true; }
            var line = new RowCutter(new Rect(row.Rest.x, r.y + 2f, row.Rest.width, 15f), 10f);
            if (!any)
            {
                GUI.Label(line.Rest, _viewTargets == 2 ? "Pick Generated or Previous." : "Generate to see how each vertex got its offset.", BaviGui.DimMiniStyle);
                return;
            }
            var chips = new List<(OffsetOrigin Origin, string Text, string Tip)>
            {
                (OffsetOrigin.Copied, "Copied", "Within the anchor distance: the source's offset at its closest point"),
                (OffsetOrigin.CopiedWeightAware, "Copied: Weight-aware matching", "Copied from the source triangle weight-aware matching picked"),
                (OffsetOrigin.FilledTooFar, "Filled in: Anchor distance", "Farther from the source than the anchor distance: filled in smoothly from the copied vertices round it"),
                (OffsetOrigin.FilledHidden, "Filled in: Occlusion check", "Its closest point was behind other source geometry"),
                (OffsetOrigin.FilledWeightAware, "Filled in: Weight-aware matching", "No source triangle's weights fitted"),
                (OffsetOrigin.NoAnchor, "Part with no anchor", "A loose part with no copied vertex: offsets from the nearest solved vertices"),
                (OffsetOrigin.KeptMask, "Kept: Mask", "The mask keeps it where it is"),
            };
            var tip = new System.Text.StringBuilder(ViewColourItems[ColOrigin].tooltip);
            foreach (var c in chips) if (seen[(int)c.Origin]) tip.Append("\n").Append(c.Text).Append(": ").Append(c.Tip);
            GUI.Label(r, new GUIContent(string.Empty, tip.ToString()));
            bool second = false;
            foreach (var c in chips)
            {
                if (!seen[(int)c.Origin]) continue;
                float w = 14f + BaviGui.Fit(BaviGui.DimMiniStyle, c.Text, 2f);
                if (w > line.Width)
                {
                    if (second) break;
                    second = true;
                    line = new RowCutter(new Rect(row.Rest.x, r.y + 17f, row.Rest.width, 15f), 10f);
                    if (w > line.Width) break;
                }
                Rect cell = line.Left(w);
                if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(cell.x, cell.center.y - 5f, 10f, 10f), OriginColour((byte)c.Origin));
                GUI.Label(new Rect(cell.x + 14f, cell.y, cell.width - 14f, cell.height), new GUIContent(c.Text, c.Tip), BaviGui.DimMiniStyle);
            }
        }

        /// <summary>Distance to source's key: the ramp from 0 to the anchor distance, then the anchor distance's colour past it.</summary>
        void DrawDistanceKey(float labelWidth)
        {
            Rect r = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight * 1.5f, GUILayout.ExpandWidth(true));
            var row = new RowCutter(r);
            Rect name = row.Left(BaviGui.LabelInBox(labelWidth));
            GUI.Label(new Rect(name.x, name.y, name.width, BaviGui.RowHeight), new GUIContent("Key", ViewColourItems[ColDistance].tooltip), EditorStyles.label);
            float anchor = 0f, low = float.MaxValue;
            foreach (ViewMesh m in _viewMeshes)
                if (!m.Hidden && m.DistanceWelded != null && m.AnchorDistance > 0f) { anchor = Mathf.Max(anchor, m.AnchorDistance); low = Mathf.Min(low, m.AnchorDistance); }
            if (anchor <= 0f)
            {
                GUI.Label(new Rect(row.Rest.x, r.y + 2f, row.Rest.width, 15f), _viewTargets == 2 ? "Pick Generated or Previous." : "Generate to see each vertex's distance.", BaviGui.DimMiniStyle);
                return;
            }
            if (Event.current.type != EventType.Repaint) return;
            float tealWidth = 110f;
            Rect bar = new Rect(row.Rest.x, r.y + 5f, Mathf.Max(40f, row.Rest.width - tealWidth - 6f), 9f);
            int steps = Mathf.Max(8, (int)bar.width / 3);
            for (int i = 0; i < steps; i++)
                EditorGUI.DrawRect(new Rect(bar.x + bar.width * i / steps, bar.y, Mathf.Ceil(bar.width / steps), bar.height),
                    HeatRamp.At(HeatRamp.FirstShade + (1f - HeatRamp.FirstShade) * i / (steps - 1f)));
            EditorGUI.DrawRect(new Rect(bar.xMax + 6f, bar.y, 10f, bar.height), TooFarColour);
            GUI.Label(new Rect(bar.xMax + 20f, bar.y - 3f, tealWidth - 14f, 14f), "past: filled in", BaviGui.DimMiniStyle);
            float ty = bar.yMax + 1f;
            GUI.Label(new Rect(bar.x - 10f, ty, 30f, 12f), "0", TickStyle);
            string top = Mathf.Approximately(low, anchor) ? FormatLength(anchor) : FormatLength(low) + " to " + FormatLength(anchor);
            GUI.Label(new Rect(bar.xMax - 120f, ty, 120f, 12f), new GUIContent("anchor distance " + top), TickStyle);
        }

        /// <summary>The strip needs two lines: the full words do not fit the viewer's width (the window's width decides it).</summary>
        bool StripTwoLines(bool inPane)
        {
            float side = Mathf.Clamp(Mathf.Floor(position.width * 0.5f), 380f, 560f);
            float width = (inPane ? position.width - side - 3f : position.width) - 40f;   // the card's and the strip's margins
            float need = 22f + 4f + 6f + 6f + BaviGui.Fit(EditorStyles.popup, "Source: See-through", 22f) + BaviGui.Fit(EditorStyles.miniButton, ViewWireButton.text, 14f);
            need += BaviGui.Fit(EditorStyles.popup, "View: Copied or Filled In", 26f);
            return width < need;
        }

        IEnumerable<string> MenuOnItems()
        {
            if (_viewOriginal) yield return OriginalItem;
            if (_viewThrough) yield return ThroughItem;
            if (_viewCountBefore) yield return CountBeforeItem;
        }

        /// <summary>The strip's ⋮: switches that change what the colours and the counts report, all Off at first.</summary>
        void ShowDisplayMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent(OriginalItem, ViewOriginalContent.tooltip), _viewOriginal, () =>
            {
                _viewOriginal = !_viewOriginal;
                if (_viewBodyData != null)
                {
                    UpdateViewStats();
                    UpdateViewDisplays();
                }
                ResetCounts();
                Repaint();
            });
            menu.AddItem(new GUIContent(ThroughItem), _viewThrough, () =>
            {
                _viewThrough = !_viewThrough;
                Repaint();
            });
            menu.AddSeparator("");
            menu.AddItem(new GUIContent(CountBeforeItem), _viewCountBefore, () =>
            {
                _viewCountBefore = !_viewCountBefore;
                ResetCounts();
                Repaint();
            });
            menu.ShowAsContext();
        }

        static readonly int DividerHint = "BaviGeometry.ViewerListDivider".GetHashCode();

        /// <summary>
        /// The divider between the picture and the list (the pane): dragged up, the list grows and the picture shrinks;
        /// the length is remembered.
        /// </summary>
        void DrawListDivider()
        {
            int id = GUIUtility.GetControlID(DividerHint, FocusType.Passive);
            Rect bar = GUILayoutUtility.GetRect(0f, DividerHeight, GUILayout.ExpandWidth(true));
            var handle = new Rect(bar.center.x - 30f, bar.y, 60f, bar.height);
            EditorGUIUtility.AddCursorRect(new Rect(bar.x, bar.y, bar.width, bar.height), MouseCursor.ResizeVertical);
            Event e = Event.current;
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (e.button == 0 && bar.Contains(e.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        _viewList.Limit -= e.delta.y;
                        e.Use();
                        Repaint();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        _viewList.SaveLimit();
                        e.Use();
                    }
                    break;
                case EventType.Repaint:
                    for (int i = 0; i < 3; i++)
                        EditorGUI.DrawRect(new Rect(handle.x + 6f, handle.y + 2f + i * 2f, handle.width - 12f, 1f), new Color(0.5f, 0.5f, 0.5f, 0.6f));
                    break;
            }
        }

        // The area last framed, for the line under the picture.
        string _focusText;

        /// <summary>Under the picture: the area last framed (in the counts' grey) and Next Area, Frame.</summary>
        void DrawPictureFoot()
        {
            Rect r = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight, GUILayout.ExpandWidth(true));
            var row = new RowCutter(r);
            Rect frame = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, ViewFrameContent.text, 14f)), BaviGui.LineHeight);
            if (GUI.Button(frame, BaviGui.Tip(frame, ViewFrameContent), EditorStyles.miniButton)) FrameViewer();
            row.Right(4f);
            List<(ViewMesh mesh, ClippingResult.Area area)> areas = ViewColourNow == ColClipping ? AllAreas() : null;
            Rect next = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, ViewNextAreaContent.text, 14f)), BaviGui.LineHeight);
            string nextTip = ViewColourNow != ColClipping ? "Areas are shown in View ▸ Clipping"
                : areas == null || areas.Count == 0 ? "No clipping area to show" : $"Focus the picture on the next clipping area, deepest first ({areas.Count} in all)";
            using (new EditorGUI.DisabledScope(areas == null || areas.Count == 0))
                if (GUI.Button(next, BaviGui.Tip(next, new GUIContent(ViewNextAreaContent.text, nextTip)), EditorStyles.miniButton) && areas != null && areas.Count > 0)
                {
                    int index = _nextAreaAll % areas.Count;
                    var (mesh, area) = areas[index];
                    _nextAreaAll = (_nextAreaAll + 1) % areas.Count;
                    FocusArea(mesh, area);
                    _focusText = $"Area {index + 1} of {areas.Count} · {MeshLabel(mesh)} · {FormatLength(area.Depth)} deep";
                }
            string text = _focusText ?? (areas != null && areas.Count > 0 ? $"{areas.Count} clipping {(areas.Count == 1 ? "area" : "areas")}" : "");
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), text, BaviGui.DimMiniStyle, text);
        }

        string PositionsName() => vertexTransformMode == VertexTransformMode.RestPose ? "Rest pose"
            : vertexTransformMode == VertexTransformMode.BindPose ? "Bind Pose" : "the renderers' places";

        static GUIStyle _centredDim, _tick;
        static GUIStyle CentredDim => _centredDim ??= new GUIStyle(BaviGui.DimLabelStyle) { alignment = TextAnchor.MiddleCenter, wordWrap = true };
        static GUIStyle TickStyle => _tick ??= new GUIStyle(BaviGui.DimMiniStyle) { alignment = TextAnchor.UpperCenter, clipping = TextClipping.Overflow };

        /// <summary>
        /// The heatmap's scale: the grey of 0, the ramp, a tick at each power of ten inside it (0.1 mm, 1 mm, 1 cm) and its
        /// top. A log scale puts 1 mm two thirds along a 2 cm ramp; the ticks say so (a review).
        /// </summary>
        void DrawHeatScale(float labelWidth)
        {
            Rect r = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight * 1.5f, GUILayout.ExpandWidth(true));
            var row = new RowCutter(r);
            Rect name = row.Left(BaviGui.LabelInBox(labelWidth));
            GUI.Label(new Rect(name.x, name.y, name.width, BaviGui.RowHeight), BaviGui.Tip(name, ViewScaleContent), EditorStyles.label);
            if (Event.current.type != EventType.Repaint) return;
            Rect bar = new Rect(row.Rest.x, r.y + 5f, row.Rest.width - 2f, 9f);
            EditorGUI.DrawRect(new Rect(bar.x, bar.y, 9f, bar.height), PreviewPalette.ClothingGrey);
            float x0 = bar.x + 11f, width = bar.width - 11f;
            int steps = Mathf.Max(8, (int)width / 3);
            for (int i = 0; i < steps; i++)
                EditorGUI.DrawRect(new Rect(x0 + width * i / steps, bar.y, Mathf.Ceil(width / steps), bar.height),
                    HeatRamp.At(HeatRamp.FirstShade + (1f - HeatRamp.FirstShade) * i / (steps - 1f)));
            float ty = bar.yMax + 1f;
            GUI.Label(new Rect(bar.x - 10f, ty, 30f, 12f), "0", TickStyle);
            float lastX = bar.x;
            foreach (float tick in new[] { 1e-4f, 1e-3f, 1e-2f, 1e-1f })
            {
                if (tick >= _heatTop * 0.8f) break;
                float x = x0 + width * HeatRamp.Position(tick, _heatTop, log: true);
                if (x - lastX < 34f || bar.xMax - x < 56f) continue;   // clear of the 0 and the top's labels
                EditorGUI.DrawRect(new Rect(x, bar.y, 1f, bar.height), new Color(0f, 0f, 0f, 0.5f));
                GUI.Label(new Rect(x - 25f, ty, 50f, 12f), FormatLength(tick), TickStyle);
                lastX = x;
            }
            GUI.Label(new Rect(bar.xMax - 50f, ty, 50f, 12f), FormatLength(_heatTop), TickStyle);
        }

        static string FormatLength(float metres) =>
            metres >= 0.01f ? $"{metres * 100f:0.#} cm" : metres >= 0.001f ? $"{metres * 1000f:0.#} mm" : $"{metres * 1000f:0.##} mm";

        /// <summary>
        /// A mesh's name as the list shows it: an optimiser's merged name ("base$guid$part$n", as AAO and NDMF write them)
        /// as "base · part", so two parts of one outfit can be told apart (a review).
        /// </summary>
        static string MeshLabel(ViewMesh m)
        {
            if (m.Renderer == null) return "(missing)";
            string name = m.Renderer.name;
            string[] parts = name.Split('$');
            if (parts.Length >= 3 && !string.IsNullOrEmpty(parts[0]) && !string.IsNullOrEmpty(parts[2])) return parts[0].Trim() + " · " + parts[2].Trim();
            return name;
        }

        static GUIStyle _status;
        static GUIStyle StatusStyle => _status ??= new GUIStyle(BaviGui.DimMiniRightStyle);

        /// <summary>
        /// One target, in the Meshes list's look: its colour chip (hollow while it does not clip), its name, and at the
        /// right how many vertices clip and how deep, in the counts' grey; Show Next, the eye and ⋮ at the end.
        /// </summary>
        void DrawViewRow(Rect r, int i)
        {
            ViewMesh m = _viewMeshes[i];
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 6f, r.height));
            Rect menuRect = row.Right(18f);
            // 2.1.0: leave it out of the transfer, here where it is seen (unticked in Meshes: Generate and Copy to Component skip it).
            if (BaviGui.RowRemoveButton(row.Right(18f), "Leave it out of the transfer: unticks it in Meshes, so Generate, Apply and Copy to " +
                                                       "Component skip it. It stays at the end of this list, dimmed; ↺ brings it back."))
                SetTargetTicked(m.Renderer, false);
            if (BaviGui.RowMenuButton(menuRect, "Show its next clipping area, frame it, or select it in the Hierarchy"))
            {
                var menu = new GenericMenu();
                if (m.Areas.Count > 0) menu.AddItem(new GUIContent("Show Next Area"), false, () => NextAreaOf(m));
                else menu.AddDisabledItem(new GUIContent("Show Next Area"));
                menu.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
                {
                    if (m.Renderer == null) return;
                    Selection.activeGameObject = m.Renderer.gameObject;
                    EditorGUIUtility.PingObject(m.Renderer.gameObject);
                });
                if (m.Positions != null) menu.AddItem(new GUIContent("Focus on This Mesh"), false, () => FrameMesh(m));
                else menu.AddDisabledItem(new GUIContent("Focus on This Mesh"));
                menu.ShowAsContext();
            }
            bool shown = BaviGui.EyeToggle(row.Right(BaviGui.EyeWidth), !m.Hidden, (m.Hidden ? "Show it" : "Hide it") + " in the picture. " + BaviGui.EyeGestures, out bool alone);
            if (alone) ShowAlone(m);
            else if (shown == m.Hidden) m.Hidden = !shown;
            Rect chip = BaviGui.Middle(row.Left(12f), 12f);
            if (Event.current.type == EventType.Repaint)
            {
                if (m.Colour >= 0) EditorGUI.DrawRect(chip, PreviewPalette.Mesh(m.Colour));
                BaviGui.DrawFrame(chip);
            }

            string status, tip;
            GUIStyle style = StatusStyle;
            string shape = string.IsNullOrEmpty(_viewShape) ? "" : (m.HasShape ? "Has its own " : "Lacks ") + _viewShape + ".";
            if (m.Problem != null)
            {
                status = tip = m.Problem;
                style = BaviGui.Tinted(StatusStyle, BaviGui.WarningText);
            }
            else if (m.OffBody)
            {
                status = "away from the source mesh";
                tip = $"Skipped because its bounds do not overlap the source in {PositionsName()}. If it should overlap, try switching Positions (under Matching) to Bind Pose.";
                style = BaviGui.Tinted(StatusStyle, BaviGui.WarningText);
            }
            else if (m.Result == null) status = tip = "Checking…";
            else
            {
                string prefix = m.Clothing switch
                {
                    ClothingState.Own => "own shape · ",
                    ClothingState.Kept => "kept · ",
                    ClothingState.OutOfDate => "out of date · ",
                    ClothingState.NotGenerated when _viewTargets != 2 => "not generated · ",
                    ClothingState.Plain when _viewTargets != 2 => "nothing transferred · ",
                    _ => "",
                };
                status = prefix + (m.Count == 0 ? "no clipping" : $"{m.Count:N0} clip · {FormatLength(m.Deepest)} deep");
                tip = m.Clothing switch
                {
                    ClothingState.Result => "The generated result for this mesh, written nowhere.",
                    ClothingState.Kept => "Replace existing shapes is Off and this mesh already has a shape of this name: a write keeps it, so it is shown with it.",
                    ClothingState.OutOfDate => "The generation was made on another source mesh, or this mesh has other vertices now: Generate again. Shown without it.",
                    ClothingState.NotGenerated when _viewTargets != 2 => "This shape or this mesh was not ticked when the generation was made.",
                    ClothingState.Plain when _viewTargets != 2 => "The generation gives this mesh nothing for this shape (no offset, or under Skip empty shapes' threshold).",
                    _ => shape,
                };
            }
            string label = MeshLabel(m);
            float statusWidth = Mathf.Min(BaviGui.Fit(style, status, 6f), row.Width * 0.55f);
            Rect statusRect = row.Right(statusWidth);
            BaviGui.FittedLabel(BaviGui.Middle(statusRect, BaviGui.LineHeight), status, style, tip);
            // The name: a click frames its next clipping area.
            Rect nameRect = row.Rest;
            string nameTip = (label == m.Renderer?.name ? "" : m.Renderer?.name + ". ") + (m.Areas.Count > 0 ? "Click: focus on its next clipping area." : "");
            BaviGui.FittedLabel(BaviGui.Middle(nameRect, BaviGui.LineHeight), label, EditorStyles.label, nameTip);
            if (m.Areas.Count > 0)
            {
                EditorGUIUtility.AddCursorRect(nameRect, MouseCursor.Link);
                if (GUI.Button(nameRect, GUIContent.none, GUIStyle.none)) NextAreaOf(m);
            }
        }

        /// <summary>The window's target meshes that are not ticked (left out), in the Meshes list's order.</summary>
        List<TargetInfo> LeftOutTargets()
        {
            var list = new List<TargetInfo>();
            foreach (TargetInfo t in _discoveredTargets)
                if (t != null && !t.IsEnabled && t.Renderer != null && t.Renderer.sharedMesh != null) list.Add(t);
            return list;
        }

        /// <summary>Ticks or unticks a target in Meshes (the viewer's ✕ and ↺): the viewer, Generate and Copy to Component follow.</summary>
        void SetTargetTicked(SkinnedMeshRenderer renderer, bool on)
        {
            foreach (TargetInfo t in _discoveredTargets)
                if (t != null && t.Renderer == renderer) t.IsEnabled = on;
            _shapesOnTargets = null;
            _viewDirty = true;
            ClearNotice();
            Repaint();
        }

        /// <summary>Ctrl+click on an eye: <paramref name="m"/> alone in the picture, or every mesh again when it already was.</summary>
        void ShowAlone(ViewMesh m)
        {
            bool already = !m.Hidden && _viewMeshes.TrueForAll(o => o == m || o.Hidden);
            foreach (ViewMesh o in _viewMeshes) o.Hidden = !already && o != m;
            Repaint();
        }

        /// <summary>A mesh left out of the transfer: dimmed, "left out", ↺ to bring it back.</summary>
        void DrawLeftOutRow(Rect r, TargetInfo t)
        {
            BaviGui.DrawRowBackground(r, false);
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 6f, r.height));
            row.Right(18f);   // the ⋮ column, empty
            if (BaviGui.RowRestoreButton(row.Right(18f), "Transfer onto it again: ticks it in Meshes")) SetTargetTicked(t.Renderer, true);
            row.Right(BaviGui.EyeWidth);
            row.Left(12f);    // the chip column
            row.Left(4f);
            const string note = "left out";
            Rect noteRect = row.Right(BaviGui.Fit(StatusStyle, note, 4f));
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), t.Renderer.name, BaviGui.DimLabelStyle,
                "Left out of the transfer (unticked in Meshes): Generate, Apply and Copy to Component skip it.");
            BaviGui.FittedLabel(BaviGui.Middle(noteRect, BaviGui.LineHeight), note, StatusStyle);
        }

        /// <summary>Frames a mesh's next clipping area (the list's name click, its ⋮).</summary>
        void NextAreaOf(ViewMesh m)
        {
            if (m.Areas.Count == 0) return;
            int index = m.NextArea % m.Areas.Count;
            ClippingResult.Area area = m.Areas[index];
            m.NextArea = (m.NextArea + 1) % m.Areas.Count;
            m.Hidden = false;
            FocusArea(m, area);
            _focusText = $"Area {index + 1} of {m.Areas.Count} · {MeshLabel(m)} · {FormatLength(area.Depth)} deep";
        }

        void ShowViewShapeMenu()
        {
            Mesh mesh = _sourceRenderer != null ? _sourceRenderer.sharedMesh : null;
            if (mesh == null) return;
            var menu = new GenericMenu();
            // None: the meshes as they are, no shape on (2.1.0; the viewer starts on it until something is generated).
            menu.AddItem(new GUIContent(NoneShapeContent.text), string.IsNullOrEmpty(_viewShape), () =>
            {
                _viewShape = "";
                _viewShapeNone = true;
                Repaint();
            });
            menu.AddSeparator("");
            void Item(string name)
            {
                string label = name.Replace('/', '∕') + CountSuffix(name);
                menu.AddItem(new GUIContent(label), name == _viewShape, () =>
                {
                    _viewShape = name;
                    _viewShapeNone = false;
                    Repaint();
                });
            }
            bool any = false;
            foreach (string name in _shapeNames)
                if (IsInverted(name)) { Item(name + InvertedSuffix); any = true; }
                else if (_tickedShapes.Contains(name)) { Item(name); any = true; }
            if (any) menu.AddSeparator("");
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string name = mesh.GetBlendShapeName(i);
                if (!_tickedShapes.Contains(name)) Item(name);
            }
            menu.ShowAsContext();
        }

        /// <summary>
        /// A shape's words in the Shape menu: how many meshes the generation makes clip at weight 100 (Previous's too), once
        /// the viewer has checked it; with Count Clipping Before a Transfer on, how many a ticked shape makes clip before one.
        /// </summary>
        string CountSuffix(string shape)
        {
            string Count(Generation gen) =>
                gen == null || !gen.Shapes.Contains(shape) || gen.SourceKey != _viewBodyKey ? null
                : gen.ClippingMeshes.TryGetValue(shape + "|" + _viewOriginal, out int n) ? n.ToString() : "?";
            string generated = Count(_generated), previous = Count(_previous);
            string after = "";
            if (generated != null)
                after = generated == "?" ? " · generated" : generated == "0" ? " · no mesh clips" : $" · {generated} {(generated == "1" ? "mesh clips" : "meshes clip")}";
            if (previous != null && previous != "?") after += $" (Previous {previous})";
            if (!_viewCountBefore || !_tickedShapes.Contains(shape) || IsHeld(shape)) return after;   // held: not transferred, not counted
            if (!_shapeClipCounts.TryGetValue(shape, out int before)) return after + " · before: checking…";
            if (before < 0) return after + " · before: could not be counted";
            return after + $" · {before} before a transfer";
        }

        // ── How many meshes each ticked shape makes clip, in the background ──

        readonly Dictionary<string, int> _shapeClipCounts = new Dictionary<string, int>();
        readonly Queue<string> _countQueue = new Queue<string>();
        ClippingBody _countBody;
        string _countKey, _countTicks;
        Task<int> _countTask;
        string _countShape;

        void ResetCounts()
        {
            _shapeClipCounts.Clear();
            _countQueue.Clear();
            _countKey = null;
        }

        /// <summary>
        /// Each editor tick: when the last count is done, store it and start the next ticked shape on a worker thread
        /// (its offsets are read here, on the main thread; the check itself touches no Unity object). The worker has a
        /// body of its own, never the picture's.
        /// </summary>
        void CountTick()
        {
            if (_countTask != null)
            {
                if (!_countTask.IsCompleted) return;
                if (_countShape != null)
                {
                    if (_countTask.Status == TaskStatus.RanToCompletion) _shapeClipCounts[_countShape] = _countTask.Result;
                    else
                    {
                        _shapeClipCounts[_countShape] = -1;
                        UnityEngine.Debug.LogWarning($"[Shape Transfer] The viewer could not count the meshes '{_countShape}' makes clip: " +
                                                     _countTask.Exception?.GetBaseException().Message);
                    }
                }
                _countTask = null;
                _countShape = null;
                Repaint();
            }
            if (_viewBodyData == null || _sourceRenderer == null || _sourceRenderer.sharedMesh == null || !ViewerShown) return;
            foreach (ViewMesh m in _viewMeshes) if (m.Data != null && !m.OffBody && m.AtZero == null) return;   // the first check first

            if (!_viewCountBefore) return;   // Counts in Shape is Off: nothing to count
            string ticks = string.Join("|", _tickedShapes);
            string key = _viewBodyKey + "#" + _viewMeshes.Count + "#" + _viewOriginal;
            if (key != _countKey || ticks != _countTicks)
            {
                _countKey = key;
                _countTicks = ticks;
                _shapeClipCounts.Clear();
                _countQueue.Clear();
                // A held shape is on the counting body already: counting it would add it twice (a review).
                foreach (string name in _shapeNames)
                    if (IsInverted(name)) _countQueue.Enqueue(name + InvertedSuffix);
                    else if (_tickedShapes.Contains(name) && !IsHeld(name)) _countQueue.Enqueue(name);
            }
            if (_countQueue.Count == 0) return;

            Mesh sourceMesh = _sourceRenderer.sharedMesh;
            if (_countBody == null)
                _countBody = ClippingBody.From(_sourceRenderer, vertexTransformMode, ViewWeld, null, out _, HeldForViewer());
            if (_countBody == null) return;
            string shape = _countQueue.Dequeue();
            BlendShapeOffsets bodyShape = BodyShapeFor(sourceMesh, shape, _countBody.Weld);
            if (bodyShape == null) return;
            bool includeAtZero = _viewOriginal;
            var jobs = new List<(ClippingMesh mesh, bool[] atZero)>();
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Data == null || m.OffBody || m.Renderer == null || m.Renderer.sharedMesh == null) continue;
                Mesh mesh = m.Renderer.sharedMesh;
                int own = mesh.GetBlendShapeIndex(shape);
                BlendShapeOffsets ownShape = own >= 0
                    ? BlendShapeOffsets.Read(mesh, own, MeshDataExtractor.MeshToWorld(m.Renderer, vertexTransformMode), m.Data.Weld) : null;
                jobs.Add((m.Data.WithShape(ownShape), m.AtZero?.Inside));
            }
            ClippingBody body = _countBody;
            _countShape = shape;
            _countTask = Task.Run(() =>
            {
                body.SetShape(bodyShape);
                body.SetWeight(100f, force: true);
                int clipping = 0;
                foreach (var (mesh, atZero) in jobs)
                {
                    Vector3[] scratch = null;
                    ClippingResult r = ClippingCheck.Run(body, mesh, 100f, ref scratch);
                    for (int v = 0; v < r.Inside.Length; v++)
                        if (r.Inside[v] && (includeAtZero || atZero == null || !atZero[v])) { clipping++; break; }
                }
                return clipping;
            });
        }
    }
}
