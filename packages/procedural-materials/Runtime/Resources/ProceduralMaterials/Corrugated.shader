// Draws the textures of CorrugatedGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
// Zinced sheet pressed into waves that run along V, which is up: water runs down it, towards smaller V. A sheet lies over the
// one to its left and over the one below it, with nails on every other crest. Rust is a rough, dull skin that is no metal.
Shader "Hidden/Procedural Materials/Corrugated" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Zinc("Zinc", Color) = (1, 1, 1, 1)
        [HideInInspector] _Dull("Dull", Color) = (1, 1, 1, 1)
        [HideInInspector] _Rust("Rust", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // rusting, streaks, dents, nails
        float4 _Waves;      // waves in the tile, their depth in metres, waves in a sheet, the share that has rusted
        float4 _Zinc, _Dull, _Rust;

        float2 Warp(float2 uv, float metres, float by, uint salt) {
            return uv + float2(DtFbm(uv, DtCells(_Tile.xy, metres), salt, 3), DtFbm(uv, DtCells(_Tile.xy, metres), salt + 4u, 3))
                * by / _Tile.xy;
        }

        // The sheet at a point.
        struct Sheet {
            float3 hash;
            float left;     // metres from its left edge, which lies over the sheet beside it
            float right;    // metres to the next sheet's
            float above;    // metres above its lower edge, which lies over the sheet below
            float below;    // metres to the lower edge of the sheet above
        };

        Sheet SheetAt(float2 uv) {
            float pitch = _Tile.x / _Waves.x;
            // An edge is a quarter of a wave before a crest.
            float x = (uv.x * _Waves.x + 0.25) / _Waves.z;
            Sheet o;
            o.hash = DtHash(DtWrap(int2((int)floor(x), 0), int2(2, 1)), 5u);
            o.left = frac(x) * _Waves.z * pitch;
            o.right = _Waves.z * pitch - o.left;
            o.above = frac(uv.y - 0.5 - 0.004 * (o.hash.z - 0.5)) * _Tile.y;
            o.below = _Tile.y - o.above;
            return o;
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // The nail at the nearest place for one, and the rust that runs down from the one above.
            struct Nail {
                float head;     // 0 to 1
                float washer;
                float halo;     // rust round it
                float trail;
                float height;   // metres
            };

            Nail NailAt(float2 uv) {
                float pitch = _Tile.x / _Waves.x;
                int rows = max((int)round(_Tile.y / 0.6), 1);
                float2 step_ = float2(2.0 * pitch, _Tile.y / rows);
                // On every other crest, one row just above the sheets' lower edges.
                float2 at = float2(uv.x * _Waves.x * 0.5, uv.y * rows - 0.5 * rows - 0.045 / step_.y);
                int2 count = int2((int)round(_Waves.x * 0.5), rows);
                int column = (int)floor(at.x + 0.5);

                Nail o;
                int2 near_ = int2(column, (int)floor(at.y + 0.5));
                float3 h = DtHash(DtWrap(near_, count), 7u);
                float there = step(h.x, _Look.w) * step(0.001, _Look.w);
                float2 p = (at - near_) * step_ - 0.006 * (h.yz - 0.5);
                float away = length(p);
                o.washer = there * (1.0 - smoothstep(0.0105, 0.0125, away));
                o.head = there * (1.0 - smoothstep(0.0045, 0.0062, away));
                o.halo = there * (1.0 - smoothstep(0.008, 0.032, away));
                o.height = 0.0012 * o.washer + there * 0.0025 * sqrt(saturate(1.0 - away * away / (0.0062 * 0.0062)));

                int2 over = int2(column, (int)ceil(at.y));
                float3 k = DtHash(DtWrap(over, count), 7u), l = DtHash(DtWrap(over, count), 8u);
                float down = (over.y - at.y) * step_.y;
                float side = (at.x - column) * step_.x - 0.006 * (k.y - 0.5)
                    + 0.012 * smoothstep(0.0, 0.08, down) * DtFbm(uv, DtCells(_Tile.xy, float2(0.05, 0.12)), 12u, 2);
                float width = 0.009 + 0.024 * down * l.y;
                float reach = lerp(0.12, 0.52, l.x);
                o.trail = step(k.x, _Look.w) * step(0.001, _Look.w) * (1.0 - smoothstep(0.25 * width, width, abs(side)))
                    * (1.0 - smoothstep(0.1 * reach, reach, down)) * smoothstep(0.0, 0.004, down);
                return o;
            }

            // Shallow round dents, 0 to -1 in their middles.
            float Dented(float2 uv) {
                int2 count = DtCells(_Tile.xy, 0.24);
                float2 cell = _Tile.xy / count;
                float2 at = uv * count;
                int2 home = (int2)floor(at);
                float low = 0.0;
                [loop] for (int y = -1; y <= 1; y++) {
                    [loop] for (int x = -1; x <= 1; x++) {
                        int2 c = home + int2(x, y);
                        float3 h = DtHash(DtWrap(c, count), 10u);
                        float2 p = (at - c - h.xy) * cell;
                        float radius = 0.04 + 0.09 * h.z;
                        float inside = saturate(1.0 - dot(p, p) / (radius * radius));
                        low = min(low, -inside * inside * (0.4 + 0.6 * h.z));
                    }
                }
                return low;
            }

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float pitch = _Tile.x / _Waves.x;
                Sheet sheet = SheetAt(uv);
                Nail nail = NailAt(uv);
                float crest = 0.5 + 0.5 * cos(6.2831853 * uv.x * _Waves.x);
                float height = _Waves.y * (crest - 0.5);

                // A sheet stands a little off the one it lies on.
                height += 0.0013 * (1.0 - smoothstep(0.0, 1.6 * pitch, sheet.left))
                    + 0.0013 * (1.0 - smoothstep(0.0, 0.16, sheet.above));
                height += 0.0035 * _Look.z * Dented(Warp(uv, 0.12, 0.03, 2u))
                    + 0.0008 * DtFbm(uv, DtCells(_Tile.xy, 0.3), 18u, 2) + nail.height;

                // Dirt that water has left down the sheet, more of it in the waves.
                float run = DtFbm(uv, DtCells(_Tile.xy, float2(0.025, 0.6)), 26u, 3);
                float dirt = _Look.y * saturate(0.35 + 1.3 * run) * lerp(1.0, 0.45, crest);

                // Rust breaks out in ragged patches, first at the laps and at the sheets' lower edges.
                float rust = 0.0;
                if (_Look.x > 0.0) {
                    float patches = DtFbm(Warp(uv, 0.08, 0.03, 40u), DtCells(_Tile.xy, float2(0.17, 0.34)), 42u, 4)
                        + 0.35 * DtFbm(uv, DtCells(_Tile.xy, 0.03), 46u, 3);
                    float edges = 0.42 * (1.0 - smoothstep(0.0, 0.22, sheet.above)) + 0.3 * (1.0 - smoothstep(0.0, 0.1, sheet.below))
                        + 0.16 * (1.0 - smoothstep(0.0, 0.07, min(sheet.left, sheet.right)));
                    // And runs down from the lap above.
                    edges += 0.3 * _Look.y * saturate(0.4 + 1.6 * run) * (1.0 - smoothstep(0.05, 0.7, sheet.below));
                    float level = lerp(0.62, -0.38, _Look.x);
                    rust = smoothstep(level - 0.1, level + 0.18, patches + edges);
                }
                rust = max(rust, saturate(1.4 * _Look.y) * nail.trail * saturate(0.75 + 0.9 * DtFbm(uv, DtCells(_Tile.xy, float2(0.008, 0.03)), 30u, 2)));
                rust = max(rust, nail.halo * 0.7 * saturate(_Look.x + _Look.y));
                height += rust * (0.0001 + 0.00025 * DtFbm(uv, DtCells(_Tile.xy, 0.012), 63u, 2));
                return float4(height, rust, dirt, 0.5 * nail.washer + 0.5 * nail.head);
            }
            ENDHLSL
        }

        Pass {
            Name "Surface"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            DtSurfaceExtra Fragment(float4 position : SV_Position) {
                int2 texel = (int2)position.xy;
                float2 uv = DtUv(position);
                float4 v = _Height.Load(int3(texel, 0));
                Sheet sheet = SheetAt(uv);

                // Zinc that weather has dulled in clouds, with the faint crystals that it set in.
                float worn = smoothstep(-0.35, 0.3, DtFbm(Warp(uv, 0.1, 0.04, 80u), DtCells(_Tile.xy, float2(0.2, 0.4)), 86u, 4)
                    + 0.3 * (sheet.hash.x - 0.5) + 0.06);
                float crystal = DtVoronoi(uv, DtCells(_Tile.xy, 0.014), _Tile.xy, 0.9, 90u).hash.x - 0.5;
                float3 colour = lerp(_Zinc.rgb, _Dull.rgb, worn) * (1.0 + 0.16 * (sheet.hash.x - 0.5)
                    + 0.1 * crystal * (1.0 - 0.6 * worn) + 0.06 * DtFbm(uv, DtCells(_Tile.xy, 0.02), 94u, 3));
                float metal = lerp(0.8, 0.55, worn);
                float smoothness = lerp(0.52, 0.38, worn) + 0.06 * (sheet.hash.y - 0.5) + 0.05 * crystal * (1.0 - worn);

                colour *= lerp(1.0, float3(0.72, 0.68, 0.62), 0.6 * v.z);
                metal *= 1.0 - 0.3 * v.z;
                smoothness -= 0.08 * v.z;

                // Lead washers and iron heads.
                float washer = saturate(2.0 * v.w), head = saturate(2.0 * v.w - 1.0);
                colour = lerp(colour, _Dull.rgb * lerp(0.75, 0.6, head), washer);
                smoothness = lerp(smoothness, 0.34, washer);

                // Rust is grainy: old rust dark brown, new rust orange.
                float speck = DtNoise(uv, DtCells(_Tile.xy, 0.005), 96u);
                float3 rust = _Rust.rgb * (1.0 + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.014), 92u, 3) + 0.12 * speck);
                rust *= lerp(float3(0.66, 0.6, 0.58), float3(1.22, 1.15, 0.95), smoothstep(-0.3, 0.3,
                    DtFbm(Warp(uv, 0.07, 0.025, 98u), DtCells(_Tile.xy, float2(0.09, 0.16)), 102u, 3)));
                float rusty = v.y * (1.0 - 0.35 * washer);
                colour = lerp(colour, rust, rusty);
                metal *= 1.0 - rusty;
                smoothness = lerp(smoothness, 0.17, rusty);

                // The shadow under the edge of the sheet that lies over this one.
                float lip = max(1.0 - smoothstep(0.0008, 0.0045, sheet.right), 1.0 - smoothstep(0.0008, 0.005, sheet.below));
                colour *= 1.0 - 0.55 * lip;
                smoothness = lerp(smoothness, 0.17, 0.6 * lip);
                return DtWriteExtra(texel, v.x, colour, smoothness, metal);
            }
            ENDHLSL
        }
    }
}
