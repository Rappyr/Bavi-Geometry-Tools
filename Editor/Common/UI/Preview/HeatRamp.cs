using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE DISPLACEMENT HEATMAP'S COLOURS (Docs/32, the owner's choice for the Mesh Editor; shared from 2.0.107 so Advanced
    /// Shape Transfer's viewer shows displacement the same way): exactly 0 is black; anything displaced is on the
    /// "inferno" ramp from deep purple through orange to yellow, whose brightness rises evenly. The ramp starts at
    /// <see cref="FirstShade"/>, not at its own black, so the smallest displacement is never mistaken for none.
    ///
    /// | Scale | Where a displacement d lands on the ramp |
    /// |---|---|
    /// | Logarithmic | (log d − log floor) / (log top − log floor); below the floor (0.01 mm) the first shade |
    /// | Linear | d / top |
    ///
    /// The Mesh Editor's overlay shader holds the same table and rule (MeshEditorOverlay.shader, HeatColor): change both
    /// together. Colours are sRGB, as matplotlib gives them.
    /// </summary>
    public static class HeatRamp
    {
        /// <summary>Where on the ramp a displaced vertex starts: a purple that reads against black.</summary>
        public const float FirstShade = 0.15f;

        /// <summary>The logarithmic scale's floor: 0.01 mm.</summary>
        public const float Floor = 1e-5f;

        // matplotlib's inferno at 0, 0.1, ..., 1.
        static readonly Color[] Inferno =
        {
            new Color(0.0015f, 0.0005f, 0.0139f), new Color(0.0874f, 0.0446f, 0.2248f), new Color(0.2582f, 0.0386f, 0.4065f),
            new Color(0.4163f, 0.0902f, 0.4329f), new Color(0.5783f, 0.1480f, 0.4044f), new Color(0.7357f, 0.2159f, 0.3302f),
            new Color(0.8650f, 0.3168f, 0.2261f), new Color(0.9545f, 0.4687f, 0.0999f), new Color(0.9876f, 0.6453f, 0.0399f),
            new Color(0.9644f, 0.8438f, 0.2734f), new Color(0.9884f, 0.9984f, 0.6449f),
        };

        /// <summary>The ramp at <paramref name="t"/> (0 to 1).</summary>
        public static Color At(float t)
        {
            t = Mathf.Clamp01(t) * 10f;
            int i = Mathf.Min((int)t, 9);
            return Color.Lerp(Inferno[i], Inferno[i + 1], t - i);
        }

        /// <summary>0 to 1 along the scale for a displacement in metres (not 0: that is black, off the scale).</summary>
        public static float Position(float metres, float top, bool log, float floor = Floor)
        {
            if (top <= 0f) return 1f;
            if (!log) return Mathf.Clamp01(metres / top);
            if (top <= floor) return 1f;
            return Mathf.Clamp01((Mathf.Log(Mathf.Max(metres, floor)) - Mathf.Log(floor)) / (Mathf.Log(top) - Mathf.Log(floor)));
        }

        /// <summary>A displacement's colour: black at exactly 0, else the ramp from <see cref="FirstShade"/>.</summary>
        public static Color Of(float metres, float top, bool log, float floor = Floor)
            => metres <= 0f ? Color.black : At(FirstShade + (1f - FirstShade) * Position(metres, top, log, floor));
    }
}
