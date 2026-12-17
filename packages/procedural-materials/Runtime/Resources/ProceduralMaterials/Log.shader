// Draws the textures of LogGenerator: a log's side, u along it and v round it, or its sawn end. See
// ProceduralMaterialsDerive.hlsl for what the two passes write.
Shader "Hidden/Procedural Materials/Log" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Wood("Wood", Color) = (1, 1, 1, 1)
        [HideInInspector] _Silver("Silver", Color) = (1, 1, 1, 1)
        [HideInInspector] _Bark("Bark", Color) = (1, 1, 1, 1)
        [HideInInspector] _InnerBark("Inner Bark", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"

        float4 _Look;       // bark, cracks, knots, 1 on a sawn end
        float4 _Wood, _Silver, _Bark, _InnerBark;

        // Knots, at most one in each cell: how far inside one a point is (0 outside, 1 at its middle), and how far the
        // grain bends out round it, across the log.
        float2 Knot(float2 p, float amount) {
            int2 count = DtCells(_Tile.xy, float2(0.4, 0.2));
            float2 size = _Tile.xy / count;
            int2 at = (int2)floor(p / size);
            float2 result = 0.0;
            for (int y = -1; y <= 1; y++) {
                for (int x = -1; x <= 1; x++) {
                    int2 cell = at + int2(x, y);
                    float3 h = DtHash(DtWrap(cell, count), 61), h2 = DtHash(DtWrap(cell, count), 62);
                    if (h.z > amount) continue;
                    float2 d = p - (cell + 0.15 + 0.7 * h.xy) * size;
                    float radius = 0.011 + 0.024 * h2.x * h2.x;
                    result.x = max(result.x, saturate(1.0 - length(d / float2(radius * 1.5, radius))));
                    float2 q = d / float2(radius * 5.0, radius * 2.2);
                    result.y += (d.y < 0.0 ? -1.0 : 1.0) * 1.6 * radius * exp(-dot(q, q));
                }
            }
            return result;
        }

        // Drying cracks along the log, at most one in each cell, thinning to both ends. 0 outside, 1 deep in one.
        float Check(float2 p, float2 uv, float amount) {
            int2 count = DtCells(_Tile.xy, float2(0.45, 0.045));
            float2 size = _Tile.xy / count;
            int2 at = (int2)floor(p / size);
            float wander = 0.0035 * DtFbm(uv, DtCells(_Tile.xy, float2(0.08, 0.05)), 71, 3);
            float result = 0.0;
            for (int y = -1; y <= 1; y++) {
                for (int x = -1; x <= 1; x++) {
                    int2 cell = at + int2(x, y);
                    float3 h = DtHash(DtWrap(cell, count), 72), h2 = DtHash(DtWrap(cell, count), 73);
                    if (h.z > amount * 0.9) continue;
                    float2 d = p - (cell + h.xy) * size;
                    float taper = saturate(1.0 - abs(d.x) / (0.09 + 0.3 * h2.x * h2.x));
                    float width = (0.0016 + 0.006 * h2.y * h2.y) * sqrt(taper);
                    result = max(result, taper > 0.0 ? smoothstep(width, width * 0.3, abs(d.y + wander)) : 0.0);
                }
            }
            return result;
        }

        // Distance in metres from the middle of a sawn end, and the angle round it.
        float2 Polar(float2 uv, out float2 from) {
            from = (uv - 0.5) * _Tile.xy;
            return float2(length(from), atan2(from.y, from.x));
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Height; then 1 in a crack, the bark (1 on it, between 0 and 1 on the inner bark at its edge) and the
            // knot or, on an end, the late wood.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 p = uv * _Tile.xy;
                if (_Look.w > 0.5) {
                    float2 from;
                    float2 polar = Polar(uv, from);
                    float ragged = 0.004 * DtFbm(uv, DtCells(_Tile.xy, 0.02), 11, 3);
                    float r = polar.x + ragged;
                    // The pith is a little off the middle, and no ring is a true circle.
                    float ring = length(from - float2(0.008, -0.005)) + 0.6 * ragged;
                    float late = DtLateWood(ring / 0.0055, 3, 0.1);
                    float crack = 0.0;
                    for (int k = 0; k < 6; k++) {
                        float3 h = DtHash(int2(k, 0), 21);
                        if (h.z > _Look.y * 0.8) continue;
                        float angle = (k + h.x) * 1.0471976 - 3.14159265;
                        float turn = polar.y - angle;
                        turn -= 6.2831853 * round(turn / 6.2831853);
                        float reach = 0.045 + 0.06 * h.y;
                        float width = 0.0045 * saturate(r / reach) * step(r, reach + 0.04);
                        float aside = abs(turn * r + 0.6 * ragged);
                        crack = max(crack, abs(turn) < 1.0 ? smoothstep(width, width * 0.25, aside) * step(r, reach + 0.035) : 0.0);
                    }
                    float bark = smoothstep(0.088, 0.093, r);
                    float inner = smoothstep(0.081, 0.085, r);
                    float height = 0.0006 * late + 0.0008 * DtNoise(uv, DtCells(_Tile.xy, float2(0.004, 0.03)), 31)
                        + 0.003 * bark - 0.005 * crack;
                    return float4(height, crack, max(bark, 0.45 * inner), late);
                }
                float2 knot = Knot(p, _Look.z);
                float2 bent = uv;
                bent.y -= knot.y / _Tile.y;
                bent.y += 0.006 * DtFbm(uv, DtCells(_Tile.xy, float2(0.5, 0.2)), 13, 3);
                float grain = DtFbm(bent, DtCells(_Tile.xy, float2(0.22, 0.007)), 17, 3);
                float crack = max(Check(float2(p.x, bent.y * _Tile.y), uv, _Look.y),
                    0.6 * step(0.01, _Look.y) * smoothstep(0.035, 0.0, abs(DtNoise(bent, DtCells(_Tile.xy, float2(0.3, 0.014)), 19)))
                        * saturate(DtNoise(uv, DtCells(_Tile.xy, float2(0.25, 0.1)), 23) * 3.0));
                float height = 0.004 * DtFbm(uv, DtCells(_Tile.xy, float2(0.35, 0.1)), 29, 3) + 0.0012 * grain
                    + 0.002 * smoothstep(0.0, 0.5, knot.x) - 0.005 * crack;

                // Bark: ragged patches, longer along the log, in ridged plates.
                float cover = DtFbm(uv, DtCells(_Tile.xy, float2(0.65, 0.14)), 41, 3)
                    + 0.22 * DtFbm(uv, DtCells(_Tile.xy, float2(0.05, 0.03)), 47, 3);
                float edge = lerp(0.62, -0.1, _Look.x);
                float bark = smoothstep(edge, edge + 0.012, cover) * step(0.01, _Look.x);
                float inner = smoothstep(edge - 0.045, edge - 0.02, cover) * step(0.01, _Look.x);
                float furrow = 1.0 - smoothstep(0.0, 0.22, abs(DtFbm(uv, DtCells(_Tile.xy, float2(0.07, 0.016)), 53, 2)));
                height = lerp(height, 0.0055 + 0.002 * DtFbm(uv, DtCells(_Tile.xy, 0.012), 59, 3) - 0.0045 * furrow, bark);
                height += 0.0012 * inner * (1.0 - bark);
                return float4(height, crack * (1.0 - bark), max(bark, 0.45 * inner), knot.x);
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
                float3 colour;
                if (_Look.w > 0.5) {
                    float2 from;
                    float2 polar = Polar(uv, from);
                    // Heart wood darker than the sap wood round it; late wood darker still.
                    colour = _Wood.rgb * lerp(0.75, 1.25, smoothstep(0.035, 0.06, polar.x));
                    colour *= 1.0 - 0.45 * s.w;
                    // Weathered grey from outside in, unevenly.
                    float grey = saturate(0.45 + 1.4 * DtFbm(uv, DtCells(_Tile.xy, 0.07), 81, 3));
                    colour = lerp(colour, _Silver.rgb * (1.0 - 0.35 * s.w), 0.55 * grey);
                    colour *= 1.0 + 0.25 * DtNoise(uv, DtCells(_Tile.xy, 0.003), 83);
                } else {
                    float2 along = float2(DtFbm(uv, DtCells(_Tile.xy, float2(0.6, 0.05)), 81, 3),
                        DtFbm(uv, DtCells(_Tile.xy, float2(0.3, 0.009)), 85, 3));
                    float silver = smoothstep(-0.12, 0.3, along.x + 0.5 * along.y);
                    colour = lerp(_Wood.rgb, _Silver.rgb, silver * 0.85);
                    // Fine dark and light fibres along the log.
                    float2 knot = Knot(uv * _Tile.xy, _Look.z);
                    float2 bent = uv - float2(0.0, knot.y / _Tile.y)
                        + float2(0.0, 0.006 * DtFbm(uv, DtCells(_Tile.xy, float2(0.5, 0.2)), 13, 3));
                    float fibre = DtNoise(uv, DtCells(_Tile.xy, float2(0.09, 0.003)), 89);
                    colour *= 1.0 + 0.55 * fibre * fibre * fibre + 0.3 * DtNoise(uv, DtCells(_Tile.xy, float2(0.2, 0.012)), 91)
                        + 0.18 * DtFbm(uv, DtCells(_Tile.xy, 0.25), 93, 3);
                    // Grain lines, parting round the knots, and the knots: a dark heart in a ring of its own.
                    colour *= 1.0 - 0.38 * smoothstep(0.1, 0.0, abs(DtFbm(bent, DtCells(_Tile.xy, float2(0.3, 0.011)), 97, 2)));
                    colour = lerp(colour, _Wood.rgb * 0.8, smoothstep(0.0, 0.15, s.w));
                    colour *= 1.0 - 0.45 * smoothstep(0.16, 0.28, s.w) * smoothstep(0.44, 0.32, s.w);
                    colour = lerp(colour, _Wood.rgb * 0.28, smoothstep(0.45, 0.6, s.w));
                }
                float rough = DtFbm(uv, DtCells(_Tile.xy, 0.012), 95, 3);
                colour = lerp(colour, _InnerBark.rgb * (1.0 + 0.6 * rough), saturate(s.z / 0.45) * 0.9);
                float3 bark = _Bark.rgb * (1.0 + 0.9 * rough) * lerp(0.6, 1.25, saturate(s.x * 220.0 - 0.3));
                colour = lerp(colour, bark, saturate((s.z - 0.45) / 0.55));
                colour *= 1.0 - 0.75 * s.y;
                return DtWrite(texel, s.x, colour, 0.08);
            }
            ENDHLSL
        }
    }
}
