using UnityEditor;

namespace BaviGeometry.MeshEditor.Rendering
{
    /// <summary>
    /// How the overlay is drawn, kept per user (EditorPrefs) like the other view options. The
    /// look itself is iterated with the owner (Docs/23, step M6); these are the switches the first
    /// steps need so the owner can compare.
    ///
    /// | Setting | Default | What |
    /// |---|---|---|
    /// | <see cref="SmoothWire"/> | off | Edges as smooth lines of <see cref="WireWidth"/> pixels instead of pixel lines (owner decision 4) |
    /// | <see cref="WireWidth"/> | 1.5 | The smooth lines' core width, in points |
    /// | <see cref="ShowTriangulation"/> | off | While a mesh's polygons are known, draw the edges inside each polygon too (the triangulation); off, the wire shows the polygons as Blender does (Docs/25) |
    /// | <see cref="WeightFaceOpacity"/> | solid | While Group Weights is on Faces, the faces are shaded in the paint ramp, as other 3D applications show weight painting (the owner, 2026-10-09); translucent lets the material through (Dots, since 2026-11-25, leaves them out) |
    /// | <see cref="ShowDisplacement"/> | off | The shape displacement heatmap over the mesh (Docs/32) |
    /// | <see cref="ShowPositionInfo"/> | on | The Position panel while something is selected (Docs/31, T4) |
    /// | <see cref="DisplacementOpacity"/> | 0.7 | How solid its tint is; below 1 the material and its shading show through |
    /// | <see cref="DisplacementLog"/> | on | Its scale: logarithmic from 0.01 mm to the top (so a micro displacement is clearly coloured), or linear from 0 |
    /// | <see cref="DisplacementTopAuto"/>, <see cref="DisplacementTop"/> | auto, 1 mm | The top of the scale: the shape's largest displacement, or a value in metres |
    ///
    /// Retired in 2.0.69 (the owner, Docs/33 decisions 5 and 6): the old GL wireframe and compute
    /// dots as choices (they stay the automatic fallback when the overlay cannot draw), and "hidden
    /// by everything in the scene" (only the edited meshes hide the overlay, as picking tests it).
    /// Their keys are deleted once, so a tick left from a comparison cannot keep the slow path.
    /// </summary>
    internal static class OverlaySettings
    {
        static readonly string[] RetiredKeys =
            { "BMeshEditor_Overlay_LegacyGlWireframe", "BMeshEditor_Overlay_LegacyVertexDots", "BMeshEditor_Overlay_HiddenByEditedMeshesOnly" };

        static OverlaySettings()
        {
            foreach (string key in RetiredKeys)
                if (EditorPrefs.HasKey(key)) EditorPrefs.DeleteKey(key);
        }

        /// <summary>The two strengths the View menu offers for <see cref="WeightFaceOpacity"/>.</summary>
        internal const float WeightFacesSolid = 0.9f, WeightFacesTranslucent = 0.5f;
        const string WeightFaceOpacityPref = "BMeshEditor_Overlay_WeightFaceOpacity";
        static float? _weightFaceOpacity;

        /// <summary>
        /// How solid the shaded faces are when Group Weights is on Faces. Before 2026-11-25 the menu also offered 0, "Off
        /// (dots only)"; Group Weights' Dots does that now, so a stored 0 reads as Solid here and makes Dots the look a
        /// session starts with (<see cref="StartsOnWeightDots"/>) until Solid or Translucent is picked.
        /// </summary>
        internal static float WeightFaceOpacity
        {
            get
            {
                float stored = _weightFaceOpacity ??= EditorPrefs.GetFloat(WeightFaceOpacityPref, WeightFacesSolid);
                return stored > 0f ? stored : WeightFacesSolid;
            }
            set { _weightFaceOpacity = value; EditorPrefs.SetFloat(WeightFaceOpacityPref, value); }
        }

        /// <summary>The faces were turned off before 2026-11-25 ("Off (dots only)"): Group Weights starts on Dots.</summary>
        internal static bool StartsOnWeightDots
            => (_weightFaceOpacity ??= EditorPrefs.GetFloat(WeightFaceOpacityPref, WeightFacesSolid)) <= 0f;

        const string SmoothWirePref = "BMeshEditor_Overlay_SmoothWire";
        const string WireWidthPref = "BMeshEditor_Overlay_WireWidth";

        static bool? _smoothWire;
        static float? _wireWidth;
        static bool? _showTriangulation;
        const string ShowTriangulationPref = "BMeshEditor_Overlay_ShowTriangulation";

        internal static bool ShowTriangulation
        {
            get => _showTriangulation ??= EditorPrefs.GetBool(ShowTriangulationPref, false);
            set { _showTriangulation = value; EditorPrefs.SetBool(ShowTriangulationPref, value); }
        }

        internal static bool SmoothWire
        {
            get => _smoothWire ??= EditorPrefs.GetBool(SmoothWirePref, false);
            set { _smoothWire = value; EditorPrefs.SetBool(SmoothWirePref, value); }
        }

        internal static float WireWidth
        {
            get => _wireWidth ??= EditorPrefs.GetFloat(WireWidthPref, 1.5f);
            set { _wireWidth = value; EditorPrefs.SetFloat(WireWidthPref, value); }
        }

        const string ShowKeysPressedPref = "BMeshEditor_Overlay_ShowKeysPressed";
        static bool? _showKeysPressed;

        /// <summary>The keys and clicks the Mesh Editor acts on, shown for a moment above the status bar (2.0.102, <see cref="KeyDisplay"/>).</summary>
        internal static bool ShowKeysPressed
        {
            get => _showKeysPressed ??= EditorPrefs.GetBool(ShowKeysPressedPref, true);
            set { _showKeysPressed = value; EditorPrefs.SetBool(ShowKeysPressedPref, value); if (!value) KeyDisplay.Clear(); }
        }

        const string ShowPositionInfoPref = "BMeshEditor_Overlay_ShowPositionInfo";
        static bool? _showPositionInfo;

        internal static bool ShowPositionInfo
        {
            get => _showPositionInfo ??= EditorPrefs.GetBool(ShowPositionInfoPref, true);
            set { _showPositionInfo = value; EditorPrefs.SetBool(ShowPositionInfoPref, value); }
        }

        const string ShowDisplacementPref = "BMeshEditor_Overlay_ShowDisplacement";
        const string DisplacementOpacityPref = "BMeshEditor_Overlay_DisplacementOpacity";
        const string DisplacementLogPref = "BMeshEditor_Overlay_DisplacementLog";
        const string DisplacementTopAutoPref = "BMeshEditor_Overlay_DisplacementTopAuto";
        const string DisplacementTopPref = "BMeshEditor_Overlay_DisplacementTop";
        static bool? _showDisplacement, _displacementLog, _displacementTopAuto;
        static float? _displacementOpacity, _displacementTop;

        internal static bool ShowDisplacement
        {
            get => _showDisplacement ??= EditorPrefs.GetBool(ShowDisplacementPref, false);
            set { _showDisplacement = value; EditorPrefs.SetBool(ShowDisplacementPref, value); }
        }

        internal static float DisplacementOpacity
        {
            get => _displacementOpacity ??= EditorPrefs.GetFloat(DisplacementOpacityPref, 0.7f);
            set { _displacementOpacity = value; EditorPrefs.SetFloat(DisplacementOpacityPref, value); }
        }

        internal static bool DisplacementLog
        {
            get => _displacementLog ??= EditorPrefs.GetBool(DisplacementLogPref, true);
            set { _displacementLog = value; EditorPrefs.SetBool(DisplacementLogPref, value); }
        }

        internal static bool DisplacementTopAuto
        {
            get => _displacementTopAuto ??= EditorPrefs.GetBool(DisplacementTopAutoPref, true);
            set { _displacementTopAuto = value; EditorPrefs.SetBool(DisplacementTopAutoPref, value); }
        }

        /// <summary>The scale's top in metres while it is not automatic.</summary>
        internal static float DisplacementTop
        {
            get => _displacementTop ??= EditorPrefs.GetFloat(DisplacementTopPref, 0.001f);
            set { _displacementTop = value; EditorPrefs.SetFloat(DisplacementTopPref, value); }
        }
    }
}
