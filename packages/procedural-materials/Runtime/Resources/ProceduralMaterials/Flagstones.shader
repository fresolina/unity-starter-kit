// Draws the textures of FlagstoneGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
Shader "Hidden/Procedural Materials/Flagstones" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _LightStone("LightStone", Color) = (1, 1, 1, 1)
        [HideInInspector] _DarkStone("DarkStone", Color) = (1, 1, 1, 1)
        [HideInInspector] _WarmStone("WarmStone", Color) = (1, 1, 1, 1)
        [HideInInspector] _Grit("Grit", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsStoneGrain.hlsl"

        float4 _Stone;      // flag width, joint, depth, warm share
        float4 _Look;       // roughness, cracks, damp, moss
        float4 _LightStone, _DarkStone, _WarmStone, _Grit;
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Height; then a value per flag, how far into a flag from its joint (in 3 cm, below 0 in the joint) and 1 in
            // a crack.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float rough = _Look.x;
                // Split stone has no straight edges.
                float2 warp = float2(DtFbm(uv, DtCells(_Tile.xy, 0.16), 11, 4), DtFbm(uv, DtCells(_Tile.xy, 0.16), 15, 4));
                float2 bent = uv + warp * (0.012 + 0.03 * rough) / _Tile.xy;
                DtCell flag = DtVoronoi(bent, DtCells(_Tile.xy, _Stone.x), _Tile.xy, 0.85, 21);

                // Some flags are split in two, by a line near their middle.
                float edge = flag.edge, part = 0.0;
                if (flag.hash.y < 0.3) {
                    float angle = flag.hash.z * 3.14159265;
                    float side = dot(flag.local, float2(cos(angle), sin(angle))) - (flag.hash.x - 0.5) * 0.04;
                    edge = min(edge, abs(side));
                    part = side > 0.0 ? 1.0 : 0.0;
                }
                float3 h = frac(flag.hash * float3(7.31, 3.17, 5.79) + part * float3(0.43, 0.71, 0.19));

                float half_ = 0.5 * _Stone.y * (0.75 + 0.8 * saturate(0.5 + 1.5 * DtFbm(uv, DtCells(_Tile.xy, 0.13), 31, 3)));
                float into = edge - half_;
                float face = smoothstep(-0.0015, 0.0025, into);
                float depth = _Stone.z;
                // A rounded shoulder, a tilt, humps, and layers where the stone split along its bed.
                float shoulder = saturate(into / 0.025);
                shoulder = shoulder * (2.0 - shoulder);
                float layers = DtFbm(bent, DtCells(_Tile.xy, 0.45), 41, 3) * 4.0 + h.z * 4.0;
                float terrace = floor(layers) + smoothstep(0.72, 1.0, frac(layers));
                float tone, bumps, solid;
                DtStoneGrain(uv, _Tile.xy, tone, bumps, solid);
                float stone = -depth * (1.0 - shoulder) + dot(flag.local, (h.xy - 0.5) * 0.035 * rough)
                    + (h.z - 0.5) * 0.006 + rough * (0.006 * DtFbm(uv, DtCells(_Tile.xy, 0.14), 45, 4)
                    + 0.0013 * (terrace - 3.0 * h.z)) + 0.35 * bumps;

                // Cracks across a flag: where a broad noise crosses zero, here and there.
                float crack = 0.0;
                if (h.x * 0.97 < _Look.y) {
                    float line_ = DtFbm(bent, DtCells(_Tile.xy, 0.55), 51, 3) + 0.022 * DtFbm(uv, DtCells(_Tile.xy, 0.05), 55, 2);
                    crack = smoothstep(0.014, 0.003, abs(line_))
                        * saturate(0.6 + 2.5 * DtNoise(uv, DtCells(_Tile.xy, 0.25), 57)) * face;
                }
                stone -= 0.003 * crack;

                float grit = -depth + 0.003 * DtFbm(uv, DtCells(_Tile.xy, 0.03), 61, 3)
                    + 0.0012 * DtNoise(uv, DtCells(_Tile.xy, 0.007), 67);
                float height = lerp(grit, max(stone, grit), face);
                return float4(height, h.x, stone > grit ? into / 0.03 : min(into / 0.03, 0.0), crack);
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
                float face = smoothstep(-0.04, 0.06, v.z);
                float3 k = frac(v.y * float3(1.0, 7.31, 23.7));

                float3 stone = lerp(_DarkStone.rgb, _LightStone.rgb, k.x);
                if (k.y < _Stone.w) {
                    stone = lerp(stone, _WarmStone.rgb, 0.85);
                }
                float tone, bumps, solid;
                DtStoneGrain(uv, _Tile.xy, tone, bumps, solid);
                float grain = tone - 0.5;
                stone *= (1.0 + 0.4 * DtFbm(uv, DtCells(_Tile.xy, 0.11), 200, 4)
                    + 0.25 * DtFbm(uv, DtCells(_Tile.xy, 0.018), 207, 3) + 0.8 * grain) * solid;
                stone = lerp(stone, stone * float3(1.3, 1.12, 0.86), saturate(DtFbm(uv, DtCells(_Tile.xy, 0.2), 216, 4) * 2.5));
                stone *= 0.8 + 0.4 * k.z;
                // Where feet have worn the middle of a flag, it is a little paler.
                stone *= 1.0 + 0.1 * saturate(v.z * 0.2);

                // Grit: earth with sand and small stones in it.
                float crumbs = DtNoise(uv, DtCells(_Tile.xy, 0.006), 210);
                float3 grit = _Grit.rgb * (1.0 + 0.5 * DtFbm(uv, DtCells(_Tile.xy, 0.05), 212, 3) + 0.45 * crumbs
                    + 0.8 * saturate(DtNoise(uv, DtCells(_Tile.xy, 0.011), 214) - 0.45));

                float3 colour = lerp(grit, stone, face);
                colour *= 1.0 - 0.55 * v.w;

                // Damp: dark, faintly green patches.
                float damp = _Look.z * smoothstep(-0.1, 0.2, DtFbm(uv, DtCells(_Tile.xy, 0.7), 220, 4) + 0.3 * _Look.z - 0.12);
                colour *= lerp(1.0, float3(0.48, 0.52, 0.42), damp);
                float smoothness = lerp(0.03, 0.1 + 0.25 * saturate(grain - 0.05), face) + 0.34 * damp;

                // Moss: in the joints, and in ragged patches over the edges next to them.
                if (_Look.w > 0.0) {
                    float cover = DtFbm(uv, DtCells(_Tile.xy, 0.5), 230, 3) + 0.5 * DtFbm(uv, DtCells(_Tile.xy, 0.05), 234, 3)
                        - 0.55 * saturate(v.z);
                    float lower = 0.55 - 0.8 * _Look.w;
                    float moss = smoothstep(lower, lower + 0.14, cover) * smoothstep(1.4, 0.4, v.z);
                    float speckle = DtNoise(uv, DtCells(_Tile.xy, 0.006), 240) + 0.5 * DtNoise(uv, DtCells(_Tile.xy, 0.003), 241);
                    float3 green = float3(0.045, 0.085, 0.016) * (1.0 + 0.75 * speckle);
                    colour = lerp(colour, green, moss);
                    smoothness = lerp(smoothness, 0.03, moss);
                }
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
