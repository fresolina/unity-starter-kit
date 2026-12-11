// The sky drawn into a small octahedral map for the ambient light (SkyAmbient.cs): un-exposed, in nits, without the sun
// and moon discs (they are lights) or the stars. Also used for a camera-free look at the sky in tests, with the discs on.
Shader "Hidden/Acurati/DynamicSkyProbe" {
    SubShader {
        Cull Off ZWrite Off ZTest Always Blend Off

        Pass {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment FragOct
            #pragma multi_compile_local_fragment _ DSKY_NO_CLOUDS
            #include "Packages/com.acurati.dynamic-sky/ShaderLibrary/SkyRender.hlsl"

            float4 _DSky_PassSize;

            struct V2F {
                float4 pos : SV_Position;
            };

            V2F Vert(uint id : SV_VertexID) {
                V2F o;
                float2 uv = float2((id << 1) & 2, id & 2);
                o.pos = float4(uv * 2.0 - 1.0, 0.0, 1.0);
                return o;
            }

            float4 FragOct(V2F i) : SV_Target {
                float2 uv = i.pos.xy / _DSky_PassSize.xy;
                return float4(DSkyRadiance(DSkyOctDecode(uv)), 1.0);
            }
            ENDHLSL
        }
    }
}
