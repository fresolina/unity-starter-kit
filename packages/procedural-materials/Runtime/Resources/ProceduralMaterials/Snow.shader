// Draws the textures of SnowGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
Shader "Hidden/Procedural Materials/Snow" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Snow("Snow", Color) = (1, 1, 1, 1)
        [HideInInspector] _Shade("Shade", Color) = (1, 1, 1, 1)
        [HideInInspector] _Debris("Debris", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // drifts, wind, litter
        float4 _Snow, _Shade, _Debris;
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Needles and bits of twig, at most one in each cell of 6 cm: 1 on one, and its shade.
            float Litter(float2 uv, out float value) {
                int2 count = DtCells(_Tile.xy, 0.06);
                float2 size = _Tile.xy / count;
                float2 at = uv * count;
                int2 home = (int2)floor(at);
                float mask = 0.0;
                value = 0.0;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        int2 id = DtWrap(c, count);
                        float3 h = DtHash(id, 300u), k = DtHash(id, 301u);
                        if (h.x > _Look.z) {
                            continue;
                        }
                        float2 p = DtRotate((at - c - h.yz) * size, k.x * 6.2831853);
                        float d, width;
                        if (k.y < 0.85) {
                            // A pair of needles from one base.
                            float long_ = 0.026 + 0.022 * k.z;
                            float2 base = float2(-long_ * 0.5, 0.0);
                            d = min(DtSegment(p, base, base + float2(long_, long_ * 0.11)),
                                DtSegment(p, base, base + float2(long_ * 0.95, -long_ * 0.13)));
                            width = 0.0009;
                        } else {
                            // A crooked bit of twig with a stub of a branch.
                            float long_ = 0.012 + 0.014 * k.z;
                            float2 a = float2(-long_ * 2.0, long_ * 0.25 * (k.z - 0.5)), b = float2(-long_ * 0.5, -long_ * 0.2);
                            float2 m = float2(long_ * 0.7, long_ * 0.15), e = float2(long_ * 2.0, -long_ * 0.3);
                            d = min(min(DtSegment(p, a, b), DtSegment(p, b, m)),
                                min(DtSegment(p, m, e), DtSegment(p, m, m + float2(long_ * 0.5, long_ * 0.55))));
                            width = 0.0017;
                        }
                        // Snow lies over parts of what has fallen.
                        float on = smoothstep(width + 0.0007, width - 0.0007, d)
                            * saturate(0.75 + 2.0 * DtNoise(uv, DtCells(_Tile.xy, 0.018), 302u));
                        if (on > mask) {
                            mask = on;
                            value = frac(k.x * 13.0 + h.y);
                        }
                    }
                }
                return mask;
            }

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 warp = float2(DtFbm(uv, DtCells(_Tile.xy, 0.7), 11, 4), DtFbm(uv, DtCells(_Tile.xy, 0.7), 15, 4));
                float2 w = uv + warp * 0.18 / _Tile.xy;
                float drift = DtFbm(w, DtCells(_Tile.xy, 1.1), 20, 3) * 0.06 + DtFbm(w, DtCells(_Tile.xy, 0.32), 24, 3) * 0.022;
                // The wind's ripples: steeper on their lee side, and only where it has had hold.
                float phase = 6.2831853 * (3.0 * w.x + 17.0 * w.y) + 3.0 * DtFbm(uv, DtCells(_Tile.xy, 0.5), 28, 3);
                float ripple = sin(phase) + 0.3 * sin(2.0 * phase + 0.6);
                float hold = smoothstep(-0.1, 0.3, DtFbm(uv, DtCells(_Tile.xy, 0.9), 32, 3));
                float height = _Look.x * drift + _Look.y * 0.0042 * ripple * hold
                    + 0.0014 * DtFbm(uv, DtCells(_Tile.xy, 0.05), 36, 3)
                    + 0.00025 * DtNoise(uv, DtCells(_Tile.xy, 0.008), 40);
                float value;
                float litter = Litter(uv, value);
                return float4(height + 0.0008 * litter, value, litter, saturate(height / 0.05 + 0.55));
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
                float3 colour = lerp(_Shade.rgb, _Snow.rgb, saturate(v.w * 1.3 - 0.15
                    + 0.35 * DtFbm(uv, DtCells(_Tile.xy, 0.3), 50, 4)));
                float grain = DtNoise(uv, DtCells(_Tile.xy, 0.004), 54);
                colour *= 1.0 + 0.03 * grain + 0.04 * DtFbm(uv, DtCells(_Tile.xy, 0.03), 56, 3);
                float smoothness = 0.32 + 0.12 * DtFbm(uv, DtCells(_Tile.xy, 0.4), 60, 3);
                // Single crystals that catch the light.
                float glint = DtHash1(DtWrap(texel / 2, (int2)_Tile.zw / 2), 64u);
                if (glint > 0.992) {
                    smoothness = 0.86;
                    colour *= 1.08;
                }
                float3 litter = _Debris.rgb * (0.6 + 0.8 * v.y);
                colour = lerp(colour, litter, v.z);
                smoothness = lerp(smoothness, 0.15, v.z);
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
