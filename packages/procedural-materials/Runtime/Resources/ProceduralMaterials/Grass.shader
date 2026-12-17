// Draws the textures of GrassGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
// Pass 0 lays blades over one another as a depth buffer would. As in the forest floor, how high a blade reads in the
// normal map is flatter than the order blades lie in, so that compression does not lose thousands of thin edges.
Shader "Hidden/Procedural Materials/Grass" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Soil("Soil", Color) = (1, 1, 1, 1)
        [HideInInspector] _Green("Green", Color) = (1, 1, 1, 1)
        [HideInInspector] _Young("Young", Color) = (1, 1, 1, 1)
        [HideInInspector] _Dry("Dry", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // density, dry, clover
        float4 _Soil, _Green, _Young, _Dry;
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            static const float Soil = 0.0, Blade = 1.0, DryBlade = 2.0, Leaflet = 3.0;

            struct Top {
                float order, height, kind, value, along;
            };

            // Distance to a segment and how far along it the nearest point is.
            float2 Along(float2 p, float2 a, float2 b) {
                float2 pa = p - a, ba = b - a;
                float t = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-12));
                return float2(length(pa - ba * t), t);
            }

            // Tufts: blades that bend away from a point, at most 7 cm long, one tuft in each cell of 6 cm.
            void Tufts(float2 uv, float2 clumps, float lift, uint salt, inout Top top) {
                int2 count = DtCells(_Tile.xy, 0.06);
                float2 size = _Tile.xy / count;
                float2 at = uv * count;
                int2 home = (int2)floor(at);
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        int2 id = DtWrap(c, count);
                        float3 t = DtHash(id, salt);
                        float2 p = (at - c - 0.2 - 0.6 * t.xy) * size;
                        if (dot(p, p) > 0.0064) {
                            continue;
                        }
                        float lean = t.z * 6.2831853;
                        [loop] for (uint k = 0; k < 9; k++) {
                            float3 h = DtHash(id, salt + 1u + k * 2u), g = DtHash(id, salt + 2u + k * 2u);
                            if (h.x > _Look.x) {
                                continue;
                            }
                            float angle = lean + (k + h.y) * 0.698;
                            float length_ = (0.028 + 0.042 * h.z) * (0.75 + 0.5 * clumps.x);
                            float bend = (g.x - 0.5) * 1.6;
                            float2 mid = float2(cos(angle), sin(angle)) * length_ * 0.55;
                            float2 tip = mid + float2(cos(angle + bend), sin(angle + bend)) * length_ * 0.45;
                            float2 first = Along(p, 0.0, mid), second = Along(p, mid, tip);
                            float d = first.x, along = first.y * 0.55;
                            if (second.x < d) {
                                d = second.x;
                                along = 0.55 + second.y * 0.45;
                            }
                            float width = (0.0019 + 0.0019 * g.y) * (1.0 - along * along * 0.8);
                            if (d < width) {
                                float across = d / width;
                                // Blades rise from the tuft and their tips lie over what is round them.
                                float order = lift + 0.012 * sin(along * 2.2) + 0.006 * g.z;
                                if (order > top.order) {
                                    top.order = order;
                                    // Nearly flat: the colour shows the blades, and the height only rounds them a little.
                                    top.height = -0.0058 + 0.0009 * sin(along * 2.2) + 0.00035 * (1.0 - across);
                                    top.kind = h.x > _Look.x * (1.0 - _Look.y * (0.6 + 0.8 * clumps.y)) ? DryBlade : Blade;
                                    top.value = frac(g.x * 17.0 + h.y * 5.0);
                                    top.along = along + (across < 0.18 ? 10.0 : 0.0);    // the midrib
                                }
                            }
                        }
                    }
                }
            }

            // Clover: three round leaflets at the end of a stalk, in patches.
            void Clovers(float2 uv, float patches, inout Top top) {
                int2 count = DtCells(_Tile.xy, 0.035);
                float2 size = _Tile.xy / count;
                float2 at = uv * count;
                int2 home = (int2)floor(at);
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        int2 id = DtWrap(c, count);
                        float3 h = DtHash(id, 500u), g = DtHash(id, 501u);
                        if (h.x > patches) {
                            continue;
                        }
                        float2 p = DtRotate((at - c - 0.15 - 0.7 * h.yz) * size, g.x * 6.2831853);
                        float radius = 0.0065 + 0.005 * g.y;
                        float r = length(p);
                        if (r > radius * 2.0) {
                            continue;
                        }
                        float turn = atan2(p.y, p.x);
                        // Three lobes, each notched at its end.
                        float lobe = abs(cos(turn * 1.5));
                        float edge = radius * (0.35 + 1.45 * pow(lobe, 0.55) - 0.2 * pow(lobe, 8.0));
                        if (r < edge) {
                            float order = 0.014 + 0.008 * g.z;
                            if (order > top.order) {
                                top.order = order;
                                top.height = -0.0048 + 0.0006 * g.z + 0.0008 * smoothstep(0.0, 0.4, 1.0 - r / edge);
                                top.kind = Leaflet;
                                top.value = frac(g.x * 9.0 + h.y);
                                // The pale mark halfway out, and the fold down each leaflet.
                                float mark = 1.0 - smoothstep(0.0, 0.16, abs(r / edge - 0.52 + 0.14 * (1.0 - lobe)));
                                float fold = lobe > 0.985 ? 1.0 : 0.0;
                                top.along = mark + fold * 10.0;
                            }
                        }
                    }
                }
            }

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 bent = uv + float2(DtFbm(uv, DtCells(_Tile.xy, 0.05), 11, 3),
                    DtFbm(uv, DtCells(_Tile.xy, 0.05), 15, 3)) * 0.008 / _Tile.xy;
                // How lush and how dry it grows here, each 0 to 1.
                float2 clumps = saturate(float2(DtFbm(uv, DtCells(_Tile.xy, 0.3), 20, 3),
                    DtFbm(uv, DtCells(_Tile.xy, 0.55), 24, 3)) * 1.4 + 0.5);
                Top top;
                top.order = -0.01;
                top.height = -0.0064 + 0.0016 * DtFbm(uv, DtCells(_Tile.xy, 0.03), 28, 3);
                top.kind = Soil;
                top.value = 0.0;
                top.along = 0.0;
                Tufts(bent, clumps, -0.008, 100u, top);
                Tufts(bent + 0.37, clumps, -0.003, 200u, top);
                Tufts(bent + 0.71, clumps, 0.002, 300u, top);
                Tufts(bent + 0.19, clumps, 0.006, 400u, top);
                if (_Look.z > 0.0) {
                    float patches = smoothstep(0.1, 0.35, DtFbm(uv, DtCells(_Tile.xy, 0.4), 30, 3) - 0.3 + 0.55 * _Look.z);
                    Clovers(bent, patches * 0.85, top);
                }
                return float4(top.height, top.kind, top.value, top.along);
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
                float kind = round(v.y);
                float line_ = v.w >= 10.0 ? 1.0 : 0.0;
                float along = v.w - 10.0 * line_;
                float lush = DtFbm(uv, DtCells(_Tile.xy, 0.45), 40, 4);
                float fine = DtNoise(uv, DtCells(_Tile.xy, 0.003), 44);
                // Between the blades lies thatch: soil and the broken ends of older growth.
                float thatch = saturate(DtFbm(uv, DtCells(_Tile.xy, float2(0.008, 0.02)), 48, 3) * 2.0
                    + DtFbm(uv, DtCells(_Tile.xy, float2(0.02, 0.008)), 52, 3) * 2.0 + 0.3);
                float3 colour = lerp(_Soil.rgb, lerp(_Green.rgb, _Dry.rgb, 0.3) * 0.75, thatch * _Look.x)
                    * (1.0 + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.03), 46, 3) + 0.12 * fine);
                float smoothness = 0.05;
                if (kind == 1.0) {
                    colour = lerp(_Green.rgb, _Young.rgb, saturate(v.z * 1.2 - 0.3 + lush * 1.3));
                    // Darker where it is shaded at the tuft, paler at the tip, with a pale midrib.
                    colour *= (0.72 + 0.4 * along) * (0.9 + 0.2 * frac(v.z * 7.0)) * (1.0 + 0.09 * line_ + 0.04 * fine);
                    smoothness = 0.2;
                } else if (kind == 2.0) {
                    colour = lerp(_Green.rgb, _Dry.rgb, 0.72) * (0.75 + 0.3 * along) * (0.85 + 0.28 * v.z) * (1.0 + 0.06 * line_ + 0.05 * fine);
                    smoothness = 0.12;
                } else if (kind == 3.0) {
                    float mark = saturate(along);
                    colour = lerp(_Green.rgb, _Young.rgb, 0.25 + 0.4 * v.z) * (1.0 + 0.55 * mark - 0.25 * line_ + 0.08 * fine);
                    smoothness = 0.18;
                }
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
