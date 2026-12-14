// Draws the textures of EarthGenerator. See DynamicTexturesDerive.hlsl for what the two passes write.
Shader "Hidden/Dynamic Textures/Earth" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Soil("Soil", Color) = (1, 1, 1, 1)
        [HideInInspector] _Dust("Dust", Color) = (1, 1, 1, 1)
        [HideInInspector] _Pebble("Pebble", Color) = (1, 1, 1, 1)
        [HideInInspector] _Straw("Straw", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesDerive.hlsl"

        float4 _Look;       // pebbles, straws, damp
        float4 _Soil, _Dust, _Pebble, _Straw;

        // One layer of pebbles, at most one in each cell of a size in metres: how far a pebble of the nearest rises above
        // the soil, and its shade. Its outline is an ellipse bent by noise.
        void Pebbles(float2 uv, float2 bent, float cell, float share, uint salt, inout float height, inout float mask,
            inout float shade) {
            int2 count = DtCells(_Tile.xy, cell);
            float2 size = _Tile.xy / count;
            float2 at = bent * count;
            int2 home = (int2)floor(at);
            [unroll] for (int y = -1; y <= 1; y++) {
                [unroll] for (int x = -1; x <= 1; x++) {
                    int2 c = home + int2(x, y);
                    int2 id = DtWrap(c, count);
                    float3 h = DtHash(id, salt), k = DtHash(id, salt + 1);
                    if (h.x > share) {
                        continue;
                    }
                    float2 p = (at - c - 0.25 - 0.5 * h.yz) * size;
                    float angle = k.x * 6.2831853;
                    float2 axis = float2(cos(angle), sin(angle));
                    p = float2(dot(p, axis), dot(p, float2(-axis.y, axis.x)));
                    float radius = cell * (0.1 + 0.32 * k.y * k.y);
                    float d = length(p / float2(1.0, 0.55 + 0.4 * k.z)) / radius;
                    if (d < 1.0) {
                        float rise = radius * 0.45 * sqrt(1.0 - d * d);
                        height = max(height, rise);
                        mask = 1.0;
                        shade = frac(k.x * 17.0 + h.x * 5.0);
                    }
                }
            }
        }

        // Loose straws, at most one in each cell of 14 cm: 1 on a straw, and its shade.
        float Straws(float2 bent, out float shade) {
            int2 count = DtCells(_Tile.xy, 0.14);
            float2 size = _Tile.xy / count;
            float2 at = bent * count;
            int2 home = (int2)floor(at);
            float mask = 0.0;
            shade = 0.0;
            [unroll] for (int y = -1; y <= 1; y++) {
                [unroll] for (int x = -1; x <= 1; x++) {
                    int2 c = home + int2(x, y);
                    int2 id = DtWrap(c, count);
                    float3 h = DtHash(id, 300), k = DtHash(id, 301);
                    if (h.x > _Look.y) {
                        continue;
                    }
                    float2 p = (at - c - h.yz) * size;
                    float angle = k.x * 6.2831853;
                    float2 axis = float2(cos(angle), sin(angle));
                    float half = 0.02 + 0.045 * k.y;
                    float along = clamp(dot(p, axis), -half, half);
                    float width = 0.0009 + 0.0009 * k.z;
                    float on = smoothstep(width + 0.0007, width - 0.0007, length(p - axis * along));
                    if (on > mask) {
                        mask = on;
                        shade = k.z;
                    }
                }
            }
            return mask;
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Height; then a pebble's shade, 1 on a pebble, and 1 on a straw.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 bent = uv + float2(DtFbm(uv, DtCells(_Tile.xy, 0.02), 11, 3),
                    DtFbm(uv, DtCells(_Tile.xy, 0.02), 15, 3)) * 0.006 / _Tile.xy;
                // Trodden unevenness, clods and grit.
                float soil = 0.012 * DtFbm(uv, DtCells(_Tile.xy, 0.4), 20, 3)
                    + 0.004 * DtFbm(uv, DtCells(_Tile.xy, 0.07), 24, 3)
                    + 0.0025 * abs(DtFbm(uv, DtCells(_Tile.xy, 0.025), 28, 3))
                    + 0.0009 * DtNoise(uv, DtCells(_Tile.xy, 0.005), 32)
                    + 0.0005 * DtNoise(uv, DtCells(_Tile.xy, 0.0022), 33);
                float rise = 0.0, mask = 0.0, shade = 0.0;
                Pebbles(uv, bent, 0.09, _Look.x * 0.6, 100, rise, mask, shade);
                Pebbles(uv, bent, 0.035, _Look.x, 110, rise, mask, shade);
                Pebbles(uv, bent, 0.012, _Look.x * 0.8, 120, rise, mask, shade);
                float straw, strawShade;
                straw = Straws(bent, strawShade);
                float height = soil + rise + 0.0015 * straw;
                return float4(height, straw > 0.5 ? strawShade : shade, mask, straw);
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
                float trodden = saturate(DtFbm(uv, DtCells(_Tile.xy, 0.55), 40, 4) * 2.4 + 0.4);
                float3 colour = lerp(_Soil.rgb, _Dust.rgb, trodden);
                float grit = DtNoise(uv, DtCells(_Tile.xy, 0.006), 45);
                float fine = DtNoise(uv, DtCells(_Tile.xy, 0.0024), 46);
                colour *= 1.0 + 0.35 * DtFbm(uv, DtCells(_Tile.xy, 0.09), 50, 4) + 0.3 * grit + 0.3 * fine;
                // Pale and dark grains of sand.
                colour *= 1.0 + 0.7 * saturate((grit + fine - 1.0) * 2.0) - 0.45 * saturate((-grit - fine - 1.0) * 2.0);
                float3 pebble = _Pebble.rgb * (0.55 + 0.75 * v.y)
                    * (1.0 + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.01), 55, 3) + 0.15 * fine);
                // Dust lies on the pebbles too.
                colour = lerp(colour, lerp(pebble, colour, 0.25 + 0.3 * trodden), v.z);
                colour = lerp(colour, _Straw.rgb * (0.6 + 0.7 * v.y), v.w);
                float damp = _Look.z * smoothstep(-0.05, 0.22, DtFbm(uv, DtCells(_Tile.xy, 0.8), 60, 4) + 0.2 * _Look.z - 0.1);
                colour *= lerp(1.0, float3(0.5, 0.48, 0.42), damp);
                float smoothness = lerp(0.05, 0.16, v.z) + 0.35 * damp;
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
