// For the tests: the air over the upper hemisphere, from the air map (pass 0) and from the sky views it is drawn from
// (pass 1), azimuth along x and elevation along y, more of it near the horizon.
Shader "Hidden/Acurati/DynamicSkyAirTest" {
    SubShader {
        Cull Off ZWrite Off ZTest Always Blend Off

        HLSLINCLUDE
        #pragma target 3.5
        #pragma vertex Vert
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

        float3 Direction(float4 pos) {
            float2 uv = pos.xy / _DSky_PassSize.xy;
            float azimuth = uv.x * 2.0 * DSKY_PI;
            float elevation = uv.y * uv.y * 0.5 * DSKY_PI;
            return float3(cos(elevation) * sin(azimuth), sin(elevation), cos(elevation) * cos(azimuth));
        }
        ENDHLSL

        Pass {
            HLSLPROGRAM
            #pragma fragment Frag

            float4 Frag(V2F i) : SV_Target {
                return float4(DSkyAir(Direction(i.pos)), 1.0);
            }
            ENDHLSL
        }

        Pass {
            HLSLPROGRAM
            #pragma fragment Frag

            float4 Frag(V2F i) : SV_Target {
                return float4(DSkyAirFromViews(Direction(i.pos)), 1.0);
            }
            ENDHLSL
        }
    }
}
