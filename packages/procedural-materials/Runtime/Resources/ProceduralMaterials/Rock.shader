// Draws the textures of RockGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
// The rock's face is the lower envelope of tilted planes round scattered points, at two sizes: flat breaks that meet in
// straight edges, and no steps, which the normal map's compression would lose.
Shader "Hidden/Procedural Materials/Rock" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Colour("Colour", Color) = (1, 1, 1, 1)
        [HideInInspector] _Second("Second", Color) = (1, 1, 1, 1)
        [HideInInspector] _Lichen("Lichen", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // relief, cracks, speckle, strata
        float4 _Weather;    // lichens, damp
        float4 _Colour, _Second, _Lichen;

        float2 Warp(float2 uv, float metres, float by, uint salt) {
            return uv + float2(DtFbm(uv, DtCells(_Tile.xy, metres), salt, 3), DtFbm(uv, DtCells(_Tile.xy, metres), salt + 4u, 3))
                * by / _Tile.xy;
        }

        // How far a ragged patch of lichen covers a place, 0 to 1.
        float Grown(float2 uv) {
            if (_Weather.x <= 0.0) {
                return 0.0;
            }
            float patches = DtFbm(uv, DtCells(_Tile.xy, 0.28), 90, 3) + 0.4 * DtFbm(uv, DtCells(_Tile.xy, 0.035), 94, 3);
            return smoothstep(0.0, 0.04, patches - 0.62 + 0.55 * _Weather.x);
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Planes of about a size, each through a scattered point and tilted its own way: the lowest wins. About 0 to 1.
            float Broken(float2 uv, float metres, uint salt) {
                int2 count = DtCells(_Tile.xy, metres);
                float2 at = uv * count;
                int2 home = (int2)floor(at);
                float low = 1e9;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        int2 id = DtWrap(c, count);
                        float3 h = DtHash(id, salt), g = DtHash(id, salt + 1u);
                        float2 p = at - c - (0.15 + 0.7 * h.xy);
                        low = min(low, h.z * 0.7 + dot(p, g.xy - 0.5) * 1.5 + dot(p, p) * 1.1);
                    }
                }
                return low;
            }

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 w = Warp(uv, 0.3, 0.16, 1u);
                float big = Broken(w, 0.66, 10u);
                float mid = Broken(Warp(uv, 0.12, 0.07, 7u), 0.23, 14u);
                float height = _Look.x * (0.075 * (big - 0.4) + 0.022 * (mid - 0.4))
                    + 0.006 * abs(DtFbm(Warp(uv, 0.08, 0.03, 31u), DtCells(_Tile.xy, 0.17), 30, 5))
                    + 0.003 * DtFbm(uv, DtCells(_Tile.xy, 0.05), 33, 3)
                    + 0.0005 * DtNoise(uv, DtCells(_Tile.xy, 0.01), 34);
                // Beds lie level, and some stand out from the others.
                int2 beds = int2(1, DtCells(_Tile.xy, 0.11).y);
                float bed = DtFbm(float2(0.25, w.y + 0.012 * DtNoise(uv, DtCells(_Tile.xy, 0.3), 36) / _Tile.y), beds, 40, 3);
                // They break off and start again along their length.
                float ledge = smoothstep(-0.1, 0.25, DtFbm(w, DtCells(_Tile.xy, float2(0.35, 0.11)), 38, 3));
                height += _Look.w * 0.014 * smoothstep(-0.14, 0.14, bed) * ledge;
                // Cracks: some stretches of the edges of another set of cells.
                DtCell cell = DtVoronoi(Warp(uv, 0.07, 0.025, 44u), DtCells(_Tile.xy, 0.55), _Tile.xy, 1.0, 50);
                float open = smoothstep(-0.05, 0.2, DtFbm(uv, DtCells(_Tile.xy, 0.4), 52, 3) + 0.45 * (_Look.y - 0.6));
                float crack = (1.0 - smoothstep(0.001, 0.008, cell.edge)) * open * step(0.001, _Look.y);
                height -= 0.006 * crack;
                return float4(height, big, crack, bed);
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
                float2 w = Warp(uv, 0.25, 0.1, 60u);
                float3 colour = lerp(_Colour.rgb, _Second.rgb,
                    0.8 * smoothstep(-0.18, 0.3, DtFbm(w, DtCells(_Tile.xy, 0.4), 64, 5)));
                colour *= 1.0 + 0.45 * DtFbm(uv, DtCells(_Tile.xy, 0.6), 68, 4) + 0.22 * DtFbm(uv, DtCells(_Tile.xy, 0.035), 72, 3);
                // Thin pale veins, here and there.
                float vein = (1.0 - smoothstep(0.0, 0.016, abs(DtFbm(w, DtCells(_Tile.xy, 0.7), 76, 4))))
                    * smoothstep(0.0, 0.2, DtNoise(uv, DtCells(_Tile.xy, 0.5), 80));
                colour = lerp(colour, _Second.rgb * 1.7, vein * 0.55);
                colour *= 1.0 + _Look.w * 0.45 * v.w;
                float smoothness = 0.16;

                // Grains a few millimetres across: dark mica, pale feldspar, each the cell round a scattered point.
                int2 grains = DtCells(_Tile.xy, 0.0055);
                float2 at = uv * grains;
                int2 home = (int2)floor(at);
                float nearest = 1e9, next = 1e9, grain = 0.5;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        float3 h = DtHash(DtWrap(c, grains), 86u);
                        float2 p = at - c - h.xy;
                        float d = dot(p, p);
                        if (d < nearest) {
                            next = nearest;
                            nearest = d;
                            grain = h.z;
                        } else {
                            next = min(next, d);
                        }
                    }
                }
                float inside = smoothstep(0.0, 0.3, sqrt(next) - sqrt(nearest));
                if (grain < 0.13 * _Look.z) {
                    colour *= lerp(1.0, 0.38, inside);
                    smoothness = lerp(smoothness, 0.42, inside);
                } else if (grain > 1.0 - 0.17 * _Look.z) {
                    colour = lerp(colour, float3(0.6, 0.58, 0.54), 0.5 * inside);
                    smoothness = lerp(smoothness, 0.3, inside);
                }
                colour *= 1.0 + 0.1 * DtNoise(uv, DtCells(_Tile.xy, 0.0025), 88);

                float grown = Grown(uv);
                float3 lichen = _Lichen.rgb * (0.8 + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.012), 96, 3)
                    + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.12), 100, 3));
                colour = lerp(colour, lichen, grown * 0.92);
                smoothness = lerp(smoothness, 0.04, grown);

                // Cracks and hollows gather dirt.
                colour *= 1.0 - 0.55 * v.z;
                colour *= 1.0 - 0.18 * smoothstep(0.35, 0.0, v.y);

                // Water seeps down in streaks and stands in patches.
                float wet = 0.0;
                if (_Weather.y > 0.0) {
                    float2 down = Warp(uv, 0.16, 0.07, 110u);
                    wet = smoothstep(-0.02, 0.22, 0.7 * DtFbm(down, DtCells(_Tile.xy, float2(0.14, 0.8)), 104, 4)
                        + DtFbm(down, DtCells(_Tile.xy, 0.55), 108, 4) + 0.4 * (_Weather.y - 0.75)) * saturate(_Weather.y * 2.0);
                }
                colour *= 1.0 - 0.4 * wet;
                smoothness = lerp(smoothness, 0.52, wet);
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
