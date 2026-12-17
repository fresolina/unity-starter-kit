// Draws the textures of TileGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
Shader "Hidden/Procedural Materials/Tiles" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Colour("Colour", Color) = (1, 1, 1, 1)
        [HideInInspector] _OtherColour("OtherColour", Color) = (1, 1, 1, 1)
        [HideInInspector] _GroutColour("GroutColour", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"

        float4 _Cells;      // tiles across, rows, shift of every other row in tiles
        float4 _Size;       // width, height, grout
        float4 _Look;       // gloss, unevenness, speckle
        float4 _Colour, _OtherColour, _GroutColour;
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Height; then per tile a value for its shade, 1 on a tile and 0 in the grout, another value per tile.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 cell = _Size.xy + _Size.z;
                float2 p = uv * _Tile.xy;
                int row = (int)floor(p.y / cell.y);
                float x = p.x / cell.x + _Cells.z * (row & 1);
                int2 id = DtWrap(int2((int)floor(x), row), (int2)_Cells.xy);
                float3 h = DtHash(id, 1), h2 = DtHash(id, 2);
                float2 local = (float2(frac(x), p.y / cell.y - row) - 0.5) * cell;
                float uneven = _Look.y;
                float d = DtRoundedBox(local, _Size.xy * 0.5, 0.0025)
                    + uneven * (0.0012 * DtFbm(uv, DtCells(_Tile.xy, 0.012), 23, 3)
                    + saturate(DtFbm(uv, DtCells(_Tile.xy, 0.03), 31, 3) * 3.0 - 0.9) * 0.006);
                float face = smoothstep(0.0, -0.0012, d);
                // A rounded edge, a tilt, and the glaze's slow waves.
                float tile = 0.0025 * smoothstep(0.0, -0.004, d) + dot(local, (h.xy - 0.5) * 0.012 * uneven)
                    + 0.0006 * uneven * DtFbm(uv, DtCells(_Tile.xy, 0.07), 41, 2)
                    + 0.0004 * _Look.z * DtFbm(uv, DtCells(_Tile.xy, 0.008), 43, 3);
                float grout = 0.0008 + 0.0005 * DtFbm(uv, DtCells(_Tile.xy, 0.005), 61, 3);
                return float4(face > 0.5 ? max(tile, grout) : grout, h2.x, face, h2.y);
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
                float3 tile = lerp(_Colour.rgb, _OtherColour.rgb, s.y) * (0.96 + 0.08 * s.w);
                tile *= 1.0 + 0.08 * DtFbm(uv, DtCells(_Tile.xy, 0.08), 200, 3) * (0.3 + _Look.y);
                float speck = DtNoise(uv, DtCells(_Tile.xy, 0.004), 205);
                tile *= 1.0 + _Look.z * (saturate(speck * 3.0 - 1.2) * 0.7 - saturate(-speck * 3.0 - 1.2) * 0.6
                    + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.03), 207, 3));
                float3 grout = _GroutColour.rgb * (1.0 + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.006), 210, 3));
                return DtWrite(texel, s.x, lerp(grout, tile, s.z), lerp(0.08, _Look.x, s.z));
            }
            ENDHLSL
        }
    }
}
