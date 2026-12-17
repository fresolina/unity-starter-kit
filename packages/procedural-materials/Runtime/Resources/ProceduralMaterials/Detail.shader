// The grain that the per pixel surface shaders share, repeating over _Tile metres: the slope of a rough surface (rg,
// 0.5 flat), and two noises, a coarse one (b) and a fine one (a).
Shader "Hidden/Procedural Materials/Detail" {
    SubShader {
        Cull Off ZWrite Off ZTest Always

        Pass {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma editor_sync_compilation
            #pragma vertex DtVertex
            #pragma fragment Fragment
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"

            float Height(float2 uv) {
                return 0.0018 * DtFbm(uv, DtCells(_Tile.xy, 0.014), 300, 5);
            }

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 texel = 1.0 / _Tile.zw;
                float h = Height(uv);
                float2 slope = float2(Height(uv + float2(texel.x, 0.0)) - h, Height(uv + float2(0.0, texel.y)) - h)
                    / (texel * _Tile.xy);
                float coarse = DtFbm(uv, DtCells(_Tile.xy, 0.022), 320, 3);
                float fine = DtFbm(uv, DtCells(_Tile.xy, 0.0045), 340, 3);
                return saturate(float4(0.5 + 0.5 * slope, 0.5 + 0.9 * coarse, 0.5 + 0.9 * fine));
            }
            ENDHLSL
        }
    }
}
