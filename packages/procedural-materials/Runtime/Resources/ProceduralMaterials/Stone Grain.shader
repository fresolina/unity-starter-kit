// The grain of StoneGenerator's per pixel surface, repeating over _Tile metres: the slope of the split rock (rg, 0.5
// flat), its grit's tone (b, 0.5 mean) and its dark flecks (a, 1 away from them).
Shader "Hidden/Procedural Materials/Stone Grain" {
    SubShader {
        Cull Off ZWrite Off ZTest Always

        Pass {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma editor_sync_compilation
            #pragma vertex DtVertex
            #pragma fragment Fragment
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsStoneGrain.hlsl"

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 texel = 1.0 / _Tile.zw;
                float metres = _Tile.x / _Tile.z;
                float tone, height, solid, right, up, ignored, other;
                DtStoneGrain(uv, _Tile.xy, tone, height, solid);
                DtStoneGrain(uv + float2(texel.x, 0.0), _Tile.xy, ignored, right, other);
                DtStoneGrain(uv + float2(0.0, texel.y), _Tile.xy, ignored, up, other);
                float2 slope = (float2(right, up) - height) / metres;
                return saturate(float4(0.5 + 0.5 * slope, tone, solid));
            }
            ENDHLSL
        }
    }
}
