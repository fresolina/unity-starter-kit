// Draws the textures of IronGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
// Forged iron is a dark metal skin, dented by the hammer and rubbed bright on the ridges between the dents. Rust is a
// rough, dull skin that is no metal and eats pits into it.
Shader "Hidden/Procedural Materials/Iron" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Bare("Bare", Color) = (1, 1, 1, 1)
        [HideInInspector] _Black("Black", Color) = (1, 1, 1, 1)
        [HideInInspector] _Rust("Rust", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // rusting, hammered, wear, pitting
        float4 _Bare, _Black, _Rust;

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

            // The hammer's strikes: dishes round scattered points, the deepest wins, and they meet in ridges. -1 to 0.
            float Dented(float2 uv) {
                int2 count = DtCells(_Tile.xy, 0.036);
                float2 at = uv * count;
                int2 home = (int2)floor(at);
                float low = 0.0;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        float3 h = DtHash(DtWrap(c, count), 10u);
                        float2 p = at - c - (0.2 + 0.6 * h.xy);
                        float r = 0.72 + 0.35 * h.z;
                        low = min(low, dot(p, p) / (r * r) - 1.0);
                    }
                }
                return low;
            }

            // Small round pits, 0 to 1 at their bottoms.
            float Pitted(float2 uv, float rust) {
                int2 count = DtCells(_Tile.xy, 0.009);
                float2 cell = _Tile.xy / count;
                float2 at = uv * count;
                int2 home = (int2)floor(at);
                float deep = 0.0;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        int2 id = DtWrap(c, count);
                        float3 h = DtHash(id, 14u), k = DtHash(id, 15u);
                        if (k.x < _Look.w * (0.12 + 0.55 * rust)) {
                            float radius = 0.0014 + 0.0024 * h.z * h.z;
                            float away = length((at - c - h.xy) * cell);
                            deep = max(deep, 1.0 - smoothstep(0.35 * radius, radius, away));
                        }
                    }
                }
                return deep;
            }

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float dent = Dented(Warp(uv, 0.05, 0.006, 2u));
                float height = 0.0014 * _Look.y * dent
                    + 0.0012 * DtFbm(uv, DtCells(_Tile.xy, 0.22), 18, 3)
                    + 0.00007 * DtNoise(uv, DtCells(_Tile.xy, 0.007), 21);

                // Rust breaks out in ragged patches, with freckles round them, and thick rust flakes.
                float rust = 0.0, flake = 0.0;
                if (_Look.x > 0.0) {
                    float patches = DtFbm(Warp(uv, 0.06, 0.025, 40u), DtCells(_Tile.xy, 0.2), 42, 4)
                        + 0.4 * DtFbm(uv, DtCells(_Tile.xy, 0.028), 46, 3) + 0.2 * DtFbm(uv, DtCells(_Tile.xy, 0.007), 52, 2);
                    float level = lerp(0.6, -0.5, _Look.x);
                    rust = smoothstep(level - 0.05, level + 0.13, patches);
                    float freckles = smoothstep(0.22, 0.4,
                        DtFbm(uv, DtCells(_Tile.xy, 0.011), 50, 3) + 0.4 * (patches - level));
                    rust = max(rust, 0.75 * freckles);
                    flake = smoothstep(0.02, 0.14, DtFbm(Warp(uv, 0.03, 0.012, 56u), DtCells(_Tile.xy, 0.05), 60, 3))
                        * smoothstep(0.1, 0.4, patches - level);
                }
                float pit = _Look.w > 0.0 ? Pitted(uv, rust) : 0.0;
                height += rust * (0.0002 + 0.0003 * DtFbm(uv, DtCells(_Tile.xy, 0.012), 63, 3)
                    + 0.00012 * DtNoise(uv, DtCells(_Tile.xy, 0.0035), 66)) + 0.0004 * flake - 0.0005 * pit;

                // Rubbed bright, on the ridges most.
                float rubbed = smoothstep(-0.1, 0.35,
                    DtFbm(Warp(uv, 0.1, 0.03, 64u), DtCells(_Tile.xy, 0.17), 70, 4) + 0.55 * (_Look.z - 0.65));
                float worn = saturate(rubbed + 0.6 * DtFbm(uv, DtCells(_Tile.xy, 0.012), 76, 2) * step(0.001, rubbed))
                    * (0.65 + 0.35 * smoothstep(-0.8, -0.05, dent * step(0.001, _Look.y)))
                    * step(0.001, _Look.z) * (1.0 - smoothstep(0.0, 0.5, rust));
                return float4(height, rust, worn, pit);
            }
            ENDHLSL
        }

        Pass {
            Name "Surface"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Scratches a few centimetres long, 0 to 1.
            float Scratched(float2 uv) {
                int2 count = DtCells(_Tile.xy, 0.05);
                float2 cell = _Tile.xy / count;
                float2 at = uv * count;
                int2 home = (int2)floor(at);
                float line_ = 0.0;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        int2 id = DtWrap(c, count);
                        float3 h = DtHash(id, 74u), k = DtHash(id, 75u);
                        if (k.x < 0.5 * _Look.z) {
                            float2 p = (at - c - h.xy) * cell;
                            float2 along = DtRotate(float2(0.003 + 0.02 * h.z * h.z, 0.0), 6.2831853 * k.y);
                            float away = DtSegment(p, -along, along);
                            float fade = 1.0 - saturate(abs(dot(p, along)) / dot(along, along));
                            line_ = max(line_, (1.0 - smoothstep(0.0003, 0.0012, away)) * sqrt(fade) * (0.2 + 0.8 * k.z));
                        }
                    }
                }
                return line_;
            }

            DtSurfaceExtra Fragment(float4 position : SV_Position) {
                int2 texel = (int2)position.xy;
                float2 uv = DtUv(position);
                float4 v = _Height.Load(int3(texel, 0));

                // The forge's skin, bluish in places and brown in others.
                float3 colour = _Black.rgb * (1.0 + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.09), 80, 4)
                    + 0.12 * DtNoise(uv, DtCells(_Tile.xy, 0.005), 84));
                colour *= 1.0 + float3(0.16, 0.02, -0.12) * DtFbm(uv, DtCells(_Tile.xy, 0.24), 86, 3) * 2.0;
                float metal = 0.85;
                float smoothness = 0.45 + 0.14 * DtFbm(uv, DtCells(_Tile.xy, 0.07), 90, 3);

                float bright = max(v.z * 0.65, 0.5 * Scratched(uv) * (1.0 - smoothstep(0.0, 0.5, v.y)));
                colour = lerp(colour, _Bare.rgb, bright);
                metal = lerp(metal, 1.0, bright);
                smoothness = lerp(smoothness, 0.64, bright);

                // Rust is grainy: old rust dark brown, new rust orange, and darkest where it creeps over the iron.
                float speck = DtNoise(uv, DtCells(_Tile.xy, 0.004), 96);
                float3 rust = _Rust.rgb * (0.95 + 0.45 * DtFbm(uv, DtCells(_Tile.xy, 0.013), 92, 3) + 0.3 * speck);
                float2 w = Warp(uv, 0.07, 0.025, 94u);
                rust = lerp(rust, _Rust.rgb * float3(0.38, 0.33, 0.31) * (1.0 + 0.4 * speck), smoothstep(-0.12, 0.32,
                    DtFbm(w, DtCells(_Tile.xy, 0.1), 100, 4) + 0.6 * DtFbm(uv, DtCells(_Tile.xy, 0.012), 103, 2)));
                rust = lerp(rust, _Rust.rgb * float3(1.5, 1.35, 0.95),
                    0.6 * smoothstep(0.05, 0.45, DtFbm(w, DtCells(_Tile.xy, 0.045), 104, 3) + 0.4 * speck));
                rust *= 1.0 - 0.3 * (1.0 - smoothstep(0.35, 0.95, v.y));
                colour = lerp(colour, rust, v.y);
                metal *= 1.0 - smoothstep(0.1, 0.75, v.y);
                smoothness = lerp(smoothness, 0.13, v.y);

                colour *= 1.0 - 0.4 * v.w;
                smoothness = lerp(smoothness, 0.2, v.w);
                return DtWriteExtra(texel, v.x, colour, smoothness, metal);
            }
            ENDHLSL
        }
    }
}
