using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE MESH COLOURS OF A VIEWER (2.0.107, Docs/38). In a picture with a colour key, a colour may name a mesh (the
    /// owner's V-5: Docs/37 rule 11's exception for viewers); everything else in the picture stays grey.
    ///
    /// Eight colours, picked by hand and measured (CIE76 ΔE, sRGB to Lab): every pair at least 36 apart, and each at
    /// least 30 from the greys of the picture (the clothing's, the body's, the see-through body over the background, the
    /// background), the error red, the warning colour and the selection blue (<c>PreviewPaletteTests</c> holds 25 as the
    /// floor). A ninth mesh takes the first colour again; the key's name carries the difference.
    /// </summary>
    public static class PreviewPalette
    {
        static readonly Color32[] Colours =
        {
            new Color32(50, 210, 235, 255),    // cyan
            new Color32(215, 60, 225, 255),    // magenta
            new Color32(160, 215, 50, 255),    // lime
            new Color32(170, 125, 245, 255),   // violet
            new Color32(240, 110, 180, 255),   // pink
            new Color32(40, 150, 70, 255),     // green
            new Color32(140, 240, 190, 255),   // mint
            new Color32(150, 140, 40, 255),    // olive
        };

        public static int Count => Colours.Length;

        /// <summary>The colour of the <paramref name="index"/>-th mesh (from 0; wraps after <see cref="Count"/>).</summary>
        public static Color32 Mesh(int index) => Colours[((index % Colours.Length) + Colours.Length) % Colours.Length];

        // The greys of the picture (dark skin; the viewer's background is Simple Shape Transfer's).
        public static Color32 ClothingGrey => new Color32(191, 191, 191, 255);
        public static Color32 BodyGrey => new Color32(115, 115, 115, 255);
        public static Color Background => EditorGUIUtility.isProSkin ? new Color(0.16f, 0.16f, 0.16f) : new Color(0.72f, 0.72f, 0.72f);

        /// <summary>CIE76 ΔE between two sRGB colours (Lab, D65).</summary>
        public static float DeltaE(Color32 a, Color32 b)
        {
            Vector3 la = Lab(a), lb = Lab(b);
            return Vector3.Distance(la, lb);
        }

        static Vector3 Lab(Color32 c)
        {
            float Lin(byte v)
            {
                float s = v / 255f;
                return s <= 0.04045f ? s / 12.92f : Mathf.Pow((s + 0.055f) / 1.055f, 2.4f);
            }
            float r = Lin(c.r), g = Lin(c.g), b = Lin(c.b);
            float x = (0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.95047f;
            float y = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            float z = (0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.08883f;
            float F(float t) => t > 0.008856f ? Mathf.Pow(t, 1f / 3f) : 7.787f * t + 16f / 116f;
            float fx = F(x), fy = F(y), fz = F(z);
            return new Vector3(116f * fy - 16f, 500f * (fx - fy), 200f * (fy - fz));
        }
    }
}
