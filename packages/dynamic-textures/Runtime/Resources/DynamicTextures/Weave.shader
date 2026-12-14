// Draws the textures of WeaveGenerator. See DynamicTexturesDerive.hlsl for what the two passes write.
Shader "Hidden/Dynamic Textures/Weave" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Colour("Colour", Color) = (1, 1, 1, 1)
        [HideInInspector] _Stripe("Stripe", Color) = (1, 1, 1, 1)
        [HideInInspector] _Line("Line", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesDerive.hlsl"

        float4 _Weave;      // threads over the tile (even), stripe share, line share, coarseness
        float4 _Colour, _Stripe, _Line;

        // The colour of the thread at a place across the tile, 0 to 1: the broad stripe at the start of each of the two
        // repeats, the thin line in the middle of what is between.
        float3 ThreadColour(float at) {
            float t = frac(at * 2.0);
            float3 colour = t < _Weave.y ? _Stripe.rgb : _Colour.rgb;
            return abs(t - (1.0 + _Weave.y) * 0.5) < _Weave.z * 0.5 ? _Line.rgb : colour;
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Height; then 1 where the warp (the upright thread) is on top, and the two threads' numbers across the tile.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                // Threads wander a little.
                float2 bent = uv + _Weave.w * 0.3 / _Weave.x * float2(DtNoise(uv, DtCells(_Tile.xy, 0.02), 11),
                    DtNoise(uv, DtCells(_Tile.xy, 0.02), 13));
                float2 x = frac(bent) * _Weave.x;
                int2 thread = min((int2)x, (int)_Weave.x - 1);
                float2 local = x - thread;
                bool warp = ((thread.x + thread.y) & 1) == 0;
                // Round across the thread on top, and dipping at its ends.
                float2 round_ = sqrt(saturate(1.0 - (local * 2.0 - 1.0) * (local * 2.0 - 1.0)));
                float2 dip = sin(local * 3.14159265);
                float up = warp ? round_.x * (0.5 + 0.5 * dip.y) : round_.y * (0.5 + 0.5 * dip.x);
                float height = up * 0.0012 + _Weave.w * (0.0004 * DtFbm(uv, DtCells(_Tile.xy, 0.003), 17, 2)
                    + 0.002 * DtFbm(uv, DtCells(_Tile.xy, 0.07), 19, 3));
                return float4(height, warp ? 1.0 : 0.0, (thread.x + 0.5) / _Weave.x, (thread.y + 0.5) / _Weave.x);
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
                bool warp = s.y > 0.5;
                float at = warp ? s.z : s.w;
                float3 colour = ThreadColour(at);
                // No two threads took the dye alike.
                colour *= 1.0 + (0.1 + 0.2 * _Weave.w) * (DtHash1(int2((int)(at * _Weave.x), warp ? 0 : 1), 23) - 0.5);
                colour *= 1.0 + _Weave.w * (0.18 * DtFbm(uv, DtCells(_Tile.xy, 0.05), 200, 3)
                    + 0.25 * DtNoise(uv, DtCells(_Tile.xy, 0.0025), 201));
                return DtWrite(texel, s.x, colour, 0.04);
            }
            ENDHLSL
        }
    }
}
