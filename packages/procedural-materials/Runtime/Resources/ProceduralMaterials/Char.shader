// Draws the textures of CharGenerator. See ProceduralMaterialsDerive.hlsl for what the passes write. Burning wood shrinks
// and splits into blocks, longer along the grain, with deep cracks between them that stay hot after the faces have
// cooled. The third target is what glows.
Shader "Hidden/Procedural Materials/Char" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Colour("Colour", Color) = (1, 1, 1, 1)
        [HideInInspector] _Sheen("Sheen", Color) = (1, 1, 1, 1)
        [HideInInspector] _Ash("Ash", Color) = (1, 1, 1, 1)
        [HideInInspector] _Ember("Ember", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShapes.hlsl"

        float4 _Look;       // cracks, ash, embers
        float4 _Colour, _Sheen, _Ash, _Ember;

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

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 w = Warp(Warp(uv, 0.07, 0.008, 3u), 0.012, 0.0022, 7u);
                DtCell block = DtVoronoi(w, DtCells(_Tile.xy, float2(0.03, 0.064)), _Tile.xy, 0.75, 10u);
                DtCell split = DtVoronoi(w, DtCells(_Tile.xy, float2(0.011, 0.028)), _Tile.xy, 0.85, 14u);
                // Cracks widen and close along their way.
                float wide = _Look.x * (0.0006 + 0.0028 * saturate(0.45 + 2.2 * DtFbm(uv, DtCells(_Tile.xy, 0.045), 16u, 3)));
                float crack = (1.0 - smoothstep(0.5 * wide, 1.5 * wide + 0.0006, block.edge)) * step(0.001, _Look.x);
                float fine = (1.0 - smoothstep(0.0001, 0.0011, split.edge)) * step(0.82, split.hash.x) * _Look.x;
                // Faces swell between the cracks, and keep the wood's grain.
                float face = sqrt(saturate(block.edge / 0.008));
                float height = _Look.x * (0.0038 * face - 0.0045 * crack - 0.0011 * fine)
                    + 0.0007 * DtFbm(uv, DtCells(_Tile.xy, float2(0.005, 0.06)), 20u, 3)
                    + 0.0012 * DtFbm(uv, DtCells(_Tile.xy, 0.09), 24u, 3)
                    + 0.0009 * (block.hash.z - 0.5);
                // It glows in patches, where the fire was hottest.
                float hot = smoothstep(0.0, 0.3,
                    DtFbm(Warp(uv, 0.1, 0.035, 30u), DtCells(_Tile.xy, 0.19), 34u, 3) + 0.75 * (_Look.z - 0.48))
                    * step(0.001, _Look.z);
                return float4(height, max(crack, 0.55 * fine), block.hash.x, hot);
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
                float grain = DtFbm(uv, DtCells(_Tile.xy, float2(0.004, 0.035)), 44u, 3);
                float3 colour = _Colour.rgb * (0.85 + 0.9 * DtFbm(uv, DtCells(_Tile.xy, 0.025), 40u, 3) + 0.5 * grain);
                // Some faces have the shine of graphite.
                float sheen = smoothstep(0.3, 0.7, 0.4 * v.z + 0.9 * DtFbm(uv, DtCells(_Tile.xy, 0.06), 42u, 3));
                colour = lerp(colour, _Sheen.rgb * (0.9 + 0.8 * grain), 0.45 * sheen * (1.0 - v.y));
                float smoothness = 0.16 + 0.3 * sheen;

                // Ash lies in pale flakes on the faces.
                float ash = smoothstep(-0.05, 0.45, DtFbm(Warp(uv, 0.03, 0.01, 46u), DtCells(_Tile.xy, 0.07), 50u, 4)
                    + 0.3 * DtFbm(uv, DtCells(_Tile.xy, 0.012), 54u, 3) + 0.6 * (_Look.y - 0.6))
                    * (1.0 - v.y) * step(0.001, _Look.y);
                colour = lerp(colour, _Ash.rgb * (0.9 + 0.3 * DtNoise(uv, DtCells(_Tile.xy, 0.004), 58u)), 0.8 * ash);
                smoothness = lerp(smoothness, 0.04, ash);
                colour *= 1.0 - 0.6 * v.y;

                // Embers: white gold at the hottest, through orange to a dull red where they cool.
                float flicker = saturate(0.7 + 1.6 * DtFbm(uv, DtCells(_Tile.xy, 0.016), 60u, 3));
                float heat = saturate(smoothstep(0.1, 0.9, v.y) * v.w * flicker * 1.25);
                float3 glow = lerp(float3(0.22, 0.006, 0.0), _Ember.rgb, smoothstep(0.2, 0.8, heat));
                glow = lerp(glow, float3(1.0, 0.62, 0.16), smoothstep(0.8, 1.0, heat)) * smoothstep(0.02, 0.5, heat);
                // The sides of the blocks beside a hot crack smoulder.
                glow += float3(0.05, 0.004, 0.0) * v.w * flicker * smoothstep(0.02, 0.3, v.y) * (1.0 - ash);
                colour *= 1.0 - 0.7 * saturate(heat * 1.5);
                return DtWriteExtra(texel, v.x, colour, smoothness, saturate(glow));
            }
            ENDHLSL
        }
    }
}
