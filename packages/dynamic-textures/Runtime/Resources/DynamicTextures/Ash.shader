// Draws the textures of AshGenerator. See DynamicTexturesDerive.hlsl for what the passes write. Ash is a soft, dull
// powder that drifts into mounds and clumps; pieces of charcoal stand in it, cracked into blocks, and embers glow in the
// gaps under them and through their cracks. The third target is what glows.
Shader "Hidden/Dynamic Textures/Ash" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Ash("Ash", Color) = (1, 1, 1, 1)
        [HideInInspector] _Deep("Deep", Color) = (1, 1, 1, 1)
        [HideInInspector] _Charcoal("Charcoal", Color) = (1, 1, 1, 1)
        [HideInInspector] _Ember("Ember", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesDerive.hlsl"
        #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesShapes.hlsl"

        float4 _Look;       // pieces, mounds, embers
        float4 _Ash, _Deep, _Charcoal, _Ember;

        float2 Warp(float2 uv, float metres, float by, uint salt) {
            return uv + float2(DtFbm(uv, DtCells(_Tile.xy, metres), salt, 3), DtFbm(uv, DtCells(_Tile.xy, metres), salt + 4u, 3))
                * by / _Tile.xy;
        }

        // Above 0 where a piece of charcoal lies: ragged lumps of a hand's size, more of them with more Pieces.
        float Lumps(float2 uv) {
            return DtFbm(Warp(uv, 0.05, 0.02, 24u), DtCells(_Tile.xy, 0.1), 28u, 4) - (0.72 - 0.9 * _Look.x);
        }

        // Charcoal cracks into blocks of a few centimetres, and a piece is the blocks that lie in a lump. A point's block
        // has a point, and the block across the nearest border has one too: those say whether each belongs to a piece.
        struct Block {
            float inside;   // 1 if the point's block is part of a piece
            float beyond;   // 1 if the block across the nearest border is
            float edge;     // metres to that border
        };

        Block Blocks(float2 uv) {
            DtCell block = DtVoronoi(uv, DtCells(_Tile.xy, 0.03), _Tile.xy, 0.9, 40u);
            // The metres from the point to the other block's point: across the border and as far again.
            float2 across = -block.local + 2.0 * (block.edge + dot(block.local, block.towards)) * block.towards;
            Block o;
            o.inside = step(0.0, Lumps(uv - block.local / _Tile.xy)) * step(0.001, _Look.x);
            o.beyond = step(0.0, Lumps(uv + across / _Tile.xy)) * step(0.001, _Look.x);
            o.edge = block.edge;
            return o;
        }

        // 1 in the cracks between blocks of one piece. Some stop short.
        float Cracks(Block b, float2 uv) {
            float wide = b.edge + 0.0014 * (0.4 - DtNoise(uv, DtCells(_Tile.xy, 0.05), 42u));
            return b.inside * b.beyond * (1.0 - smoothstep(0.0004, 0.0016, wide));
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 w = Warp(uv, 0.09, 0.012, 3u);

                // Ash drifts into mounds and soft clumps.
                float height = _Look.y * (0.008 * DtFbm(w, DtCells(_Tile.xy, 0.16), 8u, 3)
                    + 0.003 * DtFbm(uv, DtCells(_Tile.xy, 0.045), 12u, 4))
                    + 0.0004 * DtFbm(uv, DtCells(_Tile.xy, 0.007), 16u, 2);

                // A piece stands above the ash with a bevelled edge, and the ash dips round it.
                Block b = Blocks(uv);
                float top = b.inside * lerp(smoothstep(0.0, 0.0035, b.edge), 1.0, b.beyond);
                float rim = (1.0 - b.inside) * b.beyond * (1.0 - smoothstep(0.0, 0.008, b.edge));
                height += top * (0.004 + 0.002 * DtFbm(uv, DtCells(_Tile.xy, 0.06), 46u, 2) - 0.0011 * Cracks(b, uv))
                    - 0.0016 * rim;

                // It glows in patches, where the fire was hottest.
                float hot = smoothstep(0.0, 0.3,
                    DtFbm(Warp(uv, 0.1, 0.03, 32u), DtCells(_Tile.xy, 0.21), 36u, 3) + 0.8 * (_Look.z - 0.5))
                    * step(0.001, _Look.z);
                return float4(height, top, rim, hot);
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

                // Ash is paler on the heights and greyer in the hollows, with flecks of charcoal in it.
                float low = smoothstep(-0.006, 0.008, v.x);
                float3 colour = lerp(_Deep.rgb, _Ash.rgb, low);
                colour *= 0.78 + 0.5 * DtFbm(uv, DtCells(_Tile.xy, 0.05), 40u, 4) + 0.13 * DtNoise(uv, DtCells(_Tile.xy, 0.004), 44u);
                colour *= 1.0 - 0.5 * smoothstep(0.78, 0.92, DtNoise(uv, DtCells(_Tile.xy, 0.007), 60u));
                float smoothness = 0.04;

                // Charcoal is black with a little shine, grey in its cracks, and dusted with ash.
                float crack = Cracks(Blocks(uv), uv);
                float3 coal = _Charcoal.rgb * (0.75 + 0.5 * DtFbm(uv, DtCells(_Tile.xy, 0.02), 48u, 3));
                float dust = smoothstep(0.1, 0.7, DtFbm(uv, DtCells(_Tile.xy, 0.03), 52u, 3) + 0.15);
                coal = lerp(coal, _Ash.rgb * 0.75, 0.3 * dust);
                coal = lerp(coal, _Deep.rgb * 0.9, 0.55 * crack);
                colour = lerp(colour, coal, smoothstep(0.0, 0.6, v.y));
                smoothness = lerp(smoothness, 0.3 * (1.0 - dust) * (1.0 - crack), smoothstep(0.0, 0.6, v.y));

                // Embers glow in the gaps under the pieces and through their cracks, hottest where the fire was.
                float flicker = saturate(0.65 + 1.6 * DtFbm(uv, DtCells(_Tile.xy, 0.018), 56u, 3));
                float heat = saturate((v.z + 0.8 * crack) * v.w * flicker * 1.3);
                float3 glow = lerp(float3(0.2, 0.005, 0.0), _Ember.rgb, smoothstep(0.2, 0.8, heat));
                glow = lerp(glow, float3(1.0, 0.6, 0.15), smoothstep(0.8, 1.0, heat)) * smoothstep(0.02, 0.5, heat);
                // Ash over a bed of embers glows dull red.
                glow += float3(0.045, 0.004, 0.0) * v.w * flicker * (1.0 - v.y) * smoothstep(0.1, 0.9, 1.0 - low);
                colour *= 1.0 - 0.6 * saturate(heat * 1.5);
                return DtWriteExtra(texel, v.x, colour, smoothness, saturate(glow));
            }
            ENDHLSL
        }
    }
}
