// Draws the textures of BarkGenerator: u round the trunk, v up it. See ProceduralMaterialsDerive.hlsl for what the two passes
// write.
Shader "Hidden/Procedural Materials/Bark" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Bark("Bark", Color) = (1, 1, 1, 1)
        [HideInInspector] _Inner("Inner", Color) = (1, 1, 1, 1)
        [HideInInspector] _Furrow("Furrow", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // plate width, stretch, furrows, flaking
        float4 _Weather;    // curl, lichens, 1 for scales
        float4 _Bark, _Inner, _Furrow;
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Scales lapping over those below, as slates do, each lifted at its rounded lower edge. Returns as Fragment.
            float4 LappedScales(float2 uv) {
                float width = _Look.x, stretch = _Look.y;
                int2 count = DtCells(_Tile.xy, float2(width, width * stretch * 0.6));
                // An even number of rows, so that the stagger of every other row wraps.
                count.y = max(2, count.y - (count.y & 1));
                float2 size = _Tile.xy / count;
                float2 bent = uv + float2(DtFbm(uv, DtCells(_Tile.xy, width * 0.8), 61, 3),
                    DtFbm(uv, DtCells(_Tile.xy, width * 0.8), 65, 3)) * width * 0.45 / _Tile.xy;
                float2 at = bent * count;
                int2 home = (int2)floor(at);
                float frayed = 0.22 * DtNoise(uv, DtCells(_Tile.xy, 0.011), 75) + 0.12 * DtNoise(uv, DtCells(_Tile.xy, 0.005), 77);
                float top = -1e9, reach = 2.0, lower = 0.0, shade = 0.0;
                [loop] for (int y = -2; y <= 2; y++) {
                    [loop] for (int x = -2; x <= 2; x++) {
                        int2 c = home + int2(x, y);
                        int2 id = DtWrap(c, count);
                        float3 h = DtHash(id, 71), k = DtHash(id, 72);
                        float2 centre = (c + 0.5 + float2(0.5 * (c.y & 1), 0.0) + (h.xy - 0.5) * 0.6) * size;
                        float2 q = (at * size - centre) / (width * float2(0.58 + 0.3 * k.x, stretch * (0.52 + 0.3 * k.y)));
                        float d = length(q) + frayed;
                        // The higher of two scales lies over the lower.
                        float order = centre.y + (h.z - 0.5) * size.y * 0.8;
                        if (d < 1.0 && order > top) {
                            top = order;
                            reach = d;
                            lower = saturate(-q.y);
                            shade = k.z;
                        }
                    }
                }
                // The shade just under the lower edge of a scale that lies higher.
                float shadow = 0.0;
                [loop] for (int y = -2; y <= 2; y++) {
                    [loop] for (int x = -2; x <= 2; x++) {
                        int2 c = home + int2(x, y);
                        int2 id = DtWrap(c, count);
                        float3 h = DtHash(id, 71), k = DtHash(id, 72);
                        float2 centre = (c + 0.5 + float2(0.5 * (c.y & 1), 0.0) + (h.xy - 0.5) * 0.6) * size;
                        float2 q = (at * size - centre) / (width * float2(0.58 + 0.3 * k.x, stretch * (0.52 + 0.3 * k.y)));
                        float d = length(q) + frayed;
                        if (d >= 1.0 && centre.y + (h.z - 0.5) * size.y * 0.8 > top && q.y < 0.3) {
                            shadow = max(shadow, saturate(1.0 - (d - 1.0) / 0.3));
                        }
                    }
                }
                float rough = DtFbm(uv, DtCells(_Tile.xy, 0.012), 25, 3);
                float rise = top > -1e8 ? smoothstep(1.0, 0.76, reach) : 0.0;
                float height = -0.006 + (0.0012 + 0.0022 * _Weather.x * lower) * rise + 0.0014 * rough - 0.0008 * shadow;
                float gap = top > -1e8 ? 0.0 : 0.8;
                float layers = DtFbm(bent, DtCells(_Tile.xy, width * 0.8), 31, 3) * 6.0 + shade * 3.0;
                return float4(height, max(gap, shadow * (0.35 + 0.5 * _Look.z)), layers, shade);
            }

            // Height; then 1 in a furrow, the layer of the flakes and the plate's shade.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                if (_Weather.z > 0.5) {
                    return LappedScales(uv);
                }
                float width = _Look.x, stretch = _Look.y;
                // The plates are cut from a warped sheet, so that no border is straight.
                float2 warp = float2(DtFbm(uv, DtCells(_Tile.xy, float2(width, width * 1.5)), 11, 4),
                    DtFbm(uv, DtCells(_Tile.xy, float2(width, width * 1.5)), 15, 4));
                float2 w = uv + warp * width * float2(0.8, 0.5) / _Tile.xy;
                // Cells in a sheet squeezed along the trunk come out long when it is stretched back.
                float2 squeezed = _Tile.xy / float2(1.0, stretch);
                DtCell plate = DtVoronoi(w, DtCells(squeezed, width), squeezed, 0.9, 21);
                float edge = plate.edge / length(plate.towards / float2(1.0, stretch));

                float rough = DtFbm(uv, DtCells(_Tile.xy, 0.012), 25, 3);
                // Breaks across a plate are thinner and shallower than the furrows up the trunk.
                float upright = abs(plate.towards.x);
                // Shallow furrows are narrow too.
                float gap = width * (0.035 + 0.07 * plate.hash.x) * lerp(0.5, 1.0, upright) * lerp(0.3, 1.1, _Look.z)
                    * saturate(0.8 + 1.4 * DtFbm(uv, DtCells(_Tile.xy, float2(0.05, 0.15)), 27, 2));
                float d = edge + rough * width * 0.12;
                float furrow = 1.0 - smoothstep(gap * 0.3, gap * 1.7 + 0.0015, d);
                float rise = smoothstep(0.0, gap * 2.5 + 0.004, d);

                // Layers flaked off in steps, at sharp ledges.
                float layers = DtFbm(w, DtCells(_Tile.xy, float2(width * 0.7, width * 1.4)), 31, 3) * 7.0 + plate.hash.y * 3.0;
                float terrace = floor(layers) + smoothstep(0.7, 1.0, frac(layers));
                // A scale's lower edge lifts away from the trunk.
                float lower = saturate(-plate.local.y / (0.5 * width)) * rise;

                float height = -0.007 + (0.003 + 0.007 * _Look.z) * rise * lerp(0.7, 1.0, upright)
                    + 0.00065 * _Look.w * terrace * rise + 0.0035 * _Weather.x * lower + 0.0014 * rough;
                return float4(height, furrow * lerp(0.6, 1.0, upright) * lerp(0.55, 1.0, saturate(_Look.z * 1.3)), layers, plate.hash.z);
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
                // Which layers show the bark under the outer one, and the shaded line under each ledge.
                float layer = floor(s.z);
                float inner = step(0.66, frac(layer * 0.381 + s.w * 0.6)) * _Look.w;
                float ledge = smoothstep(0.62, 0.78, frac(s.z)) * smoothstep(0.98, 0.84, frac(s.z));
                float fibre = DtFbm(uv, DtCells(_Tile.xy, float2(0.004, 0.03)), 41, 3);
                float speckle = DtNoise(uv, DtCells(_Tile.xy, 0.005), 45);
                float3 colour = lerp(_Bark.rgb, _Inner.rgb, inner * 0.85);
                colour *= 0.78 + 0.44 * s.w;
                colour *= 1.0 + 0.6 * DtFbm(uv, DtCells(_Tile.xy, 0.03), 47, 3) + 0.45 * fibre + 0.14 * speckle;
                colour *= 1.0 - 0.3 * ledge * _Look.w;
                colour = lerp(colour, _Furrow.rgb * (1.0 + 0.7 * fibre + 0.2 * speckle), s.y);

                // Lichen: ragged pale patches, mostly on what stands out.
                if (_Weather.y > 0.0) {
                    float cover = DtFbm(uv, DtCells(_Tile.xy, 0.2), 51, 3) + 0.45 * DtFbm(uv, DtCells(_Tile.xy, 0.018), 55, 3);
                    float edge = lerp(0.5, 0.05, _Weather.y);
                    float lichen = smoothstep(edge, edge + 0.12, cover) * (1.0 - s.y);
                    float3 pale = float3(0.20, 0.25, 0.19) * (1.0 + 0.5 * speckle + 0.4 * DtNoise(uv, DtCells(_Tile.xy, 0.012), 59));
                    colour = lerp(colour, pale, lichen * 0.8);
                }
                return DtWrite(texel, s.x, colour, 0.08);
            }
            ENDHLSL
        }
    }
}
