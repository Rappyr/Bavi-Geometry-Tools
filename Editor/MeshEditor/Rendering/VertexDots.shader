Shader "Hidden/MeshEditor/VertexDots"
{
    SubShader
    {
        Tags { "Queue" = "Overlay" "RenderType" = "Transparent" }

        Pass
        {
            Name "VertexDotsZTest"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5

            #include "UnityCG.cginc"

            struct VertexDot
            {
                float3 worldPos;
                float4 color;
                float halfSize;
            };

            StructuredBuffer<VertexDot> _DotBuffer;
            float3 _CamRight;
            float3 _CamUp;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 color : COLOR;
            };

            // 6 vertices per quad (2 triangles): 0,1,2, 2,3,0
            // Corner layout: 0=BL, 1=TL, 2=TR, 3=BR
            static const float2 corners[6] = {
                float2(-1, -1), // 0: BL
                float2(-1,  1), // 1: TL
                float2( 1,  1), // 2: TR
                float2( 1,  1), // 2: TR
                float2( 1, -1), // 3: BR
                float2(-1, -1)  // 0: BL
            };

            v2f vert(uint vertexID : SV_VertexID)
            {
                uint dotIdx = vertexID / 6;
                uint cornerIdx = vertexID % 6;

                VertexDot d = _DotBuffer[dotIdx];
                float2 c = corners[cornerIdx];

                float3 worldPos = d.worldPos
                    + _CamRight * (c.x * d.halfSize)
                    + _CamUp * (c.y * d.halfSize);

                v2f o;
                o.pos = UnityWorldToClipPos(worldPos);
                o.color = d.color;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                return i.color;
            }
            ENDCG
        }

        Pass
        {
            Name "VertexDotsXRay"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Always
            Cull Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5

            #include "UnityCG.cginc"

            struct VertexDot
            {
                float3 worldPos;
                float4 color;
                float halfSize;
            };

            StructuredBuffer<VertexDot> _DotBuffer;
            float3 _CamRight;
            float3 _CamUp;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 color : COLOR;
            };

            static const float2 corners[6] = {
                float2(-1, -1),
                float2(-1,  1),
                float2( 1,  1),
                float2( 1,  1),
                float2( 1, -1),
                float2(-1, -1)
            };

            v2f vert(uint vertexID : SV_VertexID)
            {
                uint dotIdx = vertexID / 6;
                uint cornerIdx = vertexID % 6;

                VertexDot d = _DotBuffer[dotIdx];
                float2 c = corners[cornerIdx];

                float3 worldPos = d.worldPos
                    + _CamRight * (c.x * d.halfSize)
                    + _CamUp * (c.y * d.halfSize);

                v2f o;
                o.pos = UnityWorldToClipPos(worldPos);
                o.color = d.color;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                return i.color;
            }
            ENDCG
        }
    }
}
