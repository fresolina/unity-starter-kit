// Draws the textures of BirchBarkGenerator: u round the trunk, v up it. See ProceduralMaterialsDerive.hlsl for what the two
// passes write.
Shader "Hidden/Procedural Materials/Birch Bark" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Paper("Paper", Color) = (1, 1, 1, 1)
        [HideInInspector] _Under("Under", Color) = (1, 1, 1, 1)
        [HideInInspector] _Dark("Dark", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"

        float4 _Look;       // lenticels, peeling, scars, age
        float4 _Paper, _Under, _Dark;
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Short lines round the trunk that thin to their ends, at most one in each cell: 1 on one.
            float Dashes(float2 uv, float2 cell, float2 lengths, float2 widths, float amount, uint salt) {
                int2 count = DtCells(_Tile.xy, cell);
                float2 size = _Tile.xy / count;
                float2 at = uv * count;
                int2 home = (int2)floor(at);
                float wander = 0.0016 * DtNoise(uv, DtCells(_Tile.xy, 0.012), salt + 2u);
                float ragged = 0.0007 * DtNoise(uv, DtCells(_Tile.xy, 0.005), salt + 3u);
                float mask = 0.0;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        int2 id = DtWrap(c, count);
                        float3 h = DtHash(id, salt), k = DtHash(id, salt + 1u);
                        if (h.z > amount) {
                            continue;
                        }
                        float2 p = (at - c - h.xy) * size;
                        float half_ = 0.5 * lerp(lengths.x, lengths.y, k.x * k.x);
                        float t = abs(p.x) / half_;
                        if (t >= 1.0) {
                            continue;
                        }
                        float width = lerp(widths.x, widths.y, k.y) * (1.0 - t * t) + ragged;
                        mask = max(mask, smoothstep(width + 0.0009, width - 0.0007, abs(p.y + wander)));
                    }
                }
                return mask;
            }

            // Where a branch was: a rough knot with wings that droop and thin from it, at most one in each cell.
            float Scar(float2 uv, float amount) {
                int2 count = DtCells(_Tile.xy, float2(0.4, 0.4));
                float2 size = _Tile.xy / count;
                float2 at = uv * count;
                int2 home = (int2)floor(at);
                float2 torn = float2(DtFbm(uv, DtCells(_Tile.xy, 0.035), 61, 3), DtFbm(uv, DtCells(_Tile.xy, 0.035), 65, 3));
                float mask = 0.0;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        int2 id = DtWrap(c, count);
                        float3 h = DtHash(id, 71), k = DtHash(id, 72);
                        if (h.z > amount) {
                            continue;
                        }
                        float half_ = 0.022 + 0.1 * k.x * k.x;
                        float2 p = (at - c - 0.2 - 0.6 * h.xy) * size + torn * half_ * 0.3;
                        float t = abs(p.x) / half_;
                        if (t < 1.0) {
                            float droop = p.y + half_ * 0.5 * pow(t, 1.4);
                            float thick = half_ * (0.2 + 0.14 * k.y) * (1.0 - t) * (1.0 - t) + 0.003 * (1.0 - t);
                            mask = max(mask, smoothstep(1.3, 0.7, abs(droop) / thick));
                        }
                        float r = length(p / (half_ * float2(0.24, 0.2 + 0.1 * k.z)));
                        mask = max(mask, smoothstep(1.2, 0.85, r));
                    }
                }
                return mask;
            }

            // Height; then 1 on a lenticel, where the paper has peeled, and on a scar.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float lenticel = max(
                    Dashes(uv, float2(0.055, 0.02), float2(0.006, 0.024), float2(0.0006, 0.0015), 0.7 * _Look.x, 100u),
                    Dashes(uv, float2(0.17, 0.08), float2(0.04, 0.14), float2(0.0017, 0.0042), 0.75 * _Look.x, 200u));

                // Peeled strips, long round the trunk, their torn edges curling out.
                float2 sagging = uv + float2(0.0, 0.022 * DtFbm(uv, DtCells(_Tile.xy, float2(0.18, 0.07)), 31, 3) / _Tile.y);
                float band = DtFbm(sagging, DtCells(_Tile.xy, float2(0.4, 0.024)), 33, 3)
                    + 0.3 * DtFbm(sagging, DtCells(_Tile.xy, float2(0.05, 0.012)), 37, 3);
                float edge = lerp(0.62, 0.16, _Look.y);
                float peel = smoothstep(edge, edge + 0.03, band) * step(0.01, _Look.y);
                float curl = smoothstep(edge - 0.08, edge, band) * (1.0 - peel) * step(0.01, _Look.y);

                // Scars, and on an old trunk rough black patches.
                float patches = DtFbm(uv, DtCells(_Tile.xy, float2(0.16, 0.24)), 41, 3)
                    + 0.35 * DtFbm(uv, DtCells(_Tile.xy, 0.022), 45, 3);
                float scar = max(Scar(uv, 0.8 * _Look.z),
                    smoothstep(0.0, 0.06, patches - lerp(0.75, 0.33, _Look.w)) * step(0.01, _Look.w));

                float furrow = 1.0 - smoothstep(0.0, 0.3, abs(DtFbm(uv, DtCells(_Tile.xy, float2(0.012, 0.05)), 51, 2)));
                float height = 0.0009 * DtFbm(uv, DtCells(_Tile.xy, float2(0.18, 0.05)), 11, 3)
                    + 0.0002 * DtNoise(uv, DtCells(_Tile.xy, float2(0.03, 0.006)), 15)
                    + 0.0005 * lenticel - 0.0008 * peel + 0.0011 * curl;
                height = lerp(height, 0.0022 + 0.0022 * DtFbm(uv, DtCells(_Tile.xy, 0.014), 55, 3) - 0.0025 * furrow, scar);
                return float4(height, lenticel * (1.0 - scar), peel * (1.0 - scar), scar);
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
                float3 colour = _Paper.rgb * (1.0 + 0.16 * DtFbm(uv, DtCells(_Tile.xy, float2(0.35, 0.2)), 81, 3));
                // Pinker and greyer stretches, and faint streaks round the trunk.
                colour = lerp(colour, _Paper.rgb * float3(0.98, 0.86, 0.76),
                    saturate(1.5 * DtFbm(uv, DtCells(_Tile.xy, float2(0.4, 0.1)), 83, 3)));
                colour *= 1.0 + 0.14 * DtNoise(uv, DtCells(_Tile.xy, float2(0.12, 0.004)), 85)
                    + 0.08 * DtNoise(uv, DtCells(_Tile.xy, float2(0.025, 0.0025)), 87);
                float grey = smoothstep(0.0, 0.3, DtFbm(uv, DtCells(_Tile.xy, 0.2), 89, 4)
                    + 0.25 * DtFbm(uv, DtCells(_Tile.xy, 0.012), 90, 3) - 0.3 + 0.4 * _Look.w);
                colour = lerp(colour, colour * float3(0.52, 0.54, 0.50), grey * saturate(_Look.w * 2.0));

                float3 under = _Under.rgb * (1.0 + 0.4 * DtNoise(uv, DtCells(_Tile.xy, float2(0.09, 0.003)), 91));
                colour = lerp(colour, under, s.z);
                colour = lerp(colour, lerp(_Dark.rgb, _Under.rgb, 0.18), s.y * 0.94);
                float rough = DtFbm(uv, DtCells(_Tile.xy, 0.014), 55, 3);
                colour = lerp(colour, _Dark.rgb * (0.75 + 1.6 * saturate(rough + 0.25)), s.w);

                float smoothness = lerp(lerp(0.22, 0.12, s.z), 0.06, max(s.y, s.w));
                return DtWrite(texel, s.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
