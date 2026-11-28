using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// The Scene toolbar's drawn icons (2.0.37; more in 2.0.66 for the compact toolbar; the display toggles' redrawn in 2.0.68), made like
    /// <see cref="FalloffCurveTexture"/>: anti-aliased, at the screen's pixels per point, in the skin's
    /// label colour, made once. Unity's own icons are used where it has one (pivot, Global and Local).
    ///
    /// | Icon | Picture | Why that picture |
    /// |---|---|---|
    /// | Proportional Editing | A dot inside a ring | The selection (the dot) moving what is around it (the ring), as Blender's icon |
    /// | Connected Only | Three dots joined by lines | Only what is joined to the selection or the stroke |
    /// | Vertex, Edge, Face select | A square whose corners, one side, or inside is drawn strong | Blender's select-mode icons: the element picked is the one drawn |
    /// | Symmetry | Two triangles mirrored across a dashed line | One side copied to the other |
    /// | Normal orientation | An arrow standing on a surface line | Along the surface's normal (Unity has Global and Local, not Normal) |
    /// | X-Ray | A cube's outline with its hidden back edges dashed | The drafting sign for hidden lines: X-Ray shows and picks what is behind |
    /// | Wireframe | The cube's edges with two edge loops round it | The mesh's edges |
    /// | All Vertices | Nine dots in a grid | A dot on every vertex |
    /// | Position Info | An origin dot with X, Y and Z axes | Where the selection is, as Blender's transform gizmo |
    /// | Vertex Weights | Three meters filled part way, fullest at the top | One bar per bone, largest first; a weight is a share of 0..1 |
    /// | Group Weights | A face painted in three bands, strong to faint; on Dots, the face empty with nine fading dots | One group's weight fading across a mesh |
    /// | Shape Heatmap | The cube with a stepped tint round one corner, the rest empty | How far each vertex moved; what did not move stays black |
    ///
    /// The display toggles' icons (X-Ray to Shape Heatmap) are the owner's pick, icon by icon, from three
    /// drawn sets that were blind-tested at 16 px (2.0.68). X-Ray, Wireframe and the heatmap share one cube; its
    /// edges that are only context are drawn at 60 %, the toggle's subject at full strength.
    /// </summary>
    internal static class ToolbarIconTexture
    {
        internal enum Kind { Proportional, Connected, VertexMode, EdgeMode, FaceMode, Symmetry, OrientNormal,
            XRay, Wireframe, AllVertices, PositionInfo, WeightInfo, Heatmap, GroupWeights, GroupWeightDots }

        static readonly Dictionary<(Kind, int, Color32), Texture2D> Cache = new Dictionary<(Kind, int, Color32), Texture2D>();

        /// <summary>The icon, <paramref name="size"/> points square.</summary>
        internal static Texture2D Get(Kind kind, int size = 16) => Get(kind, size, FalloffCurveTexture.LineColor, EditorGUIUtility.pixelsPerPoint);

        internal static Texture2D Get(Kind kind, int size, Color color, float pixelsPerPoint)
        {
            int n = Mathf.Max(8, Mathf.RoundToInt(size * pixelsPerPoint));
            var key = (kind, n, (Color32)color);
            if (Cache.TryGetValue(key, out Texture2D cached) && cached != null) return cached;
            Texture2D made = Make(kind, n, color);
            Cache[key] = made;
            return made;
        }

        static Texture2D Make(Kind kind, int n, Color color)
        {
            float s = n / 16f;   // the drawing is laid out on a 16-unit square
            var pixels = new Color32[n * n];
            for (int py = 0; py < n; py++)
                for (int px = 0; px < n; px++)
                {
                    var p = new Vector2(px + 0.5f, py + 0.5f) / s;   // in drawing units
                    float d = Distance(kind, p);
                    // d is a signed distance in drawing units; one pixel of softening. The fill is faint ink under it.
                    float coverage = Mathf.Max(FillCov(d, s), Mathf.Clamp01(Fill(kind, p, s)));
                    pixels[py * n + px] = new Color32((byte)(color.r * 255), (byte)(color.g * 255), (byte)(color.b * 255), (byte)(coverage * 255));
                }
            var texture = new Texture2D(n, n, TextureFormat.RGBA32, false)
            {
                name = "Toolbar " + kind,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }

        static float Distance(Kind kind, Vector2 p)
        {
            switch (kind)
            {
                case Kind.Proportional: return Proportional(p);
                case Kind.Connected: return Connected(p);
                case Kind.VertexMode: return Mathf.Min(Outline(p, 0.45f), Corners(p, 2.1f));
                case Kind.EdgeMode: return Mathf.Min(Outline(p, 0.45f), Segment(p, new Vector2(3f, 3f), new Vector2(3f, 13f)) - 1.3f);
                case Kind.FaceMode: return Outline(p, 0.9f);
                case Kind.Symmetry: return Symmetry(p);
                case Kind.OrientNormal: return OrientNormal(p);
                case Kind.XRay:
                    // The cube's silhouette, and its hidden back edges in 2-pixel dashes, as drafting draws hidden lines.
                    return Mathf.Min(Edges(p, CubeOuter) - 0.5f, Cells(p, HiddenDashes));
                case Kind.Wireframe:
                    // Every visible edge of the cube, and two edge loops round it.
                    return Mathf.Min(Mathf.Min(Edges(p, CubeVisible), Edges(p, CubeLoops)) - 0.5f, Cells(p, LoopSteps));
                case Kind.AllVertices:
                {
                    float best = 1e3f;
                    for (int i = 0; i < 3; i++)
                        for (int j = 0; j < 3; j++)
                            best = Mathf.Min(best, Vector2.Distance(p, new Vector2(3f + 5f * i, 3f + 5f * j)));
                    return best - 1.55f;
                }
                case Kind.PositionInfo: return PositionInfo(p);
                case Kind.WeightInfo:
                    // Three meters filled part way, fullest at the top (their tracks are the fill).
                    return Mathf.Min(Mathf.Min(Px(p, 1, 12, 11, 14), Px(p, 1, 7, 7, 9)), Px(p, 1, 2, 4, 4));
                case Kind.Heatmap: return Edges(p, CubeFront) - 0.5f;   // the tint is the fill
                case Kind.GroupWeights:
                case Kind.GroupWeightDots: return Outline(p, 0.45f);   // a face, a weight painted across it (or its dots) is the fill
            }
            return 1e3f;
        }

        // Faint ink under the strokes, as coverage: fills, meter tracks, and the cube's context edges.
        static float Fill(Kind kind, Vector2 p, float s)
        {
            switch (kind)
            {
                case Kind.FaceMode: return 0.45f * FillCov(Box(p, 3f, 3f, 13f, 13f), s);
                case Kind.XRay: return Context(p, s, CubeInner);
                case Kind.WeightInfo:
                    // Each meter's full-width track: a weight is a share of 0..1.
                    return 0.3f * FillCov(Mathf.Min(Mathf.Min(Px(p, 1, 12, 14, 14), Px(p, 1, 7, 14, 9)), Px(p, 1, 2, 14, 4)), s);
                case Kind.Heatmap: return HeatmapTint(p, s);
                case Kind.GroupWeights:
                {
                    // Group Weights (2026-11-25): the front face painted in three bands, full on the left to none on the
                    // right, as a weight fades across a mesh; off the edges so they show through.
                    float step = p.x < 6.3f ? 1f : p.x < 9.7f ? 0.55f : 0.2f;
                    return step * FillCov(Box(p, 3f, 3f, 13f, 13f), s);
                }
                case Kind.GroupWeightDots:
                {
                    // Group Weights on Dots: the same face left empty, a dot on each of its nine vertices, fading as the
                    // bands do.
                    float step = p.x < 6.3f ? 1f : p.x < 9.7f ? 0.65f : 0.35f;
                    float best = 1e3f;
                    for (int i = 0; i < 3; i++)
                        for (int j = 0; j < 3; j++)
                            best = Mathf.Min(best, Vector2.Distance(p, new Vector2(5f + 3f * i, 5f + 3f * j)));
                    return step * FillCov(best - 0.95f, s);
                }
            }
            return 0f;
        }

        static float FillCov(float d, float s) => Mathf.Clamp01(0.5f - d * s);

        // ── The cube of X-Ray, Wireframe and Shape Heatmap (2.0.68) ──
        // The front square A B C D (2.5 to 10.5) and the back square E F G H, 3 up and right; E (back, bottom,
        // left) is the hidden corner. The edges run on .5 or at 45 degrees, so they land on whole pixels at 16 px.
        static readonly Vector2 CubeA = new Vector2(2.5f, 2.5f), CubeB = new Vector2(10.5f, 2.5f), CubeC = new Vector2(10.5f, 10.5f), CubeD = new Vector2(2.5f, 10.5f);
        static readonly Vector2 CubeE = new Vector2(5.5f, 5.5f), CubeF = new Vector2(13.5f, 5.5f), CubeG = new Vector2(13.5f, 13.5f), CubeH = new Vector2(5.5f, 13.5f);

        // Edges as pairs of ends.
        static readonly Vector2[] CubeFront = { CubeA, CubeB, CubeB, CubeC, CubeC, CubeD, CubeD, CubeA };
        static readonly Vector2[] CubeRear = { CubeD, CubeH, CubeH, CubeG, CubeG, CubeF, CubeF, CubeB, CubeC, CubeG };   // visible, not on the front face
        static readonly Vector2[] CubeVisible = { CubeA, CubeB, CubeB, CubeC, CubeC, CubeD, CubeD, CubeA, CubeD, CubeH, CubeH, CubeG, CubeG, CubeF, CubeF, CubeB, CubeC, CubeG };
        static readonly Vector2[] CubeOuter = { CubeA, CubeB, CubeB, CubeF, CubeF, CubeG, CubeG, CubeH, CubeH, CubeD, CubeD, CubeA };   // the silhouette
        static readonly Vector2[] CubeInner = { CubeC, CubeD, CubeC, CubeB, CubeC, CubeG };   // the near corner's edges, inside the silhouette
        static readonly Vector2[] CubeLoops = { new Vector2(6.5f, 2.5f), new Vector2(6.5f, 10.5f), new Vector2(2.5f, 6.5f), new Vector2(10.5f, 6.5f) };
        static readonly Vector2[] CubeSilhouette = { CubeA, CubeB, CubeF, CubeG, CubeH, CubeD };

        // Whole pixels: the hidden edges' dashes from E (touching H and F), and the loops' 45-degree steps.
        static readonly Vector2Int[] HiddenDashes =
        {
            new Vector2Int(4, 4), new Vector2Int(5, 5), new Vector2Int(5, 6), new Vector2Int(5, 8), new Vector2Int(5, 9), new Vector2Int(5, 11),
            new Vector2Int(5, 12), new Vector2Int(6, 5), new Vector2Int(8, 5), new Vector2Int(9, 5), new Vector2Int(11, 5), new Vector2Int(12, 5),
        };
        static readonly Vector2Int[] LoopSteps = { new Vector2Int(7, 11), new Vector2Int(8, 12), new Vector2Int(11, 7), new Vector2Int(12, 8) };

        // The alpha of cube edges that are only context, the same in every icon.
        const float ContextAlpha = 0.6f;

        static float Context(Vector2 p, float s, Vector2[] edges) => ContextAlpha * FillCov(Edges(p, edges) - 0.5f, s);

        // The near corner C moved: a tint in hard steps (full, half, a fifth) spreads from it across all three
        // faces, off the edges so they show through; the rest did not move and stays empty, as 0 stays black.
        // One field across the faces cannot be read as lighting, which would change per face.
        static float HeatmapTint(Vector2 p, float s)
        {
            float r = Vector2.Distance(p, CubeC);
            float step = r < 2.5f ? 1f : r < 4.5f ? 0.5f : r < 6.5f ? 0.2f : 0f;
            float inside = FillCov(Mathf.Max(Polygon(p, CubeSilhouette), 0.5f - Edges(p, CubeVisible)), s);
            return Mathf.Max(Context(p, s, CubeRear), inside * step);
        }

        // Distance to the nearest edge (unsigned), the edges given as pairs of ends.
        static float Edges(Vector2 p, Vector2[] ends)
        {
            float best = 1e3f;
            for (int i = 0; i + 1 < ends.Length; i += 2) best = Mathf.Min(best, Segment(p, ends[i], ends[i + 1]));
            return best;
        }

        // Whole pixels at 16 px: cell (x, y) is the unit square from (x, y) to (x + 1, y + 1). For dashes and
        // 45-degree steps that must stay crisp at 1x.
        static float Cells(Vector2 p, Vector2Int[] cells)
        {
            float best = 1e3f;
            foreach (Vector2Int c in cells) best = Mathf.Min(best, Box(p, c.x, c.y, c.x + 1f, c.y + 1f));
            return best;
        }

        // Pixel columns c0 to c1 and rows r0 to r1, both inclusive, filled: crisp at 1x.
        static float Px(Vector2 p, int c0, int r0, int c1, int r1) => Box(p, c0, r0, c1 + 1f, r1 + 1f);

        // Signed distance to a filled polygon (negative inside; even-odd test).
        static float Polygon(Vector2 p, Vector2[] points)
        {
            float d = 1e3f;
            bool inside = false;
            for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
            {
                Vector2 a = points[i], b = points[j];
                d = Mathf.Min(d, Segment(p, b, a));
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }
            return inside ? -d : d;
        }

        // The square from (3, 3) to (13, 13): its outline at half width w, its corners as dots of radius r.
        static float Outline(Vector2 p, float w) => Mathf.Abs(Box(p, 3f, 3f, 13f, 13f)) - w;

        static float Corners(Vector2 p, float r) => Mathf.Min(
            Mathf.Min(Vector2.Distance(p, new Vector2(3f, 3f)), Vector2.Distance(p, new Vector2(13f, 3f))),
            Mathf.Min(Vector2.Distance(p, new Vector2(3f, 13f)), Vector2.Distance(p, new Vector2(13f, 13f)))) - r;

        // Signed distance to an axis-aligned box (negative inside).
        static float Box(Vector2 p, float x0, float y0, float x1, float y1)
        {
            var c = new Vector2((x0 + x1) * 0.5f, (y0 + y1) * 0.5f);
            var h = new Vector2((x1 - x0) * 0.5f, (y1 - y0) * 0.5f);
            Vector2 d = new Vector2(Mathf.Abs(p.x - c.x) - h.x, Mathf.Abs(p.y - c.y) - h.y);
            return new Vector2(Mathf.Max(d.x, 0f), Mathf.Max(d.y, 0f)).magnitude + Mathf.Min(Mathf.Max(d.x, d.y), 0f);
        }

        // Two triangles pointing away from a dashed vertical line through the middle.
        static float Symmetry(Vector2 p)
        {
            float left = Triangle(p, new Vector2(5.9f, 4.2f), new Vector2(5.9f, 11.8f), new Vector2(1.2f, 8f));
            float right = Triangle(p, new Vector2(10.1f, 4.2f), new Vector2(10.1f, 11.8f), new Vector2(14.8f, 8f));
            // The mirror line: dashes of length 2 every 3.2 units along x = 8, thin, apart from both triangles.
            float dash = 1e3f;
            for (float y = 1.2f; y < 15f; y += 3.2f) dash = Mathf.Min(dash, Segment(p, new Vector2(8f, y), new Vector2(8f, y + 1.9f)) - 0.5f);
            return Mathf.Min(Mathf.Min(left, right), dash);
        }

        // An arrow standing on a surface line: the line along y = 3, the shaft up the middle, the head at the top.
        static float OrientNormal(Vector2 p)
        {
            float surface = Segment(p, new Vector2(1.5f, 3f), new Vector2(14.5f, 3f)) - 0.75f;
            float shaft = Segment(p, new Vector2(8f, 3f), new Vector2(8f, 10.5f)) - 0.7f;
            float head = Triangle(p, new Vector2(4.6f, 9.4f), new Vector2(11.4f, 9.4f), new Vector2(8f, 14.4f));
            return Mathf.Min(surface, Mathf.Min(shaft, head));
        }

        // An object origin with its X and Y axes and, at 45 degrees with its head seen end-on, Z, as Blender's
        // transform gizmo (2.0.68).
        static float PositionInfo(Vector2 p)
        {
            var o = new Vector2(4.5f, 4.5f);
            float axes = Mathf.Min(Mathf.Min(Segment(p, o, new Vector2(12f, 4.5f)), Segment(p, o, new Vector2(4.5f, 12f))),
                Segment(p, o, new Vector2(8.5f, 8.5f))) - 0.5f;
            float heads = Mathf.Min(Mathf.Min(
                    Triangle(p, new Vector2(12f, 1.5f), new Vector2(12f, 7.5f), new Vector2(15f, 4.5f)),     // X
                    Triangle(p, new Vector2(1.5f, 12f), new Vector2(7.5f, 12f), new Vector2(4.5f, 15f))),    // Y
                Triangle(p, new Vector2(7.3f, 11f), new Vector2(11f, 11f), new Vector2(11f, 7.3f)));         // Z
            float origin = Box(p, 3.7f, 3.7f, 5.3f, 5.3f) - 0.7f;   // 3 units square, corners rounded by 0.7
            return Mathf.Min(Mathf.Min(axes, heads), origin);
        }

        // Signed distance to a triangle (negative inside).
        static float Triangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d = Mathf.Min(Segment(p, a, b), Mathf.Min(Segment(p, b, c), Segment(p, c, a)));
            float s1 = Cross(b - a, p - a), s2 = Cross(c - b, p - b), s3 = Cross(a - c, p - c);
            bool inside = (s1 >= 0f && s2 >= 0f && s3 >= 0f) || (s1 <= 0f && s2 <= 0f && s3 <= 0f);
            return inside ? -d : d;
        }

        static float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;

        // A ring of radius 6.2 and width 1.4 around a dot of radius 2.4, centred.
        static float Proportional(Vector2 p)
        {
            float r = Vector2.Distance(p, new Vector2(8f, 8f));
            float ring = Mathf.Abs(r - 6.2f) - 0.7f;
            float dot = r - 2.4f;
            return Mathf.Min(ring, dot);
        }

        // Three dots (radius 1.9) joined by two lines (width 1.3): bottom left, top middle, bottom right.
        static float Connected(Vector2 p)
        {
            Vector2 a = new Vector2(3f, 4f), b = new Vector2(8f, 12.2f), c = new Vector2(13f, 4f);
            float dots = Mathf.Min(Vector2.Distance(p, a), Mathf.Min(Vector2.Distance(p, b), Vector2.Distance(p, c))) - 1.9f;
            float lines = Mathf.Min(Segment(p, a, b), Segment(p, b, c)) - 0.65f;
            return Mathf.Min(dots, lines);
        }

        static float Segment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return Vector2.Distance(p, a + ab * t);
        }
    }
}
