using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor.Rendering
{
    /// <summary>
    /// THE HEATMAP'S COLOURS (Docs/32, the owner's choice): exactly 0 is black; anything displaced
    /// is on the "inferno" ramp from deep purple through orange to yellow, whose brightness rises
    /// evenly. The ramp starts at <see cref="FirstShade"/>, not at its own black, so the smallest
    /// displacement is never mistaken for none.
    ///
    /// | Scale | Where a displacement d lands on the ramp |
    /// |---|---|
    /// | Logarithmic | (log d − log 0.01 mm) / (log top − log 0.01 mm); below 0.01 mm the first shade |
    /// | Linear | d / top |
    ///
    /// The overlay shader holds the same table and rule (MeshEditorOverlay.shader, HeatColor):
    /// change both together. Colours are sRGB, as matplotlib gives them.
    /// </summary>
    internal static class DisplacementRamp
    {
        /// <summary>Where on the ramp a displaced vertex starts: a purple that reads against black.</summary>
        internal const float FirstShade = HeatRamp.FirstShade;

        // The table and the rule live in Common since 2.0.107 (HeatRamp), shared with Advanced Shape Transfer's viewer.

        /// <summary>The ramp at <paramref name="t"/> (0 to 1).</summary>
        internal static Color At(float t) => HeatRamp.At(t);

        /// <summary>0 to 1 along the scale for a displacement in metres (not 0: that is black, off the scale).</summary>
        internal static float Position(float metres, float top, bool log) => HeatRamp.Position(metres, top, log, ShapeDisplacement.MicroMetres);

        /// <summary>A displacement's colour: black at exactly 0, else the ramp from <see cref="FirstShade"/>.</summary>
        internal static Color Of(float metres, float top, bool log) => HeatRamp.Of(metres, top, log, ShapeDisplacement.MicroMetres);

        /// <summary>The scale's top: the setting, or the largest displacement (1 mm while nothing is displaced).</summary>
        internal static float Top(ShapeDisplacement field)
        {
            if (!OverlaySettings.DisplacementTopAuto) return Mathf.Max(OverlaySettings.DisplacementTop, 1e-7f);
            return field != null && field.Largest > 0f ? field.Largest : 0.001f;
        }
    }
}
