// Draws the textures of EarthGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
Shader "Hidden/Procedural Materials/Earth" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Soil("Soil", Color) = (1, 1, 1, 1)
        [HideInInspector] _Dust("Dust", Color) = (1, 1, 1, 1)
        [HideInInspector] _Pebble("Pebble", Color) = (1, 1, 1, 1)
        [HideInInspector] _Straw("Straw", Color) = (1, 1, 1, 1)
        [HideInInspector] _Root("Root", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // pebbles, straws, damp, spade
        float4 _More;       // gravel, puddles, roots, stones
        float4 _Soil, _Dust, _Pebble, _Straw, _Root;

        // What lies on the soil, as pass 0 keeps it.
        static const float Pebble = 1.0, Root = 2.0, Gravel = 3.0, Buried = 4.0;
        // How much a spade's cut face adds to that: under a half, so that rounding still gives what lies there.
        static const float CutShare = 0.4;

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
                        mask = Pebble;
                        shade = frac(k.x * 17.0 + h.x * 5.0);
                    }
                }
            }
        }

        // Gravel: loose stones heaped against one another, at most one in each cell of a size in metres, each a lump of
        // uneven outline.
        void Stones(float2 bent, float cell, float lift, uint salt, inout float height, inout float mask, inout float shade) {
            int2 count = DtCells(_Tile.xy, cell);
            float2 size = _Tile.xy / count;
            float2 at = bent * count;
            int2 home = (int2)floor(at);
            [loop] for (int y = -1; y <= 1; y++) {
                [loop] for (int x = -1; x <= 1; x++) {
                    int2 c = home + int2(x, y);
                    int2 id = DtWrap(c, count);
                    float3 h = DtHash(id, salt), k = DtHash(id, salt + 1u);
                    if (h.x >= _More.x) {
                        continue;
                    }
                    float2 p = DtRotate((at - c - 0.2 - 0.6 * h.yz) * size, k.x * 6.2831853);
                    float radius = cell * (0.36 + 0.3 * k.y);
                    float2 q = p / (radius * float2(1.0, 0.58 + 0.42 * k.z));
                    // Flats on its sides, as a broken stone has.
                    float d = max(length(q), max(abs(q.x + 0.45 * q.y), abs(q.y - 0.4 * q.x)) * 1.02);
                    if (d < 1.0) {
                        float rise = lift * (0.4 + 1.2 * k.z) + radius * 0.31 * sqrt(1.0 - d * d);
                        if (rise > height) {
                            height = rise;
                            mask = Gravel;
                            shade = frac(k.x * 31.0 + h.y * 7.0);
                        }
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

        // A part of a root from a to b: round, and half sunk in the soil.
        void RootPart(float2 p, float2 a, float2 b, float thick, float value, inout float height, inout float mask,
            inout float shade) {
            float d = DtSegment(p, a, b) / thick;
            if (d < 1.0) {
                float rise = 0.004 + 0.9 * thick * sqrt(1.0 - d * d);
                if (rise > height) {
                    height = rise;
                    mask = Root;
                    shade = value;
                }
            }
        }

        // Roots that reach down through the earth, forking into thinner ones. At most two start in each half metre.
        void RootsThrough(float2 bent, inout float height, inout float mask, inout float shade) {
            int2 count = DtCells(_Tile.xy, 0.5);
            float2 size = _Tile.xy / count;
            float2 at = bent * count;
            int2 home = (int2)floor(at);
            [loop] for (int y = -1; y <= 1; y++) {
                [loop] for (int x = -1; x <= 1; x++) {
                    int2 c = home + int2(x, y);
                    int2 id = DtWrap(c, count);
                    [loop] for (uint k = 0; k < 2; k++) {
                        float3 h = DtHash(id, 500u + k * 20u);
                        if (h.x > _More.z * 0.9) {
                            continue;
                        }
                        float2 p = (at - c - h.yz) * size;
                        if (dot(p, p) > 0.23) {
                            continue;
                        }
                        float3 g = DtHash(id, 501u + k * 20u);
                        float angle = -1.5707963 + (g.x - 0.5) * 2.0;
                        float radius = 0.006 + 0.017 * g.y * g.y * g.y;
                        float2 joint = 0.0;
                        [loop] for (uint part = 0; part < 6; part++) {
                            float3 b = DtHash(id, 502u + k * 20u + part);
                            angle = lerp(angle + (b.x - 0.5) * 1.1, -1.5707963, 0.18);
                            float2 next = joint + float2(cos(angle), sin(angle)) * 0.06;
                            float thick = radius * (1.0 - part / 7.0);
                            RootPart(p, joint, next, thick, g.z, height, mask, shade);
                            if (b.y < 0.55) {
                                float turn = angle + (b.z < 0.5 ? 1.0 : -1.0);
                                float2 mid = next + float2(cos(turn), sin(turn)) * 0.035;
                                float fall = lerp(turn, -1.5707963, 0.45);
                                RootPart(p, next, mid, thick * 0.4, g.z, height, mask, shade);
                                RootPart(p, mid, mid + float2(cos(fall), sin(fall)) * 0.04, thick * 0.28, g.z, height, mask,
                                    shade);
                            }
                            joint = next;
                        }
                    }
                }
            }
        }

        // The strokes of a spade down a dug face, one to a cell and reaching over the next ones, each leaning a little its own
        // way: shallow scoops, deepest near their lower ends, of which the deepest at a place is the one that shows. How deep it is
        // cut in metres; 1 on a smooth cut face; and 1 on the crumbs pushed up at a stroke's lower end.
        float SpadeStrokes(float2 uv, out float face, out float lip) {
            int2 count = DtCells(_Tile.xy, float2(0.14, 0.22));
            float2 size = _Tile.xy / count;
            float2 at = uv * count;
            int2 home = (int2)floor(at);
            float cut = 0.0;
            face = 0.0;
            lip = 0.0;
            [loop] for (int y = -1; y <= 1; y++) {
                [loop] for (int x = -1; x <= 1; x++) {
                    int2 c = home + int2(x, y);
                    int2 id = DtWrap(c, count);
                    float3 h = DtHash(id, 700u), k = DtHash(id, 701u);
                    float2 p = DtRotate((at - c - 0.5 - 0.4 * (h.xy - 0.5)) * size, 0.06 + 0.26 * (h.z - 0.5));
                    // Half as wide and as tall as the cut: 12 to 18 cm by 20 to 30.
                    float2 q = p / float2(0.06 + 0.03 * k.x, 0.1 + 0.05 * k.y);
                    // 0 at the stroke's upper end, 1 at its lower one.
                    float t = 0.5 - 0.5 * q.y;
                    float across = saturate(1.0 - q.x * q.x * (0.4 + 0.6 * q.x * q.x));
                    float deep = (0.011 + 0.008 * k.z) * across * saturate(t) * smoothstep(1.0, 0.84, t);
                    if (deep > cut) {
                        cut = deep;
                        face = saturate(deep / 0.003) * smoothstep(0.96, 0.82, t);
                    }
                    lip = max(lip, smoothstep(0.88, 0.99, t) * smoothstep(1.12, 1.01, t) * smoothstep(0.0, 0.5, across));
                }
            }
            return cut;
        }

        // Larger stones partly buried in the earth, at most one in each cell of 17 cm, each a broken lump.
        void BuriedStones(float2 bent, inout float height, inout float mask, inout float shade) {
            int2 count = DtCells(_Tile.xy, 0.17);
            float2 size = _Tile.xy / count;
            float2 at = bent * count;
            int2 home = (int2)floor(at);
            [loop] for (int y = -1; y <= 1; y++) {
                [loop] for (int x = -1; x <= 1; x++) {
                    int2 c = home + int2(x, y);
                    int2 id = DtWrap(c, count);
                    float3 h = DtHash(id, 720u), k = DtHash(id, 721u);
                    if (h.x >= _More.w * 0.5) {
                        continue;
                    }
                    float2 p = DtRotate((at - c - 0.25 - 0.5 * h.yz) * size, k.x * 6.2831853);
                    float radius = 0.015 + 0.045 * k.y;
                    float2 q = p / (radius * float2(1.0, 0.6 + 0.35 * k.z));
                    // Flats on its sides, as the gravel's stones have.
                    float d = max(length(q), max(abs(q.x + 0.45 * q.y), abs(q.y - 0.4 * q.x)) * 1.02);
                    if (d < 1.0) {
                        float d2 = d * d;
                        float rise = 0.002 + radius * 0.3 * (1.0 - d2 * d2);
                        if (rise > height) {
                            height = rise;
                            mask = Buried;
                            shade = frac(k.x * 23.0 + h.y * 7.0);
                        }
                    }
                }
            }
        }

        // Water stands at this height, in basins that sink the ground where they lie.
        static const float WaterLevel = -0.007;

        float Basin(float2 uv) {
            if (_More.y <= 0.0) {
                return 0.0;
            }
            float low = DtFbm(uv, DtCells(_Tile.xy, 0.8), 600, 4) + 0.1 * DtFbm(uv, DtCells(_Tile.xy, 0.08), 604, 3);
            return smoothstep(-0.1, 0.25, -low - 0.36 + 0.55 * _More.y);
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Height; then what lies on top's shade, what it is with CutShare more on a spade's cut, and 1 on a straw.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 bent = uv + float2(DtFbm(uv, DtCells(_Tile.xy, 0.02), 11, 3),
                    DtFbm(uv, DtCells(_Tile.xy, 0.02), 15, 3)) * 0.006 / _Tile.xy;
                // Trodden unevenness, clods and grit.
                float soil = 0.012 * DtFbm(uv, DtCells(_Tile.xy, 0.4), 20, 3)
                    + 0.004 * DtFbm(uv, DtCells(_Tile.xy, 0.07), 24, 3)
                    + 0.0025 * abs(DtFbm(uv, DtCells(_Tile.xy, 0.025), 28, 3));
                float grit = 0.0009 * DtNoise(uv, DtCells(_Tile.xy, 0.005), 32)
                    + 0.0005 * DtNoise(uv, DtCells(_Tile.xy, 0.0022), 33);
                // A dug face is rougher: clods and the marks of the spade.
                if (_More.z > 0.0) {
                    soil += _More.z * 0.016 * abs(DtFbm(bent, DtCells(_Tile.xy, 0.16), 36, 4));
                }
                float face = 0.0;
                [branch] if (_Look.w > 0.0) {
                    // The cuts are straighter than what is torn: bent by less.
                    float lip;
                    float cut = SpadeStrokes(lerp(uv, bent, 0.3), face, lip);
                    face *= _Look.w;
                    float crumbs = 0.003 + 0.02 * abs(DtFbm(bent, DtCells(_Tile.xy, 0.02), 704, 3));
                    soil = soil * (1.0 - 0.75 * face) - _Look.w * cut + (_Look.w - face) * lip * crumbs;
                    grit *= 1.0 - 0.6 * face;
                }
                float rise = 0.0, mask = 0.0, shade = 0.0;
                Pebbles(uv, bent, 0.09, _Look.x * 0.6, 100, rise, mask, shade);
                Pebbles(uv, bent, 0.035, _Look.x, 110, rise, mask, shade);
                Pebbles(uv, bent, 0.012, _Look.x * 0.8, 120, rise, mask, shade);
                if (_More.x > 0.0) {
                    Stones(bent, 0.036, 0.003, 400u, rise, mask, shade);
                    Stones(bent, 0.024, 0.0015, 410u, rise, mask, shade);
                    Stones(bent, 0.013, 0.0, 420u, rise, mask, shade);
                }
                [branch] if (_More.w > 0.0) {
                    BuriedStones(bent, rise, mask, shade);
                }
                if (_More.z > 0.0) {
                    RootsThrough(bent, rise, mask, shade);
                }
                float straw, strawShade;
                straw = Straws(bent, strawShade);
                // The stones of gravel are smoother than the soil.
                float height = soil + (mask == Gravel ? 0.3 : 1.0) * grit + rise + 0.0015 * straw - 0.018 * Basin(uv);
                // Water lies level over what is below it. A negative last value says how much water covers a texel.
                float water = _More.y > 0.0 ? saturate((WaterLevel - height) / 0.0012) : 0.0;
                height = water > 0.0 ? max(height, WaterLevel) : height;
                mask += CutShare * face;
                return float4(height, straw > 0.5 ? strawShade : shade, mask, water > 0.0 ? -water : straw);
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
                float kind = round(v.z);
                float3 pebble = _Pebble.rgb * (0.55 + 0.75 * v.y)
                    * (1.0 + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.01), 55, 3) + 0.15 * fine);
                float stone = kind == Pebble ? 1.0 : 0.0;
                // Dust lies on the pebbles too.
                colour = lerp(colour, lerp(pebble, colour, 0.25 + 0.3 * trodden), stone);
                if (kind == Gravel) {
                    // Washed stones of several kinds: some brown, a few pale.
                    float other = frac(v.y * 13.0);
                    pebble *= other < 0.25 ? float3(1.05, 0.86, 0.68) : other > 0.9 ? 1.45 : 1.0;
                    colour = lerp(pebble, colour, 0.08 + 0.15 * trodden);
                    stone = 1.0;
                } else if (kind == Root) {
                    colour = _Root.rgb * (0.75 + 0.55 * v.y) * (1.0 + 0.45 * DtFbm(uv, DtCells(_Tile.xy, float2(0.006, 0.03)), 70, 3)
                        + 0.2 * grit);
                } else if (kind == Buried) {
                    // Grey rock, as light as the pebbles, with earth stuck to it.
                    float3 rock = dot(_Pebble.rgb, float3(0.2126, 0.7152, 0.0722)) * float3(0.98, 1.0, 1.03) * (0.6 + 0.6 * v.y)
                        * (1.0 + 0.35 * DtFbm(uv, DtCells(_Tile.xy, 0.02), 730, 4) + 0.15 * fine);
                    colour = lerp(rock, colour, 0.12 + 0.3 * trodden);
                    stone = 1.0;
                }
                // Earth that a spade has cut is smooth and moist.
                float face = 0.0;
                [branch] if (_Look.w > 0.0) {
                    face = saturate((v.z - kind) / CutShare) * (kind == 0.0 ? 1.0 : 0.0);
                    colour *= 1.0 - 0.12 * face;
                }
                colour = lerp(colour, _Straw.rgb * (0.6 + 0.7 * v.y), saturate(v.w));
                float damp = _Look.z * smoothstep(-0.05, 0.22, DtFbm(uv, DtCells(_Tile.xy, 0.8), 60, 4) + 0.2 * _Look.z - 0.1);
                colour *= lerp(1.0, float3(0.5, 0.48, 0.42), damp);
                float smoothness = lerp(0.05, 0.16, stone) + 0.35 * damp + 0.13 * face;
                float water = saturate(-v.w);
                // The shore is wet mud.
                float shore = _More.y > 0.0 ? smoothstep(WaterLevel + 0.005, WaterLevel, v.x) : 0.0;
                colour *= lerp(1.0, 0.7, shore);
                smoothness = lerp(smoothness, 0.55, shore);
                colour *= lerp(1.0, float3(0.55, 0.52, 0.46), water);
                smoothness = lerp(smoothness, 0.93, water);
                return DtWrite(texel, v.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
