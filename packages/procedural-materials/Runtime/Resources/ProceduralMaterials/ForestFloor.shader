// Draws the textures of ForestFloorGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
// Pass 0 lays things on the soil as a depth buffer would: the highest wins, and keeps what kind it is, a random value
// of its own and a mask for its details (veins, scale tips). How high it reads in the normal map is kept apart from
// that order, and is flatter: the steep sides of thousands of thin things would be lost by the compression, and shimmer.
Shader "Hidden/Procedural Materials/ForestFloor" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Soil("Soil", Color) = (1, 1, 1, 1)
        [HideInInspector] _Needle("Needle", Color) = (1, 1, 1, 1)
        [HideInInspector] _OldNeedle("Old Needle", Color) = (1, 1, 1, 1)
        [HideInInspector] _Leaf("Leaf", Color) = (1, 1, 1, 1)
        [HideInInspector] _OldLeaf("Old Leaf", Color) = (1, 1, 1, 1)
        [HideInInspector] _Twig("Twig", Color) = (1, 1, 1, 1)
        [HideInInspector] _Cone("Cone", Color) = (1, 1, 1, 1)
        [HideInInspector] _Moss("Moss", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // needles, leaves, twigs, cones
        float _Mosses;
        float4 _Soil, _Needle, _OldNeedle, _Leaf, _OldLeaf, _Twig, _Cone, _Moss;

        static const float Soil = 0.0, Needle = 1.0, Leaf = 2.0, Twig = 3.0, Cone = 4.0, Moss = 5.0;

        // What covers a texel.
        struct Top {
            float order;    // how high it was laid
            float height;   // how high it reads
            float kind, value, detail;
        };

        void Lay(inout Top top, float order, float height, float kind, float value, float detail) {
            if (order > top.order) {
                top.order = order;
                top.height = height;
                top.kind = kind;
                top.value = value;
                top.detail = detail;
            }
        }

        // Pairs of pine needles joined at their base, two pairs at most in each cell of 35 mm.
        void Needles(float2 uv, float ground, float lift, float share, uint salt, inout Top top) {
            int2 count = DtCells(_Tile.xy, 0.035);
            float2 size = _Tile.xy / count;
            float2 at = uv * count;
            int2 home = (int2)floor(at);
            [loop] for (int y = -1; y <= 1; y++) {
                [loop] for (int x = -1; x <= 1; x++) {
                    int2 c = home + int2(x, y);
                    int2 id = DtWrap(c, count);
                    [loop] for (uint k = 0; k < 2; k++) {
                        float3 h = DtHash(id, salt + k * 2u), g = DtHash(id, salt + k * 2u + 1u);
                        if (h.x > share) {
                            continue;
                        }
                        float2 p = (at - c - h.yz) * size;
                        float half = 0.012 + 0.018 * g.y;
                        if (dot(p, p) > (half + 0.003) * (half + 0.003)) {
                            continue;
                        }
                        p = DtRotate(p, g.x * 6.2831853);
                        float2 base = float2(-half, 0.0);
                        float spread = 0.08 + 0.12 * g.z;
                        float width = 0.0007 + 0.0004 * frac(h.x * 13.0);
                        float d = min(DtSegment(p, base, base + 2.0 * half * float2(cos(spread), sin(spread))),
                            DtSegment(p, base, base + 2.0 * half * float2(cos(spread), -sin(spread)))) / width;
                        if (d < 1.0) {
                            float order = lift + 0.0008 * sqrt(1.0 - d * d) + 0.0008 * frac(h.x * 7.0);
                            Lay(top, ground + order, ground + order * 0.45, Needle, frac(g.x * 11.0 + h.y * 3.0), 0.0);
                        }
                    }
                }
            }
        }

        // Fallen leaves, some curled at the edges, with a midrib, side veins and a short stem.
        void Leaves(float2 bent, float ground, inout Top top) {
            int2 count = DtCells(_Tile.xy, 0.09);
            float2 size = _Tile.xy / count;
            float2 at = bent * count;
            int2 home = (int2)floor(at);
            [loop] for (int y = -1; y <= 1; y++) {
                [loop] for (int x = -1; x <= 1; x++) {
                    int2 c = home + int2(x, y);
                    int2 id = DtWrap(c, count);
                    float3 h = DtHash(id, 200u), g = DtHash(id, 201u), s = DtHash(id, 202u);
                    if (h.x > _Look.y * 0.75) {
                        continue;
                    }
                    float2 p = (at - c - 0.2 - 0.6 * h.yz) * size;
                    float half = 0.018 + 0.017 * g.y;
                    p = DtRotate(p, g.x * 6.2831853);
                    float u = p.x / half;
                    float wide = half * (0.55 + 0.25 * g.z);
                    // Broad near the stem, pointed at the tip, with a finely toothed margin.
                    float w = wide * sqrt(saturate(1.0 - u * u)) * (1.0 - 0.3 * u) * (1.0 + 0.022 * sin(u * 38.0 + s.x * 6.0));
                    float stem = DtSegment(p, float2(-half - 0.008, 0.0), float2(-half, 0.0));
                    float value = frac(g.x * 5.0 + h.x * 3.0);
                    float order = 0.0075 + 0.005 * s.x;
                    if (abs(u) < 1.0 && abs(p.y) < w) {
                        float across = p.y / max(w, 1e-4);
                        float vein = saturate(1.0 - abs(p.y) / 0.0009);
                        float side = frac((p.x - abs(p.y) * 1.1) / 0.0085);
                        vein = max(vein, saturate(1.0 - min(side, 1.0 - side) / 0.09) * 0.7);
                        float tilt = (s.y - 0.5) * 0.14 * p.x + (s.z - 0.5) * 0.14 * p.y;
                        float body = 0.003 + 0.002 * s.x + 0.003 * across * across * (0.3 + s.z) + tilt;
                        float rim = min(w - abs(p.y), (1.0 - abs(u)) * half);
                        Lay(top, order + tilt, ground + max(body, 0.0) * smoothstep(0.0, 0.008, rim) + 0.00025 * vein, Leaf,
                            value, vein);
                    } else if (stem < 0.0009) {
                        Lay(top, order, ground + 0.0012, Leaf, value, 1.0);
                    }
                }
            }
        }

        // Fallen twigs: a crooked stick of three parts with a side branch or two.
        void Twigs(float2 bent, float ground, inout Top top) {
            int2 count = DtCells(_Tile.xy, 0.33);
            float2 size = _Tile.xy / count;
            float2 at = bent * count;
            int2 home = (int2)floor(at);
            [loop] for (int y = -1; y <= 1; y++) {
                [loop] for (int x = -1; x <= 1; x++) {
                    int2 c = home + int2(x, y);
                    int2 id = DtWrap(c, count);
                    float3 h = DtHash(id, 300u);
                    if (h.x > _Look.z * 0.8) {
                        continue;
                    }
                    float2 p = (at - c - h.yz) * size;
                    if (dot(p, p) > 0.04) {
                        continue;
                    }
                    float3 g = DtHash(id, 301u);
                    float radius = 0.0022 + 0.003 * g.y * g.y;
                    float angle = g.x * 6.2831853;
                    float part = 0.04 + 0.035 * g.z;
                    float2 joint = -float2(cos(angle), sin(angle)) * part * 1.5;
                    [loop] for (uint k = 0; k < 3; k++) {
                        float3 b = DtHash(id, 302u + k);
                        angle += (b.x - 0.5) * 0.9;
                        float2 next = joint + float2(cos(angle), sin(angle)) * part;
                        float thick = radius * (1.0 - 0.18 * k);
                        float d = DtSegment(p, joint, next) / thick;
                        if (d < 1.0) {
                            Lay(top, 0.0145 + 2.0 * thick * sqrt(1.0 - d * d), ground + (1.2 * thick + 0.001) * (1.0 - d * d),
                                Twig, b.y, 0.0);
                        }
                        // A side branch from this part's middle.
                        if (b.z < 0.45) {
                            float turn = angle + (b.z < 0.22 ? 0.8 : -0.8);
                            float2 from = (joint + next) * 0.5;
                            float2 to = from + float2(cos(turn), sin(turn)) * part * (0.5 + b.y);
                            float e = DtSegment(p, from, to) / (thick * 0.55);
                            if (e < 1.0) {
                                Lay(top, 0.014 + 1.2 * thick * sqrt(1.0 - e * e), ground + (0.7 * thick + 0.001) * (1.0 - e * e),
                                    Twig, b.y, 0.0);
                            }
                        }
                        joint = next;
                    }
                }
            }
        }

        // Cones: an egg of overlapping scales, each raised towards its tip.
        void Cones(float2 bent, float ground, inout Top top) {
            int2 count = DtCells(_Tile.xy, 0.4);
            float2 size = _Tile.xy / count;
            float2 at = bent * count;
            int2 home = (int2)floor(at);
            [loop] for (int y = -1; y <= 1; y++) {
                [loop] for (int x = -1; x <= 1; x++) {
                    int2 c = home + int2(x, y);
                    int2 id = DtWrap(c, count);
                    float3 h = DtHash(id, 400u);
                    if (h.x > _Look.w * 0.85) {
                        continue;
                    }
                    float2 p = (at - c - 0.2 - 0.6 * h.yz) * size;
                    float3 g = DtHash(id, 401u);
                    float half = 0.022 + 0.014 * g.y;
                    p = DtRotate(p, g.x * 6.2831853);
                    float u = p.x / half;
                    float wide = half * 0.52 * sqrt(saturate(1.0 - u * u)) * (1.0 - 0.18 * u);
                    if (abs(u) >= 1.0 || abs(p.y) >= wide) {
                        continue;
                    }
                    float v = p.y / max(wide, 1e-4);
                    // The scales: a diamond lattice wrapped round the egg.
                    float2 lattice = float2(u * 3.4 + asin(v) * 1.3, u * 3.4 - asin(v) * 1.3);
                    float2 f = frac(lattice) - 0.5;
                    float tip = saturate(1.0 - 2.0 * max(abs(f.x), abs(f.y)));
                    float lip = saturate((f.x + f.y) * 1.6);
                    float dome = (1.0 - v * v) * (1.0 - u * u * 0.7);
                    float body = half * 0.45 * dome + (0.0018 * tip + 0.001 * lip) * smoothstep(0.0, 0.4, dome);
                    Lay(top, 0.02 + body, ground + 0.001 + body, Cone, frac(g.x * 9.0), lip * (0.4 + 0.6 * tip));
                }
            }
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 bent = uv + float2(DtFbm(uv, DtCells(_Tile.xy, 0.05), 11, 3),
                    DtFbm(uv, DtCells(_Tile.xy, 0.05), 15, 3)) * 0.008 / _Tile.xy;
                float ground = 0.008 * DtFbm(uv, DtCells(_Tile.xy, 0.5), 20, 3)
                    + 0.0014 * abs(DtFbm(uv, DtCells(_Tile.xy, 0.03), 24, 3))
                    + 0.0003 * DtNoise(uv, DtCells(_Tile.xy, 0.006), 28);
                Top top;
                top.order = ground;
                top.height = ground;
                top.kind = Soil;
                top.value = 0.0;
                top.detail = 0.0;
                // Moss grows low, in ragged clumps of tufts, with a few needles lying on it.
                float grown = smoothstep(0.0, 0.16, DtFbm(uv, DtCells(_Tile.xy, 0.35), 30, 4)
                    + 0.35 * DtFbm(bent, DtCells(_Tile.xy, 0.05), 32, 3) - 0.34 + 0.5 * _Mosses);
                if (_Mosses > 0.0 && grown > 0.0) {
                    float tuft = abs(DtNoise(bent, DtCells(_Tile.xy, 0.011), 34));
                    float fine = DtNoise(bent, DtCells(_Tile.xy, 0.004), 35);
                    float height = ground + grown * (0.0026 + 0.0026 * tuft + 0.0005 * fine) - 0.0004;
                    Lay(top, height, height, Moss, tuft, fine * 0.5 + 0.5);
                }
                Needles(bent, ground, -0.0004, _Look.x, 100u, top);
                Needles(bent, ground, 0.0012, _Look.x, 120u, top);
                Needles(bent, ground, 0.0042, _Look.x * 0.16, 140u, top);
                Leaves(bent, ground, top);
                Twigs(bent, ground, top);
                Cones(bent, ground, top);
                return float4(top.height, top.kind, top.value, top.detail);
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
                float grit = DtNoise(uv, DtCells(_Tile.xy, 0.006), 45);
                float fine = DtNoise(uv, DtCells(_Tile.xy, 0.0025), 46);
                float3 colour = _Soil.rgb * (1.0 + 0.35 * DtFbm(uv, DtCells(_Tile.xy, 0.08), 50, 4) + 0.25 * grit + 0.2 * fine);
                float smoothness = 0.05;
                if (kind == Needle) {
                    colour = lerp(_Needle.rgb, _OldNeedle.rgb, smoothstep(0.25, 0.75, v.z)) * (0.7 + 0.55 * frac(v.z * 7.0))
                        * (1.0 + 0.15 * fine);
                    smoothness = 0.16;
                } else if (kind == Leaf) {
                    float spots = smoothstep(0.1, 0.45, DtFbm(uv, DtCells(_Tile.xy, 0.014), 55, 3));
                    colour = lerp(_Leaf.rgb, _OldLeaf.rgb, smoothstep(0.3, 0.7, v.z)) * (0.8 + 0.35 * frac(v.z * 13.0));
                    colour = lerp(colour, colour * float3(0.55, 0.45, 0.4), spots * 0.8);
                    colour *= 1.0 + 0.55 * v.w + 0.08 * fine;
                    smoothness = 0.2;
                } else if (kind == Twig) {
                    colour = _Twig.rgb * (0.8 + 0.45 * v.z) * (1.0 + 0.3 * grit + 0.2 * fine);
                    smoothness = 0.1;
                } else if (kind == Cone) {
                    colour = _Cone.rgb * (0.65 + 0.85 * v.w) * (0.9 + 0.25 * v.z) * (1.0 + 0.15 * fine);
                    smoothness = 0.14;
                } else if (kind == Moss) {
                    // Young tips are yellower, hollows darker.
                    float young = saturate(DtFbm(uv, DtCells(_Tile.xy, 0.13), 57, 3) * 1.8 + 0.35);
                    colour = lerp(_Moss.rgb, _Moss.rgb * float3(1.55, 1.3, 0.55), young)
                        * (0.55 + 0.7 * v.w) * (1.0 + 0.25 * DtFbm(uv, DtCells(_Tile.xy, 0.05), 58, 3))
                        * (0.75 + 0.5 * v.z);
                    smoothness = 0.03;
                }
                // Damp hollows.
                float damp = smoothstep(0.02, 0.24, DtFbm(uv, DtCells(_Tile.xy, 0.7), 60, 4));
                colour *= 1.0 - 0.28 * damp;
                smoothness += 0.1 * damp;
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
