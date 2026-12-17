// Draws the textures of LeatherGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
// Leather's grain is a crowd of small rounded pebbles with creases between them, and longer folds where the hide bends.
// Use rubs the finish off the tops, where the paler skin shows.
Shader "Hidden/Procedural Materials/Leather" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Colour("Colour", Color) = (1, 1, 1, 1)
        [HideInInspector] _Rubbed("Rubbed", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // grain, pebbling, creases, wear
        float _Gloss;
        float4 _Colour, _Rubbed;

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

            // Where a wandering noise crosses nothing: thin lines, 1 on them.
            float Crossing(float noise, float width) {
                return 1.0 - smoothstep(0.0, width, abs(noise));
            }

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 at = Warp(Warp(uv, 0.011, 0.0013, 3u), 0.0036, 0.0006, 11u);
                DtCell cell = DtVoronoi(at, DtCells(_Tile.xy, _Look.x), _Tile.xy, 0.95, 10u);
                // Rounded tops, narrow creases, some deeper than others.
                float pebble = sqrt(saturate(cell.edge / (_Look.x * (0.22 + 0.2 * cell.hash.z))));

                // Folds lie side by side, one way in one place and the other way in another.
                float2 f = Warp(uv, 0.08, 0.016, 20u);
                float way = DtFbm(uv, DtCells(_Tile.xy, 0.2), 38u, 3) + 0.5 * (_Look.z - 0.55);
                float across = smoothstep(0.02, 0.22, way) * step(0.001, _Look.z);
                float along = smoothstep(0.02, 0.22, DtFbm(uv, DtCells(_Tile.xy, 0.17), 44u, 3) + 0.5 * (_Look.z - 0.6)
                    - max(way, 0.0)) * step(0.001, _Look.z);
                float fold = max(across * Crossing(DtFbm(f, DtCells(_Tile.xy, float2(0.13, 0.022)), 30u, 2), 0.07),
                    along * Crossing(DtFbm(f, DtCells(_Tile.xy, float2(0.022, 0.13)), 34u, 2), 0.07));
                float fine = max(across, along)
                    * Crossing(DtFbm(Warp(uv, 0.03, 0.006, 70u), DtCells(_Tile.xy, float2(0.045, 0.01)), 74u, 2), 0.09);

                float height = _Look.y * 0.0003 * pebble * (0.7 + 0.6 * cell.hash.x)
                    + 0.0009 * DtFbm(uv, DtCells(_Tile.xy, 0.13), 40u, 3)
                    - 0.00035 * fold - 0.0001 * fine;
                return float4(height, max(fold, 0.5 * fine), pebble, cell.hash.y);
            }
            ENDHLSL
        }

        Pass {
            Name "Surface"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Short, thin marks, more of them where the leather is worn.
            float Scuffed(float2 uv) {
                int2 count = DtCells(_Tile.xy, 0.03);
                float2 cell = _Tile.xy / count;
                float2 at = uv * count;
                int2 home = (int2)floor(at);
                float mark = 0.0;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        int2 id = DtWrap(c, count);
                        float3 h = DtHash(id, 80u), k = DtHash(id, 81u);
                        if (k.x < 0.45 * _Look.w) {
                            float2 p = (at - c - h.xy) * cell;
                            float2 reach = DtRotate(float2(0.002 + 0.009 * h.z * h.z, 0.0), 6.2831853 * k.y);
                            mark = max(mark, (1.0 - smoothstep(0.0001, 0.0006, DtSegment(p, -reach, reach))) * k.z);
                        }
                    }
                }
                return mark;
            }

            DtSurface Fragment(float4 position : SV_Position) {
                int2 texel = (int2)position.xy;
                float2 uv = DtUv(position);
                float4 v = _Height.Load(int3(texel, 0));

                // Dyed hide is mottled, a little from pebble to pebble too, and darker in the creases.
                float mottle = DtFbm(Warp(uv, 0.05, 0.02, 48u), DtCells(_Tile.xy, 0.09), 50u, 4);
                float3 colour = _Colour.rgb * (1.0 + 0.55 * mottle + 0.16 * DtFbm(uv, DtCells(_Tile.xy, 0.012), 54u, 3));
                colour *= 1.0 + 0.2 * (v.w - 0.5);
                colour *= lerp(0.68, 1.0, saturate(v.z * 1.4));

                // Use rubs the tops pale.
                float rub = smoothstep(-0.08, 0.32,
                    DtFbm(Warp(uv, 0.05, 0.018, 60u), DtCells(_Tile.xy, 0.1), 62u, 4) + 0.55 * (_Look.w - 0.65))
                    * step(0.001, _Look.w);
                float worn = saturate(rub * (0.45 + 0.55 * v.z) * (1.0 + 0.6 * DtFbm(uv, DtCells(_Tile.xy, 0.025), 66u, 3)));
                float3 rubbed = _Rubbed.rgb * (0.92 + 0.35 * DtFbm(uv, DtCells(_Tile.xy, 0.004), 78u, 2));
                colour = lerp(colour, rubbed, 0.5 * worn);
                // Scuffs: fine pale marks where something has scraped it.
                float scuff = Scuffed(uv);
                colour = lerp(colour, _Rubbed.rgb, 0.6 * scuff);
                // A fold wears the finish where it is rubbed, and holds dirt elsewhere.
                colour = lerp(colour, lerp(_Colour.rgb * 0.55, _Rubbed.rgb, rub), 0.55 * v.y);

                float smoothness = lerp(0.2, 0.62, _Gloss) + 0.09 * (v.z - 0.6) + 0.1 * mottle - 0.1 * worn - 0.12 * v.y - 0.12 * scuff;
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
