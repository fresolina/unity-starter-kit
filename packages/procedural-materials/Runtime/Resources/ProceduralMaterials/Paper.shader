// Draws the textures of PaperGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write. One sheet over the
// tile: folded in thirds across and halves down, with rings of tea, foxing spots, yellowing, and lines of handwriting,
// each a wavering line of ink in words, with a margin round the page.
Shader "Hidden/Procedural Materials/Paper" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Paper("Paper", Color) = (1, 1, 1, 1)
        [HideInInspector] _Stain("Stain", Color) = (1, 1, 1, 1)
        [HideInInspector] _Ink("Ink", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // age, folds, stains, writing
        float4 _Paper, _Stain, _Ink;

        static const float RowHeight = 0.0085;

        float2 Warp(float2 uv, float metres, float by, uint salt) {
            return uv + float2(DtFbm(uv, DtCells(_Tile.xy, metres), salt, 3), DtFbm(uv, DtCells(_Tile.xy, metres), salt + 4u, 3))
                * by / _Tile.xy;
        }

        // Rings where a cup stood, and the blot of what spilled: ring in x, the stain inside it in y. Each is one of a
        // scatter of points, over and past the edge of its own cell, so that a ring is cut by nothing.
        float2 Rings(float2 uv) {
            int2 count = DtCells(_Tile.xy, 0.2);
            float2 at = Warp(uv, 0.05, 0.004, 9u) * count;
            int2 home = (int2)floor(at);
            float2 stain = 0.0;
            [loop] for (int y = -1; y <= 1; y++) {
                [loop] for (int x = -1; x <= 1; x++) {
                    int2 c = home + int2(x, y);
                    int2 id = DtWrap(c, count);
                    float3 h = DtHash(id, 12u), g = DtHash(id, 13u);
                    float r = length((at - c - (0.2 + 0.6 * h.xy)) * (_Tile.xy / count));
                    float on = step(1.0 - 0.9 * _Look.z, h.z);
                    float radius = 0.028 + 0.05 * g.x;
                    float width = 0.0016 + 0.0024 * g.y;
                    stain.x = max(stain.x, on * exp(-pow((r - radius) / width, 2.0)) * (0.55 + 0.45 * g.z));
                    stain.y = max(stain.y, on * 0.45 * (1.0 - smoothstep(0.0, radius, r)) * g.y);
                }
            }
            return stain;
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 q = Warp(uv, 0.12, 0.005, 3u) * _Tile.xy;

                // Folds, in thirds across the sheet and halves down it: a groove with a lip to either side, worn through
                // in places.
                float d = min(min(abs(q.y - _Tile.y / 3.0), abs(q.y - 2.0 * _Tile.y / 3.0)), abs(q.x - 0.5 * _Tile.x));
                float worn = smoothstep(-0.25, 0.25, DtFbm(uv, DtCells(_Tile.xy, 0.07), 16u, 3) + 0.6 * (_Look.y - 0.5));
                float groove = exp(-pow(d / 0.0013, 2.0)) * worn * step(0.001, _Look.y);
                float lip = exp(-pow((d - 0.0032) / 0.0018, 2.0)) * worn * step(0.001, _Look.y);
                float height = -0.0006 * groove + 0.00018 * lip
                    + 0.0005 * DtFbm(uv, DtCells(_Tile.xy, 0.09), 8u, 3)
                    + 0.00008 * DtFbm(uv, DtCells(_Tile.xy, 0.0025), 20u, 3);

                // Lines of writing in a margin: a row each, some left blank, words that start and stop, strokes that
                // waver up and down.
                float2 page = uv * _Tile.xy;
                float margin = step(0.035, page.x) * step(page.x, _Tile.x - 0.035) * step(0.04, page.y) * step(page.y, _Tile.y - 0.04);
                float rowAt = page.y / RowHeight;
                int row = (int)floor(rowAt);
                float across = 0.5 * (RowHeight - 0.002) * 0.2;
                float inRow = (frac(rowAt) - 0.35) * RowHeight;
                float words = smoothstep(-0.12, 0.12, DtNoise(float2(uv.x, 0.5), int2(DtCells(_Tile.xy, 0.05).x, 1), 72u + (uint)row * 3u));
                float scribble = DtNoise(float2(uv.x, 0.5), int2(DtCells(_Tile.xy, 0.0036).x, 1), 76u + (uint)row * 5u);
                float thin = 0.00034 + 0.0003 * (0.5 + 0.5 * scribble);
                float stroke = 1.0 - smoothstep(thin, thin + 0.0004, abs(inRow - 0.0016 * scribble));
                float blank = step(0.1, DtHash1(int2(row, 0), 70u));
                float ink = stroke * words * blank * margin * _Look.w * 1.2;
                return float4(height, groove + 0.6 * lip, 0.0, saturate(ink));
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

                // Paper: pale, mottled, and yellowed in clouds.
                float3 paper = _Paper.rgb * (1.0 + 0.12 * DtFbm(uv, DtCells(_Tile.xy, 0.06), 24u, 4)
                    + 0.035 * DtNoise(uv, DtCells(_Tile.xy, 0.0015), 28u));
                float yellow = smoothstep(-0.25, 0.4, DtFbm(uv, DtCells(_Tile.xy, 0.14), 32u, 3) + 0.5 * (_Look.x - 0.4));
                paper = lerp(paper, paper * float3(1.0, 0.84, 0.58), 0.7 * yellow * _Look.x);
                // Foxing: small brown spots, here and there, each with a halo.
                float2 spots = uv * DtCells(_Tile.xy, 0.012);
                int2 home = (int2)floor(spots);
                float fox = 0.0;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        float3 h = DtHash(DtWrap(c, DtCells(_Tile.xy, 0.012)), 40u);
                        float r = length(spots - c - h.xy) * 0.012;
                        float cloud = smoothstep(0.0, 0.5, DtFbm(uv, DtCells(_Tile.xy, 0.09), 44u, 3) + 0.3);
                        fox = max(fox, step(1.0 - 0.1 * _Look.x * cloud, h.z) * (1.0 - smoothstep(0.0006, 0.0017 + 0.0024 * h.x, r)));
                    }
                }
                float2 rings = Rings(uv);
                float3 colour = lerp(paper, _Stain.rgb * (0.85 + 0.3 * DtNoise(uv, DtCells(_Tile.xy, 0.01), 48u)), 0.65 * fox);
                colour = lerp(colour, paper * float3(0.95, 0.78, 0.55), rings.y);
                colour = lerp(colour, _Stain.rgb, 0.7 * rings.x);
                // A fold wears the paper pale along its crest and dirty in its groove.
                colour = lerp(colour, colour * 1.12, 0.5 * saturate(v.y) * (1.0 - smoothstep(0.0, 0.6, v.y)));
                colour *= 1.0 - 0.1 * smoothstep(0.6, 1.0, v.y);
                // Ink soaks in a little brown at its edges.
                colour = lerp(colour, _Ink.rgb * (0.8 + 0.5 * DtNoise(uv, DtCells(_Tile.xy, 0.006), 52u)), 0.9 * v.w);
                float smoothness = lerp(0.14, 0.28, v.w);
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
