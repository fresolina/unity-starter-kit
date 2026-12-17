// Draws the textures of PotteryGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write. Rings run along U
// where a pot was drawn up on the wheel. Glaze covers the clay in a layer that is thick in the grooves between rings and
// thin on their crests, runs down in drips, and crazes into a net of hairline cracks.
Shader "Hidden/Procedural Materials/Pottery" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Clay("Clay", Color) = (1, 1, 1, 1)
        [HideInInspector] _Glaze("Glaze", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // glazed, rings, drips, crazing
        float4 _Weather;    // speckle
        float4 _Clay, _Glaze;

        float2 Warp(float2 uv, float metres, float by, uint salt) {
            return uv + float2(DtFbm(uv, DtCells(_Tile.xy, metres), salt, 3), DtFbm(uv, DtCells(_Tile.xy, metres), salt + 4u, 3))
                * by / _Tile.xy;
        }

        // The ring a point is on: a smooth wave along V, 1 on a crest and 0 in a groove, its pitch and its place drifting
        // round the pot.
        float Ring(float2 uv) {
            float pitch = 0.0105;
            float drift = 0.02 * DtFbm(uv, DtCells(_Tile.xy, float2(0.5, 0.09)), 12u, 3) + 0.004 * DtNoise(uv, DtCells(_Tile.xy, float2(0.3, 0.03)), 14u);
            float turns = round(_Tile.y / pitch);
            float phase = (uv.y * turns + drift / pitch);
            return 0.5 + 0.5 * cos(6.2831853 * phase);
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 w = Warp(uv, 0.12, 0.02, 3u);
                float ring = Ring(w);
                // Rings of uneven strength, stronger on the belly of a pot than at its lip, and a slow unevenness.
                float strength = _Look.y * smoothstep(-0.35, 0.35, DtFbm(uv, DtCells(_Tile.xy, float2(0.5, 0.2)), 20u, 3)) * 1.4;
                float height = 0.0006 * strength * ring
                    + 0.0009 * DtFbm(w, DtCells(_Tile.xy, 0.12), 24u, 3)
                    + 0.00012 * DtFbm(uv, DtCells(_Tile.xy, 0.004), 28u, 2);

                // Glaze: thick or thin, from big uneven patches, with the way it ran down the pot in long streaks.
                float streak = DtFbm(Warp(uv, 0.1, 0.012, 32u), DtCells(_Tile.xy, float2(0.028, 0.22)), 36u, 3);
                float patch = DtFbm(w, DtCells(_Tile.xy, 0.2), 40u, 3);
                float thick = 0.68 + 0.75 * patch + _Look.z * 0.7 * streak + 1.6 * (_Look.x - 0.5);
                // It pools in the grooves and thins on the crests.
                thick += (0.5 - ring) * 0.5 - 2.0 * (1.0 - smoothstep(0.0, 0.2, _Look.x));
                height += 0.00025 * saturate(thick) * (1.0 + _Look.z * streak);
                return float4(height, saturate(thick), ring, 0.0);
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

                // Fired clay, with the colour of the kiln in patches.
                float3 clay = _Clay.rgb * (0.82 + 0.4 * DtFbm(uv, DtCells(_Tile.xy, 0.08), 44u, 4)
                    + 0.1 * DtNoise(uv, DtCells(_Tile.xy, 0.003), 48u));
                clay *= lerp(1.0, 0.88, smoothstep(0.0, 1.0, 1.0 - v.z) * 0.6);

                // Glaze: deep where it is thick, and where it is thin the clay warms it to olive and brown. Only where it
                // is thinnest is there none, and the clay is bare.
                float cover = smoothstep(0.03, 0.16, v.y);
                float thin = 1.0 - smoothstep(0.2, 0.85, v.y);
                float3 glaze = _Glaze.rgb * lerp(1.3, 0.7, smoothstep(0.2, 1.0, v.y));
                glaze = lerp(glaze, clay * 0.55 + _Glaze.rgb * 0.8, 0.6 * thin);
                float3 colour = lerp(clay, glaze, cover);
                float smoothness = lerp(0.1, 0.78, cover);

                // Hairline cracks in the glaze, some of them.
                DtCell net = DtVoronoi(Warp(uv, 0.03, 0.004, 52u), DtCells(_Tile.xy, 0.017), _Tile.xy, 0.9, 56u);
                float crack = (1.0 - smoothstep(0.0003, 0.0011, net.edge)) * step(0.001, _Look.w)
                    * smoothstep(0.15, 0.55, DtNoise(uv, DtCells(_Tile.xy, 0.05), 60u) + 0.7 * _Look.w - 0.2) * cover;
                colour *= 1.0 - 0.4 * crack;
                smoothness -= 0.3 * crack;

                // Specks of iron, dark with a pale halo in glaze.
                float2 spots = uv * DtCells(_Tile.xy, 0.007);
                int2 home = (int2)floor(spots);
                float speck = 0.0;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        float3 h = DtHash(DtWrap(c, DtCells(_Tile.xy, 0.007)), 64u);
                        float r = length(spots - c - h.xy) * 0.007;
                        speck = max(speck, step(1.0 - 0.16 * _Weather.x, h.z) * (1.0 - smoothstep(0.0011, 0.0022 + 0.0018 * h.x, r)));
                    }
                }
                colour = lerp(colour, float3(0.03, 0.02, 0.015), 0.85 * speck);
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
