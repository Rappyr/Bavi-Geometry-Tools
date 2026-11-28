// Draws a mesh in a Bavi-Geometry viewer (Simple Shape Transfer's, Advanced Shape Transfer's): vertex colours with a
// light from the viewer's eye, both sides visible. A material sets the blend (the see-through variants), the depth write,
// and the depth test: Greater draws a mesh's part faintly where something is in front of it, so a clothing area inside the
// body stays in sight
// (2.0.107; it was SimpleTransfer/Shaders/SimpleTransferMatch.shader, moved to Common so both viewers share it).
Shader "Hidden/BaviGeometry/Preview"
{
    Properties
    {
        _Tint ("Tint", Color) = (1, 1, 1, 1)
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Source Blend", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Destination Blend", Float) = 0
        [Enum(Off, 0, On, 1)] _ZWrite ("Depth Write", Float) = 1
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest ("Depth Test", Float) = 4
        _Pull ("Pulled Toward the Eye (m)", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            ZTest [_ZTest]
            Cull Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Tint;
            float _Pull;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                fixed4 color : COLOR;
                float3 worldNormal : TEXCOORD0;
                float3 viewDir : TEXCOORD1;
            };

            v2f vert(appdata v)
            {
                v2f o;
                // Behind's pull (2026-11-18): drawn as if nearer the eye, so a face shows through only where it lies farther than
                // _Pull behind what is in front; a face just under another surface no longer flickers in and out with the camera.
                float3 world = mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1.0)).xyz;
                if (_Pull > 0) world += normalize(_WorldSpaceCameraPos - world) * _Pull;
                o.pos = mul(UNITY_MATRIX_VP, float4(world, 1.0));
                o.color = v.color * _Tint;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.viewDir = WorldSpaceViewDir(v.vertex);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float facing = abs(dot(normalize(i.worldNormal), normalize(i.viewDir)));
                fixed4 c = i.color;
                c.rgb *= 0.4 + 0.6 * facing;
            #ifndef UNITY_COLORSPACE_GAMMA
                c.rgb = GammaToLinearSpace(c.rgb);
            #endif
                return c;
            }
            ENDCG
        }
    }
}
