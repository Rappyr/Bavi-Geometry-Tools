using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// A falloff curve as a small picture (the owner's request of 2026-10-13: the falloff shown as its
    /// curve, front and centre). The centre of the brush is on the left, its edge on the right; the
    /// height is the influence. The picture samples <see cref="Falloff.Evaluate"/>, so it is the curve
    /// the tools use, never a second definition: Random shows irregular steps, Constant a flat line
    /// with a hard drop at the edge.
    ///
    /// | Part | How |
    /// |---|---|
    /// | The line | Anti-aliased, 1.5 points wide (2 on a toolbar-sized icon) at the screen's own scale |
    /// | Under the line | A light fill, so the picture reads as "how much" at a glance |
    /// | Size | Made at the screen's pixels per point, drawn at the point size, so it stays sharp |
    /// | Cache | One texture per curve, size, colour and Soft Ends; made once, kept for the editor's life |
    ///
    /// With <c>soft</c> it draws the curve with Soft Ends (2.0.89, <see cref="Falloff.Soft"/>), as the
    /// geometry tools weigh with it on.
    /// </summary>
    internal static class FalloffCurveTexture
    {
        /// <summary>Samples across the width for the smooth curves; Random takes fewer, to read as steps.</summary>
        const int Samples = 48, RandomSamples = 14;

        static readonly Dictionary<(FalloffType, int, int, Color32, bool), Texture2D> Cache = new Dictionary<(FalloffType, int, int, Color32, bool), Texture2D>();

        /// <summary>The line's colour for the current skin: the label colour.</summary>
        internal static Color LineColor => EditorGUIUtility.isProSkin ? new Color(0.86f, 0.86f, 0.86f) : new Color(0.13f, 0.13f, 0.13f);

        /// <summary>The picture of <paramref name="type"/>, <paramref name="width"/> by <paramref name="height"/> points, in the skin's line colour.</summary>
        internal static Texture2D Get(FalloffType type, int width, int height, bool soft = false) => Get(type, width, height, LineColor, EditorGUIUtility.pixelsPerPoint, soft);

        internal static Texture2D Get(FalloffType type, int width, int height, Color color, float pixelsPerPoint, bool soft = false)
        {
            int w = Mathf.Max(4, Mathf.RoundToInt(width * pixelsPerPoint)), h = Mathf.Max(4, Mathf.RoundToInt(height * pixelsPerPoint));
            var key = (type, w, h, (Color32)color, soft);
            if (Cache.TryGetValue(key, out Texture2D cached) && cached != null) return cached;
            Texture2D made = Make(type, w, h, color, pixelsPerPoint, soft);
            Cache[key] = made;
            return made;
        }

        /// <summary>The curve's points in pixels, left (centre, t = 0) to right (edge, t = 1); y up.</summary>
        internal static List<Vector2> Points(FalloffType type, int w, int h, float pad, bool soft = false)
        {
            float left = pad, right = w - 1 - pad, bottom = pad, top = h - 1 - pad;
            var points = new List<Vector2>();
            int samples = type == FalloffType.Random ? RandomSamples : Samples;
            for (int i = 0; i <= samples; i++)
            {
                float t = i / (float)samples;
                // Random's centre value is 0 by its formula; the picture starts from its first step.
                float v = Falloff.Evaluate(type == FalloffType.Random ? Mathf.Max(t, 0.5f / samples) : t, type, 1f, soft);
                points.Add(new Vector2(Mathf.Lerp(left, right, t), Mathf.Lerp(bottom, top, v)));
            }
            // Constant is full up to the edge, then nothing: draw the drop (soft, it eases down to it).
            if (type == FalloffType.Constant && !soft) points.Add(new Vector2(right, bottom));
            return points;
        }

        static Texture2D Make(FalloffType type, int w, int h, Color color, float pixelsPerPoint, bool soft)
        {
            // Half the line's width: 1.5 points, 2 on a toolbar-sized icon so it holds up small.
            float half = (h / pixelsPerPoint <= 16f ? 1f : 0.75f) * pixelsPerPoint;
            float pad = half + 1f;
            List<Vector2> points = Points(type, w, h, pad, soft);
            var pixels = new Color32[w * h];
            Color32 clear = new Color32((byte)(color.r * 255), (byte)(color.g * 255), (byte)(color.b * 255), 0);
            for (int i = 0; i < pixels.Length; i++) pixels[i] = clear;

            // The fill: under the curve, light.
            const float fillAlpha = 0.16f;
            for (int x = 0; x < w; x++)
            {
                float y = HeightAt(points, x);
                for (int py = Mathf.CeilToInt(pad); py < h && py <= y; py++)
                    pixels[py * w + x].a = (byte)(fillAlpha * 255);
            }

            // The line: coverage by distance to the polyline.
            for (int py = 0; py < h; py++)
                for (int px = 0; px < w; px++)
                {
                    var p = new Vector2(px, py);
                    float d = float.MaxValue;
                    for (int s = 1; s < points.Count; s++) d = Mathf.Min(d, DistanceToSegment(p, points[s - 1], points[s]));
                    float coverage = Mathf.Clamp01(half + 0.5f - d);
                    if (coverage <= 0f) continue;
                    byte a = (byte)(Mathf.Max(coverage, pixels[py * w + px].a / 255f) * 255);
                    pixels[py * w + px].a = a;
                }

            var texture = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = "Falloff " + Falloff.Name(type) + (soft ? " (soft ends)" : ""),
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }

        /// <summary>The curve's height at pixel column <paramref name="x"/> (the last point wins at Constant's drop).</summary>
        static float HeightAt(List<Vector2> points, float x)
        {
            for (int s = 1; s < points.Count; s++)
            {
                Vector2 a = points[s - 1], b = points[s];
                if (x < a.x || x > b.x || b.x <= a.x) continue;
                return Mathf.Lerp(a.y, b.y, (x - a.x) / (b.x - a.x));
            }
            return -1f;
        }

        static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lengthSq = ab.sqrMagnitude;
            float t = lengthSq > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / lengthSq) : 0f;
            return Vector2.Distance(p, a + ab * t);
        }
    }
}
