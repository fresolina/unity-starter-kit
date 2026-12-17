// Draws the textures of BrickGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
Shader "Hidden/Procedural Materials/Bricks" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _LightBrick("LightBrick", Color) = (1, 1, 1, 1)
        [HideInInspector] _DarkBrick("DarkBrick", Color) = (1, 1, 1, 1)
        [HideInInspector] _BurntBrick("BurntBrick", Color) = (1, 1, 1, 1)
        [HideInInspector] _Mortar("Mortar", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"

        float4 _Cells;      // bricks across, courses, shift of every other course in bricks
        float4 _Brick;      // length, height, joint, joint depth
        float4 _Wear;       // wear, share of burnt bricks
        float4 _LightBrick, _DarkBrick, _BurntBrick, _Mortar;
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Height; then per brick a value for its colour, 1 on a brick and 0 in the mortar, a value for burning.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 cell = _Brick.xy + _Brick.z;
                int2 count = (int2)_Cells.xy;
                float wear = _Wear.x;
                float2 p = uv * _Tile.xy;
                int2 warp = DtCells(_Tile.xy, 0.02);
                p += (0.0004 + 0.002 * wear) * float2(DtFbm(uv, warp, 11, 2), DtFbm(uv, warp, 17, 2));

                int row = (int)floor(p.y / cell.y);
                float x = p.x / cell.x + _Cells.z * (row & 1);
                int column = (int)floor(x);
                int2 id = DtWrap(int2(column, row), count);
                float3 h = DtHash(id, 1), h2 = DtHash(id, 2), h3 = DtHash(id, 3);
                float2 local = (float2(x - column, p.y / cell.y - row) - 0.5) * cell;
                local -= (h2.xy - 0.5) * float2(0.003, 0.002) * wear;

                float d = DtRoundedBox(local, _Brick.xy * 0.5 - h2.z * 0.0015 * wear, 0.002 + 0.004 * wear);
                d += 0.0025 * wear * DtFbm(uv, DtCells(_Tile.xy, 0.008), 23, 3);
                d += saturate(DtFbm(uv, DtCells(_Tile.xy, 0.03), 31, 3) * 3.0 - 0.7) * 0.012 * wear;
                float face = smoothstep(0.0, -0.004, d);

                float mortar = 0.004 + 0.0012 * DtFbm(uv, DtCells(_Tile.xy, 0.007), 61, 3)
                    + 0.0008 * DtNoise(uv, DtCells(_Tile.xy, 0.028), 71);
                float pit = saturate(DtNoise(uv, DtCells(_Tile.xy, 0.0045), 51) - 0.55) * 0.004 * wear;
                float brick = (0.004 + _Brick.w) * face + dot(local, (h.xy - 0.5) * 0.03 * wear)
                    + (h.z - 0.5) * 0.005 * wear + 0.0014 * DtFbm(uv, DtCells(_Tile.xy, 0.014), 41, 4) - pit;
                return float4(max(brick, mortar), h3.x, brick > mortar ? 1.0 : 0.0, h3.y);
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

                float3 more = frac(s.y * float3(17.0, 61.0, 263.0));
                float3 brick = lerp(_DarkBrick.rgb, _LightBrick.rgb, s.y) * (0.86 + 0.28 * more.x);
                brick *= lerp(1.0, float3(0.94, 1.07, 1.03), more.y);
                if (s.w < _Wear.y) {
                    brick = lerp(brick, _BurntBrick.rgb, 0.35 + 0.65 * more.z);
                }
                brick *= 1.0 + 0.45 * DtFbm(uv, DtCells(_Tile.xy, 0.02), 200, 4)
                    + 0.15 * DtNoise(uv, DtCells(_Tile.xy, 0.003), 205);
                float3 mortar = _Mortar.rgb * (1.0 + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.01), 210, 3));
                // Dirt, in patches.
                mortar *= 1.0 - 0.3 * _Wear.x * saturate(DtFbm(uv, DtCells(_Tile.xy, 0.2), 215, 3) * 2.0);
                float smoothness = lerp(0.06, 0.18, s.z);
                return DtWrite(texel, s.x, lerp(mortar, brick, s.z), smoothness);
            }
            ENDHLSL
        }
    }
}
