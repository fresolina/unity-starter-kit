// Draws the textures of PlasterGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
Shader "Hidden/Procedural Materials/Plaster" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Colour("Colour", Color) = (1, 1, 1, 1)
        [HideInInspector] _Stain("Stain", Color) = (1, 1, 1, 1)
        [HideInInspector] _Straw("Straw", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"

        float4 _Look;       // lumps, cracks, straw
        float4 _Colour, _Stain, _Straw;

        // Pieces of straw: at most one in each cell of 3 cm, a thin stroke turned at random. 0 outside, 1 on one.
        float Straws(float2 p, float amount) {
            int2 count = DtCells(_Tile.xy, 0.03);
            float2 size = _Tile.xy / count;
            int2 at = (int2)floor(p / size);
            float cover = 0.0;
            for (int y = -1; y <= 1; y++) {
                for (int x = -1; x <= 1; x++) {
                    int2 cell = at + int2(x, y);
                    float3 h = DtHash(DtWrap(cell, count), 71), h2 = DtHash(DtWrap(cell, count), 72);
                    if (h.z > amount * 0.7) continue;
                    float angle = h2.x * 3.14159265;
                    float2 along = float2(cos(angle), sin(angle));
                    float2 d = p - (cell + h.xy) * size;
                    float t = clamp(dot(d, along), -0.006 - 0.012 * h2.y, 0.006 + 0.012 * h2.y);
                    cover = max(cover, smoothstep(0.0011, 0.0004, length(d - along * t)));
                }
            }
            return cover;
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Height; then 1 on a crack, 1 on a straw, and the stain's share.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 p = uv * _Tile.xy;
                float height = _Look.x * (0.009 * DtFbm(uv, DtCells(_Tile.xy, 0.12), 11, 3)
                    + 0.002 * DtFbm(uv, DtCells(_Tile.xy, float2(0.09, 0.025)), 17, 2));
                height += 0.0008 * DtFbm(uv, DtCells(_Tile.xy, 0.008), 23, 2);
                height -= 0.002 * saturate(DtNoise(uv, DtCells(_Tile.xy, 0.006), 29) * 3.0 - 1.7);
                // Cracks run where a slow noise crosses zero, in some places only.
                float2 bent = uv + 0.008 * float2(DtFbm(uv, DtCells(_Tile.xy, 0.05), 31, 2), DtFbm(uv, DtCells(_Tile.xy, 0.05), 37, 2));
                float line_ = abs(DtNoise(bent, DtCells(_Tile.xy, 0.14), 41));
                float crack = smoothstep(0.035, 0.008, line_)
                    * saturate(DtNoise(uv, DtCells(_Tile.xy, 0.2), 43) * 3.0 + _Look.y * 3.0 - 2.0) * step(0.01, _Look.y);
                height -= 0.003 * crack;
                float straw = Straws(p, _Look.z);
                height += 0.0007 * straw;
                float stain = saturate(0.35 + 0.9 * DtFbm(uv, DtCells(_Tile.xy, 0.25), 47, 4));
                return float4(height, crack, straw, stain);
            }
            ENDHLSL
        }

        Pass {
            Name "Surface"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            DtSurface Fragment(float4 position : SV_Position) {
                int2 texel = (int2)position.xy;
                float2 uv = DtUv(position);
                float4 s = _Height.Load(int3(texel, 0));
                float3 colour = lerp(_Colour.rgb, _Stain.rgb, s.w);
                colour *= 1.0 + 0.16 * DtFbm(uv, DtCells(_Tile.xy, 0.03), 200, 3);
                // Grit: single grains lighter and darker than the clay.
                float grit = DtNoise(uv, DtCells(_Tile.xy, 0.004), 205);
                colour *= 1.0 + 0.5 * saturate(grit * 3.0 - 1.4) - 0.4 * saturate(-grit * 3.0 - 1.4);
                colour = lerp(colour, _Straw.rgb, s.z * 0.85);
                colour *= 1.0 - 0.55 * s.y;
                return DtWrite(texel, s.x, colour, 0.06);
            }
            ENDHLSL
        }
    }
}
