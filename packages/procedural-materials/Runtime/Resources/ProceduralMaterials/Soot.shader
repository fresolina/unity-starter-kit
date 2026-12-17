// Draws the textures of SootGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write. Rough stones round
// scattered points, set in mortar. Soot lies over them in a velvet layer, thicker in the joints and in trails that run up
// the wall, thin on the stones' crowns where hands and sleeves have rubbed, and glazed where creosote has run.
Shader "Hidden/Procedural Materials/Soot" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Soot("Soot", Color) = (1, 1, 1, 1)
        [HideInInspector] _Stone("Stone", Color) = (1, 1, 1, 1)
        [HideInInspector] _Mortar("Mortar", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // coverage, trails, glaze, relief
        float4 _Soot, _Stone, _Mortar;

        float2 Warp(float2 uv, float metres, float by, uint salt) {
            return uv + float2(DtFbm(uv, DtCells(_Tile.xy, metres), salt, 3), DtFbm(uv, DtCells(_Tile.xy, metres), salt + 4u, 3))
                * by / _Tile.xy;
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                // Stones of a hand and more, each a rounded lump that stands out of its mortar.
                DtCell stone = DtVoronoi(Warp(uv, 0.12, 0.03, 3u), DtCells(_Tile.xy, 0.2), _Tile.xy, 0.85, 10u);
                float face = sqrt(saturate((stone.edge - 0.006) / 0.045));
                float height = _Look.w * (0.016 * face + 0.004 * stone.hash.y)
                    + 0.0035 * DtFbm(Warp(uv, 0.06, 0.02, 7u), DtCells(_Tile.xy, 0.07), 14u, 4)
                    + 0.0008 * DtFbm(uv, DtCells(_Tile.xy, 0.012), 18u, 3);

                // Smoke goes up the wall: trails of thicker soot, long and narrow, wandering as they rise.
                float2 rise = Warp(uv, 0.2, 0.05, 22u);
                float trail = DtFbm(rise, DtCells(_Tile.xy, float2(0.028, 0.5)), 26u, 3) * _Look.y;
                // Soot builds up in the joints and thins on the stones' crowns.
                float rubbed = smoothstep(0.1, 0.45, DtFbm(uv, DtCells(_Tile.xy, 0.25), 58u, 3) + 0.4 * (0.5 - _Look.x));
                float thick = _Look.x * 1.2 + 0.7 * trail + 0.2
                    - smoothstep(0.35, 1.0, face) * (0.25 * (0.5 + 0.5 * stone.hash.z) + 0.45 * rubbed);
                height += 0.0018 * saturate(thick);
                return float4(height, thick, face, stone.hash.x);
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

                // The stone under it: each stone its own shade, mortar between.
                float3 stone = _Stone.rgb * (0.65 + 0.7 * v.w) * (0.85 + 0.35 * DtFbm(uv, DtCells(_Tile.xy, 0.04), 30u, 4));
                float3 under = lerp(_Mortar.rgb * (0.8 + 0.4 * DtFbm(uv, DtCells(_Tile.xy, 0.02), 34u, 3)), stone,
                    smoothstep(0.05, 0.5, v.z));

                // Soot: how much of it, in a velvet layer with a faint grain that smears up the wall.
                float cover = smoothstep(0.35, 0.95, v.y + 0.12 * DtFbm(uv, DtCells(_Tile.xy, float2(0.01, 0.06)), 38u, 3));
                float3 soot = _Soot.rgb * (0.7 + 0.7 * DtFbm(uv, DtCells(_Tile.xy, float2(0.012, 0.09)), 42u, 3)
                    + 0.3 * DtNoise(uv, DtCells(_Tile.xy, 0.004), 46u));
                float3 colour = lerp(under, soot, cover);

                // Creosote has run down in drips and pooled: black glaze, wet looking, over the soot.
                float drip = DtFbm(Warp(uv, 0.1, 0.02, 50u), DtCells(_Tile.xy, float2(0.03, 0.3)), 54u, 3);
                float glaze = smoothstep(0.1, 0.3, drip + 0.5 * (_Look.z - 0.3)) * cover * step(0.001, _Look.z);
                colour *= 1.0 - 0.45 * glaze;
                float smoothness = lerp(lerp(0.22, 0.07, cover), 0.55, glaze);
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
