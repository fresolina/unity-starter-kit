// Draws the textures of StoneGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
Shader "Hidden/Procedural Materials/Stones" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _LightStone("LightStone", Color) = (1, 1, 1, 1)
        [HideInInspector] _DarkStone("DarkStone", Color) = (1, 1, 1, 1)
        [HideInInspector] _WarmStone("WarmStone", Color) = (1, 1, 1, 1)
        [HideInInspector] _Mortar("Mortar", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"

        float4 _Cells;      // modules across, courses
        float4 _Stone;      // module width, height, joint, depth
        float4 _Look;       // roughness, warm share, damp
        float4 _LightStone, _DarkStone, _WarmStone, _Mortar;

        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsStoneLayout.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsStoneGrain.hlsl"
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Height; then per stone a value for its shade, 1 on a stone and 0 on the mortar, another value per stone.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float rough = _Look.x;
                float2 wobble = float2(DtFbm(uv, DtCells(_Tile.xy, 0.14), 20, 3), DtFbm(uv, DtCells(_Tile.xy, 0.14), 27, 3));
                DtStone s = DtStoneAt(uv * _Tile.xy + wobble * (0.012 + 0.05 * rough), (int2)_Cells.xy);
                uint salt = 3 + s.part * 4;
                int2 id = DtWrap(s.cell, (int2)_Cells.xy);
                float3 h = DtHash(id, salt), h2 = DtHash(id, salt + 1);
                float radius = min(0.015 + 0.055 * h.z, 0.45 * min(s.size.x, s.size.y));
                float d = DtRoundedBox(s.local, s.size * 0.5, radius)
                    + rough * 0.012 * DtFbm(uv, DtCells(_Tile.xy, 0.035), 33, 4);
                float face = smoothstep(0.0015, -0.0015, d);
                // A rounded shoulder, a tilt, and the split rock's humps and ledges.
                float depth = _Stone.w;
                float shoulder = sqrt(saturate(-d / 0.035));
                float stone = -depth * (1.0 - shoulder) + dot(s.local, (h.xy - 0.5) * 0.09 * rough)
                    + (h2.z - 0.5) * 0.007
                    + rough * (0.014 * DtFbm(uv, DtCells(_Tile.xy, 0.11), 41, 4)
                    + 0.006 * abs(DtFbm(uv, DtCells(_Tile.xy, 0.06), 47, 4)));
                float tone, bumps, solid;
                DtStoneGrain(uv, _Tile.xy, tone, bumps, solid);
                stone += bumps * 0.9;
                float mortar = -depth + 0.004 * DtFbm(uv, DtCells(_Tile.xy, 0.05), 61, 3)
                    + 0.002 * DtFbm(uv, DtCells(_Tile.xy, 0.007), 67, 3);
                float height = lerp(mortar, max(stone, mortar), face);
                return float4(height, h2.x, stone > mortar ? face : 0.0, h2.y);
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
                float4 v = _Height.Load(int3(texel, 0));
                float3 stone = lerp(_DarkStone.rgb, _LightStone.rgb, v.y);
                if (v.w < _Look.y) {
                    stone = lerp(stone, _WarmStone.rgb, 0.85);
                }
                // Patches within a stone, veins of lighter grains and dark ones.
                stone *= 1.0 + 0.45 * DtFbm(uv, DtCells(_Tile.xy, 0.09), 200, 4);
                float tone, bumps, solid;
                DtStoneGrain(uv, _Tile.xy, tone, bumps, solid);
                float grain = tone - 0.5;
                stone *= (1.0 + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.018), 207, 3) + 1.25 * grain) * solid;
                // Ochre where the rock has weathered.
                stone = lerp(stone, stone * float3(1.35, 1.15, 0.85), saturate(DtFbm(uv, DtCells(_Tile.xy, 0.16), 216, 4) * 3.0));
                float3 mortar = _Mortar.rgb * (1.0 + 0.35 * DtFbm(uv, DtCells(_Tile.xy, 0.04), 210, 3)
                    + 1.1 * grain) * solid;
                float3 colour = lerp(mortar, stone, v.z);
                // Damp: dark, faintly green patches, which shine a little.
                float damp = _Look.z * smoothstep(-0.12, 0.2, DtFbm(uv, DtCells(_Tile.xy, 0.55), 220, 4) + 0.3 * _Look.z - 0.12);
                colour *= lerp(1.0, float3(0.45, 0.5, 0.4), damp);
                float smoothness = lerp(0.07, 0.1 + 0.3 * saturate(grain - 0.05), v.z) + 0.3 * damp;
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
