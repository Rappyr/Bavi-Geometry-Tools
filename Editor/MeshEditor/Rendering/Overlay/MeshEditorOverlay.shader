Shader "Hidden/MeshEditor/Overlay"
{
    // The Mesh Editor's overlay, drawn from GPU buffers (Docs/23-overlay-and-selection.md).
    // Geometry lives in structured buffers uploaded when it changes; every primitive is expanded
    // from SV_VertexID, so a repaint costs a few draw calls and no work per vertex on the CPU.
    //
    // | Pass | Draws |
    // |---|---|
    // | 0, 1 | Edges as pixel lines: depth-tested against the scene, then "always" (X-ray, or the session's own depth) |
    // | 2, 3 | Edges as smooth lines of a set width, the same two ways |
    // | 4, 5 | Faces (triangles): the selected ones filled |
    // | 6, 7 | Vertex dots: round, coloured by the rules of the compute pass they replace |
    // | 8 | The session's depth: 1 / view depth of its own triangles into a float target |
    // | 9, 10 | Faces shaded in the group weights' ramp, while weights are shown |
    // | 11, 12 | The surface itself, plain solid, while elements are hidden (Docs/30): the renderer is off then |
    // | 13, 14 | The shape displacement heatmap (Docs/32): a tint over the faces, black where nothing moved |
    //
    // HIDDEN ELEMENTS (Docs/30). A hidden vertex has flag 2, hidden edges and triangles are bit
    // words; no pass draws them, and the session depth (pass 8) leaves hidden faces out, so they
    // hide nothing.
    //
    // WHAT HIDES THE OVERLAY. Passes 0, 2, 4, 6, 9 test against the scene's depth, as before. Passes
    // 1, 3, 5, 7, 10 test nothing (X-ray), or, with _SessionDepthTest, the depth of the session's own
    // triangles drawn by pass 8 (the owner's decision of 2026-10-09: only the meshes being edited
    // hide the overlay, which is also what picking tests). Blend, ZWrite and Cull are those of the
    // GL paths these replace (SrcAlpha, OneMinusSrcAlpha), and colours arrive unconverted, as
    // GL.Color passed them.

    CGINCLUDE
    #include "UnityCG.cginc"

    StructuredBuffer<float3> _Positions;      // the picture's welded positions, in its source space
    StructuredBuffer<uint2> _Edges;           // SurfaceTopology's edges: welded ends
    StructuredBuffer<uint> _Triangles;        // SurfaceTopology's corners: three welded vertices per triangle
    StructuredBuffer<uint> _VertexFlags;      // per welded vertex: 1 selected, 2 hidden, 4 clipping, 8 mirror partner
    StructuredBuffer<float2> _Tint;           // per welded vertex: proportional weight, its mirror's
    StructuredBuffer<float> _Weights;         // per welded vertex: the displayed group weight
    StructuredBuffer<uint> _PaletteIndex;     // per welded vertex: the mirror debug view's colour
    StructuredBuffer<uint> _EdgeSelection;    // bit words: selected edges (edge and face mode)
    StructuredBuffer<uint> _TriangleSelection;// bit words: selected triangles (face mode; every mode while polygons are known)
    StructuredBuffer<uint> _EdgeDiagonal;     // bit words: edges inside one polygon of the source file (Docs/25)
    StructuredBuffer<uint> _HiddenEdges;      // bit words: hidden edges (Docs/30)
    StructuredBuffer<uint> _HiddenTriangles;  // bit words: hidden triangles
    StructuredBuffer<float> _Displacement;    // per welded vertex: the edited shape's displacement, metres in the world (Docs/32)
    Texture2D<float> _SessionDepth;           // pass 8's output: 1 / view depth, 0 where nothing

    float4x4 _ObjectToWorld;
    float4 _Color;
    float4 _Viewport;                         // width px, height px, 2 / width, 2 / height
    float3 _CamPos;
    float3 _CamForward;
    float _Ortho;
    float _NearW;
    float _Width;
    float _DepthBias;
    float _SessionDepthTest;
    float _DepthAbs;                          // the session test's tolerance: absolute (world units)
    float _DepthRel;                          // and relative to the depth
    float _EdgeFilter;                        // 0 every edge, 1 selected edges only
    float _Mode;                              // the select mode: 0 vertex, 1 edge, 2 face
    float _HideDiagonals;                     // 1: edges inside a polygon are not drawn (Blender has no such edge)
    float _FacesFromBits;                     // 1: the face set is kept in every mode (polygons known); read it, not the vertex flags
    float _AnyHidden;                         // 1: some elements are hidden; read the hidden bits

    static const float4 kRejected = float4(-2, -2, 0.5, 1);   // outside the clip volume: no fragments

    float3 WorldOf(uint v) { return mul(_ObjectToWorld, float4(_Positions[v], 1)).xyz; }

    float3 TowardCamera(float3 pw)
    {
        if (_DepthBias <= 0) return pw;
        if (_Ortho > 0.5) return pw - _CamForward * (dot(pw - _CamPos, _CamForward) * _DepthBias);
        return pw + (_CamPos - pw) * _DepthBias;
    }

    float ViewDepth(float3 pw) { return dot(pw - _CamPos, _CamForward); }

    bool Bit(StructuredBuffer<uint> words, uint i) { return (words[i >> 5] & (1u << (i & 31u))) != 0; }

    bool VertexSelected(uint v) { return (_VertexFlags[v] & 1u) != 0; }

    bool EdgeSelected(uint e, uint2 ends)
    {
        if (_Mode < 0.5) return VertexSelected(ends.x) && VertexSelected(ends.y);
        return Bit(_EdgeSelection, e);
    }

    bool HiddenDiagonal(uint e) { return _HideDiagonals > 0.5 && Bit(_EdgeDiagonal, e); }

    bool EdgeHidden(uint e) { return _AnyHidden > 0.5 && Bit(_HiddenEdges, e); }
    bool TriangleHidden(uint t) { return _AnyHidden > 0.5 && Bit(_HiddenTriangles, t); }

    bool TriangleSelected(uint t)
    {
        if (_Mode > 1.5 || _FacesFromBits > 0.5) return Bit(_TriangleSelection, t);
        return VertexSelected(_Triangles[t * 3]) && VertexSelected(_Triangles[t * 3 + 1]) && VertexSelected(_Triangles[t * 3 + 2]);
    }

    // The session test: hidden when this point lies behind the session's own surface at its pixel,
    // by more than the tolerance plus "reach" pixels of the surface's slope there. A face's
    // fragment lies on its own surface exactly where the surface was sampled (reach 0, and the
    // tolerance is only rounding): a surface behind it never shows through, however close. An edge
    // or a dot lies up to about half a pixel from where its surface was sampled, so it needs that
    // much of the slope (the depth change across a pixel, from the neighbouring pixels: the larger
    // one-sided change along each axis, then their length). Until 2.0.61 a flat 1 mm let a thin
    // shell's inside show through; until 2.0.63 faces had a pixel of slope and a pull toward the
    // camera as well, so at half a metre a surface 1 to 2 mm behind could show its tint through.
    static const int2 kAround[4] = { int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1) };

    float _Reach;   // per draw: 0 for faces, about half a pixel for lines and dots (OverlayRenderer.DepthRule)
    float _SlopeByMax;   // 1: the 2.0.62 rule, the larger change only (OverlayRenderer.LegacyDepthTest, to compare)

    bool HiddenBySession(int2 pixel, float depth, float reach)
    {
        if (_SessionDepthTest < 0.5) return false;
        float inverse = _SessionDepth.Load(int3(pixel, 0));
        if (inverse <= 0) return false;
        float surface = 1.0 / inverse;
        float slope = 0;
        if (reach > 0)
        {
            uint width, height;
            _SessionDepth.GetDimensions(width, height);
            int2 last = int2(width, height) - 1;
            float2 change = 0;
            for (int k = 0; k < 4; k++)
            {
                float n = _SessionDepth.Load(int3(clamp(pixel + kAround[k], 0, last), 0));
                if (n <= 0) continue;
                float d = abs(1.0 / n - surface);
                if (k < 2) change.x = max(change.x, d); else change.y = max(change.y, d);
            }
            slope = _SlopeByMax > 0.5 ? max(change.x, change.y) : length(change);
        }
        return depth > surface + max(_DepthAbs, surface * _DepthRel) + reach * slope;
    }

    // The render target pixel a clip position lands on, as the rasteriser numbers them.
    int2 PixelOf(float4 clip)
    {
        float2 ndc = clip.xy / clip.w;
        #if UNITY_UV_STARTS_AT_TOP
            return int2((ndc.x * 0.5 + 0.5) * _Viewport.x, (0.5 - ndc.y * 0.5) * _Viewport.y);
        #else
            return int2((ndc.x * 0.5 + 0.5) * _Viewport.x, (ndc.y * 0.5 + 0.5) * _Viewport.y);
        #endif
    }

    // ── Edges ──

    struct LineV2F { float4 pos : SV_POSITION; float depth : TEXCOORD0; };

    LineV2F vertLine(uint id : SV_VertexID)
    {
        uint e = id >> 1;
        uint2 ends = _Edges[e];
        LineV2F o;
        if (HiddenDiagonal(e) || EdgeHidden(e) || (_EdgeFilter > 0.5 && !EdgeSelected(e, ends))) { o.pos = kRejected; o.depth = 0; return o; }
        float3 pw = TowardCamera(WorldOf((id & 1u) ? ends.y : ends.x));
        o.pos = mul(UNITY_MATRIX_VP, float4(pw, 1));
        o.depth = ViewDepth(pw);
        return o;
    }

    float4 fragLine(LineV2F i) : SV_Target
    {
        if (HiddenBySession(int2(i.pos.xy), i.depth, _Reach)) discard;
        return _Color;
    }

    struct QuadV2F { float4 pos : SV_POSITION; float across : TEXCOORD0; float halfWidth : TEXCOORD1; float depth : TEXCOORD2; };

    static const uint kEnd[6] = { 0, 0, 1, 1, 0, 1 };
    static const float kSide[6] = { -1, 1, -1, -1, 1, 1 };

    QuadV2F vertQuad(uint id : SV_VertexID)
    {
        uint e = id / 6u;
        uint corner = id - e * 6u;
        uint2 ends = _Edges[e];
        QuadV2F o;
        o.across = 0;
        o.halfWidth = 1;
        o.depth = 0;
        if (HiddenDiagonal(e) || EdgeHidden(e) || (_EdgeFilter > 0.5 && !EdgeSelected(e, ends))) { o.pos = kRejected; return o; }
        float3 w0 = TowardCamera(WorldOf(ends.x));
        float3 w1 = TowardCamera(WorldOf(ends.y));
        float4 p0 = mul(UNITY_MATRIX_VP, float4(w0, 1));
        float4 p1 = mul(UNITY_MATRIX_VP, float4(w1, 1));
        // An end behind the near plane is moved onto it first, or the quad would project through
        // the camera and streak across the view.
        if (_Ortho < 0.5)
        {
            if (p0.w < _NearW && p1.w < _NearW) { o.pos = kRejected; return o; }
            if (p0.w < _NearW) p0 = lerp(p0, p1, (_NearW - p0.w) / (p1.w - p0.w));
            else if (p1.w < _NearW) p1 = lerp(p1, p0, (_NearW - p1.w) / (p0.w - p1.w));
        }
        float2 s0 = p0.xy / p0.w * _Viewport.xy;
        float2 s1 = p1.xy / p1.w * _Viewport.xy;
        float2 along = s1 - s0;
        float len = length(along);
        along = len > 1e-5 ? along / len : float2(1, 0);
        float2 normal = float2(-along.y, along.x);
        float halfWidth = _Width * 0.5 + 1.0;
        float4 p = kEnd[corner] ? p1 : p0;
        p.xy += normal * (kSide[corner] * halfWidth) * _Viewport.zw * p.w;
        o.pos = p;
        o.across = kSide[corner] * halfWidth;
        o.halfWidth = halfWidth;
        o.depth = ViewDepth(kEnd[corner] ? w1 : w0);
        return o;
    }

    float4 fragQuad(QuadV2F i) : SV_Target
    {
        // A smooth line's fragment knows how far across the line it is: that many pixels from the edge.
        if (HiddenBySession(int2(i.pos.xy), i.depth, abs(i.across) + 0.5)) discard;
        return float4(_Color.rgb, _Color.a * saturate(i.halfWidth - abs(i.across)));
    }

    // ── Faces ──

    LineV2F vertFace(uint id : SV_VertexID)
    {
        uint t = id / 3u;
        LineV2F o;
        if (TriangleHidden(t) || !TriangleSelected(t)) { o.pos = kRejected; o.depth = 0; return o; }
        float3 pw = TowardCamera(WorldOf(_Triangles[id]));
        o.pos = mul(UNITY_MATRIX_VP, float4(pw, 1));
        o.depth = ViewDepth(pw);
        return o;
    }

    // ── Vertex dots: the rules of VertexDots.compute, ported ──

    float4 _SelectedColor, _ActiveColor, _ClippingColor, _MirrorColor, _UnselectedColor;
    float4 _PaletteColors[16];
    float _ShowAll, _ShowWeights, _UsePalette, _DotPixels, _ActiveVertex;

    float4 WeightToColor(float w)
    {
        if (w <= 0.0) return float4(0.0, 0.0, 0.0, 0.25);
        if (w >= 1.0) return float4(0.85, 0.55, 0.65, 1.0);
        if (w < 0.25) return lerp(float4(0, 0, 1, 1), float4(0, 1, 1, 1), w / 0.25);
        if (w < 0.5) return lerp(float4(0, 1, 1, 1), float4(0, 1, 0, 1), (w - 0.25) / 0.25);
        if (w < 0.75) return lerp(float4(0, 1, 0, 1), float4(1, 1, 0, 1), (w - 0.5) / 0.25);
        return lerp(float4(1, 1, 0, 1), float4(1, 0, 0, 1), (w - 0.75) / 0.25);
    }

    float OutlineSizeMul(float baseSizeMul, float strength)
    {
        return max(baseSizeMul + 0.25, baseSizeMul * (1.18 + 0.22 * saturate(strength)));
    }

    struct DotV2F
    {
        float4 pos : SV_POSITION;
        float4 color : COLOR0;
        float4 outline : COLOR1;
        float2 offset : TEXCOORD0;   // pixels from the dot's centre
        float2 radii : TEXCOORD1;    // x: the dot, y: the outline ring (0 for none)
    };

    static const float2 kCorner[6] = { float2(-1, -1), float2(-1, 1), float2(1, 1), float2(1, 1), float2(1, -1), float2(-1, -1) };

    DotV2F vertDot(uint id : SV_VertexID)
    {
        uint v = id / 6u;
        uint corner = id - v * 6u;
        DotV2F o;
        o.color = 0; o.outline = 0; o.offset = 0; o.radii = 0;
        o.pos = kRejected;

        uint flags = _VertexFlags[v];
        if ((flags & 2u) != 0) return o;   // hidden
        bool selected = (flags & 1u) != 0;
        bool active = (float)v == _ActiveVertex;
        bool clipping = (flags & 4u) != 0;
        bool mirror = (flags & 8u) != 0;
        float2 tint = _Tint[v];
        float weight = _ShowWeights > 0.5 ? _Weights[v] : 0;
        // In edge and face mode the selection is drawn on the edges and faces, not the dots.
        if (_Mode > 0.5) { selected = false; active = false; }

        float4 color;
        float sizeMul;
        float4 outline = 0;
        float outlineMul = 0;
        if (_UsePalette > 0.5)
        {
            color = _PaletteColors[_PaletteIndex[v] & 15u];
            sizeMul = 3.5 / 3.0;
        }
        else
        {
            bool any = selected || active || clipping || mirror || tint.x > 0.000001 || tint.y > 0.000001
                || (_ShowWeights > 0.5 && weight > 0.000001);
            if (_ShowAll < 0.5 && !any) return o;
            if (_Mode > 0.5 && _ShowAll < 0.5 && !any) return o;

            if (active) { color = _ActiveColor; sizeMul = 1.5; }
            else if (clipping) { color = _ClippingColor; sizeMul = 1.3; }
            else if (selected) { color = _SelectedColor; sizeMul = 1.2; }
            else if (mirror) { color = _MirrorColor; sizeMul = 1.2; }
            else if (tint.y > 0.000001) { color = lerp(_UnselectedColor, _MirrorColor, tint.y); sizeMul = 1.0 + 0.2 * tint.y; }
            else if (tint.x > 0.000001) { color = lerp(_UnselectedColor, _SelectedColor, tint.x); sizeMul = 1.0 + 0.2 * tint.x; }
            else if (_ShowWeights > 0.5) { color = WeightToColor(weight); sizeMul = weight > 0.000001 ? 1.0 : 0.8; }
            else { color = _UnselectedColor; sizeMul = 1.0; }

            // The weight view: the heatmap dot, with the state as a ring around it (the compute
            // pass drew a second, larger dot underneath).
            if (_ShowWeights > 0.5 && !active && !clipping)
            {
                float baseSizeMul = weight > 0.0 ? 1.0 : 0.8;
                if (selected) { outline = _SelectedColor; outlineMul = OutlineSizeMul(baseSizeMul, 1.0); }
                else if (mirror) { outline = _MirrorColor; outlineMul = OutlineSizeMul(baseSizeMul, 1.0); }
                else if (tint.y > 0.000001) { outline = _MirrorColor; outline.a *= lerp(0.35, 0.95, saturate(tint.y)); outlineMul = OutlineSizeMul(baseSizeMul, tint.y); }
                else if (tint.x > 0.000001) { outline = _SelectedColor; outline.a *= lerp(0.35, 0.95, saturate(tint.x)); outlineMul = OutlineSizeMul(baseSizeMul, tint.x); }
                color = WeightToColor(weight);
                sizeMul = baseSizeMul;
            }
        }

        float3 pw = TowardCamera(WorldOf(v));
        float4 centre = mul(UNITY_MATRIX_VP, float4(pw, 1));
        if (_Ortho < 0.5 && centre.w < _NearW) return o;
        if (HiddenBySession(PixelOf(centre), ViewDepth(pw), _Reach)) return o;

        float radius = _DotPixels * sizeMul;
        float ring = outlineMul > 0 ? _DotPixels * outlineMul : 0;
        float extent = max(radius, ring) + 1.0;
        float2 c = kCorner[corner];
        o.pos = centre;
        o.pos.xy += c * extent * _Viewport.zw * centre.w;
        o.color = color;
        o.outline = outline;
        o.offset = c * extent;
        o.radii = float2(radius, ring);
        return o;
    }

    float4 fragDot(DotV2F i) : SV_Target
    {
        float d = length(i.offset);
        float outer = max(i.radii.x, i.radii.y);
        float4 c = (i.radii.y > 0 && d > i.radii.x) ? i.outline : i.color;
        c.a *= saturate(outer - d + 0.5);
        if (c.a <= 0) discard;
        return c;
    }

    // ── The group weights on the faces ──

    float _FaceShade;   // how much a face turned away from the view is darkened: 0 not at all

    // The dots' ramp, so a face shows the colour its painted corners show. An unweighted face
    // is dark blue rather than see-through, so the whole surface reads as painted or not.
    float4 WeightToFaceColor(float w)
    {
        if (w <= 0.0) return float4(0.0, 0.0, 0.45, 1.0);
        return WeightToColor(w >= 0.9999 ? 1.0 : w);
    }

    struct WeightV2F { float4 pos : SV_POSITION; float weight : TEXCOORD0; float depth : TEXCOORD1; float3 world : TEXCOORD2; };

    WeightV2F vertWeightFace(uint id : SV_VertexID)
    {
        uint v = _Triangles[id];
        WeightV2F o;
        o.world = WorldOf(v);
        float3 pw = TowardCamera(o.world);
        o.pos = TriangleHidden(id / 3u) ? kRejected : mul(UNITY_MATRIX_VP, float4(pw, 1));
        o.depth = ViewDepth(pw);
        o.weight = _Weights[v];
        return o;
    }

    float4 fragWeightFace(WeightV2F i) : SV_Target
    {
        if (HiddenBySession(int2(i.pos.xy), i.depth, _Reach)) discard;
        // The weight is interpolated and then coloured, so a gradient passes through the ramp's
        // hues as the dots between the corners would show them.
        float4 c = WeightToFaceColor(i.weight);
        // A headlight on the face's own plane, so the form still reads under the colour.
        float3 n = normalize(cross(ddx(i.world), ddy(i.world)));
        float3 toEye = _Ortho > 0.5 ? -_CamForward : normalize(_CamPos - i.world);
        c.rgb *= lerp(1.0 - _FaceShade, 1.0, abs(dot(n, toEye)));
        return float4(c.rgb, _Color.a);
    }

    // ── The session's depth ──

    struct DepthV2F { float4 pos : SV_POSITION; float depth : TEXCOORD0; };

    DepthV2F vertDepth(uint id : SV_VertexID)
    {
        float3 pw = WorldOf(_Triangles[id]);
        DepthV2F o;
        o.pos = TriangleHidden(id / 3u) ? kRejected : mul(UNITY_MATRIX_VP, float4(pw, 1));
        o.depth = ViewDepth(pw);
        return o;
    }

    float fragDepth(DepthV2F i) : SV_Target { return i.depth > 1e-6 ? 1.0 / i.depth : 0; }

    // ── The surface while elements are hidden (Docs/30) ──
    // The visible triangles in one plain colour, lit from the eye on each face's own plane (as
    // Blender's Solid view reads), writing depth so the wire and dots are hidden behind it as
    // they are behind the renderer's surface.

    // ── The shape displacement heatmap (Docs/32) ──
    // Each vertex's colour from its displacement, interpolated across the face: a vertex that did
    // not move is black at its corner, so one displaced vertex shows as a spot fading to black,
    // never as a whole coloured face. The table and rule are DisplacementRamp.cs's: change both.

    float _HeatTop;      // the scale's top, metres
    float _HeatFloor;    // the log scale's floor, metres (0.01 mm)
    float _HeatLog;      // 1 logarithmic, 0 linear
    float _HeatFirst;    // where a displaced vertex starts on the ramp

    static const float3 kInferno[11] =
    {
        float3(0.0015, 0.0005, 0.0139), float3(0.0874, 0.0446, 0.2248), float3(0.2582, 0.0386, 0.4065),
        float3(0.4163, 0.0902, 0.4329), float3(0.5783, 0.1480, 0.4044), float3(0.7357, 0.2159, 0.3302),
        float3(0.8650, 0.3168, 0.2261), float3(0.9545, 0.4687, 0.0999), float3(0.9876, 0.6453, 0.0399),
        float3(0.9644, 0.8438, 0.2734), float3(0.9884, 0.9984, 0.6449)
    };

    float3 HeatColor(float d)
    {
        if (d <= 0) return float3(0, 0, 0);
        float t;
        if (_HeatLog > 0.5)
            t = _HeatTop <= _HeatFloor ? 1 : saturate((log(max(d, _HeatFloor)) - log(_HeatFloor)) / (log(_HeatTop) - log(_HeatFloor)));
        else
            t = _HeatTop > 0 ? saturate(d / _HeatTop) : 1;
        float x = saturate(_HeatFirst + (1 - _HeatFirst) * t) * 10;
        int i = min((int)x, 9);
        float3 c = lerp(kInferno[i], kInferno[i + 1], x - i);
        #ifndef UNITY_COLORSPACE_GAMMA
        c = GammaToLinearSpace(c);   // the table is sRGB, as the legend shows it
        #endif
        return c;
    }

    struct HeatV2F { float4 pos : SV_POSITION; float3 color : TEXCOORD0; float depth : TEXCOORD1; };

    HeatV2F vertHeat(uint id : SV_VertexID)
    {
        uint v = _Triangles[id];
        HeatV2F o;
        float3 pw = TowardCamera(WorldOf(v));
        o.pos = TriangleHidden(id / 3u) ? kRejected : mul(UNITY_MATRIX_VP, float4(pw, 1));
        o.depth = ViewDepth(pw);
        o.color = HeatColor(_Displacement[v]);
        return o;
    }

    float4 fragHeat(HeatV2F i) : SV_Target
    {
        if (HiddenBySession(int2(i.pos.xy), i.depth, _Reach)) discard;
        return float4(i.color, _Color.a);
    }

    struct SurfaceV2F { float4 pos : SV_POSITION; float3 world : TEXCOORD0; };

    SurfaceV2F vertSurface(uint id : SV_VertexID)
    {
        SurfaceV2F o;
        o.world = WorldOf(_Triangles[id]);
        o.pos = TriangleHidden(id / 3u) ? kRejected : mul(UNITY_MATRIX_VP, float4(o.world, 1));
        return o;
    }

    float4 fragSurface(SurfaceV2F i) : SV_Target
    {
        float3 n = normalize(cross(ddx(i.world), ddy(i.world)));
        float3 toEye = _Ortho > 0.5 ? -_CamForward : normalize(_CamPos - i.world);
        float lit = lerp(1.0 - _FaceShade, 1.0, abs(dot(n, toEye)));
        return float4(_Color.rgb * lit, _Color.a);
    }
    ENDCG

    SubShader
    {
        Tags { "Queue" = "Overlay" "RenderType" = "Transparent" }

        Pass { Name "EdgeLines" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vertLine
            #pragma fragment fragLine
            #pragma target 4.5
            ENDCG }
        Pass { Name "EdgeLinesAlways" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest Always Cull Off
            CGPROGRAM
            #pragma vertex vertLine
            #pragma fragment fragLine
            #pragma target 4.5
            ENDCG }
        Pass { Name "EdgeQuads" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vertQuad
            #pragma fragment fragQuad
            #pragma target 4.5
            ENDCG }
        Pass { Name "EdgeQuadsAlways" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest Always Cull Off
            CGPROGRAM
            #pragma vertex vertQuad
            #pragma fragment fragQuad
            #pragma target 4.5
            ENDCG }
        Pass { Name "Faces" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vertFace
            #pragma fragment fragLine
            #pragma target 4.5
            ENDCG }
        Pass { Name "FacesAlways" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest Always Cull Off
            CGPROGRAM
            #pragma vertex vertFace
            #pragma fragment fragLine
            #pragma target 4.5
            ENDCG }
        Pass { Name "Dots" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vertDot
            #pragma fragment fragDot
            #pragma target 4.5
            ENDCG }
        Pass { Name "DotsAlways" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest Always Cull Off
            CGPROGRAM
            #pragma vertex vertDot
            #pragma fragment fragDot
            #pragma target 4.5
            ENDCG }
        Pass { Name "SessionDepth" ZWrite On ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #pragma target 4.5
            ENDCG }
        Pass { Name "WeightFaces" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vertWeightFace
            #pragma fragment fragWeightFace
            #pragma target 4.5
            ENDCG }
        Pass { Name "WeightFacesAlways" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest Always Cull Off
            CGPROGRAM
            #pragma vertex vertWeightFace
            #pragma fragment fragWeightFace
            #pragma target 4.5
            ENDCG }
        Pass { Name "Surface" Blend Off ZWrite On ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vertSurface
            #pragma fragment fragSurface
            #pragma target 4.5
            ENDCG }
        Pass { Name "SurfaceXray" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vertSurface
            #pragma fragment fragSurface
            #pragma target 4.5
            ENDCG }
        Pass { Name "Heat" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vertHeat
            #pragma fragment fragHeat
            #pragma target 4.5
            ENDCG }
        Pass { Name "HeatAlways" Blend SrcAlpha OneMinusSrcAlpha ZWrite Off ZTest Always Cull Off
            CGPROGRAM
            #pragma vertex vertHeat
            #pragma fragment fragHeat
            #pragma target 4.5
            ENDCG }
    }
}
