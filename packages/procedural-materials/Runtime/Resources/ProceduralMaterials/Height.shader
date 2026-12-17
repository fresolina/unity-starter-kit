// A baked set's height map: the height that a generator's pass 0 drew, in metres, as 0 to 1 over _Range. Smaller than
// the height and blurred, on purpose: URP's parallax takes one step, which doubles edges that are steeper than the shift.
Shader "Hidden/Procedural Materials/Height" {
    SubShader {
        Cull Off ZWrite Off ZTest Always

        Pass {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma editor_sync_compilation
            #pragma vertex DtVertex
            #pragma fragment Fragment
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"

            float4 _Range;      // metres at 0 in x, at 1 in y
            float4 _Shrink;     // the height's texels to one of the map's, across and up

            // _Tile is the height's, as in the generator's passes.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                int2 shrink = (int2)_Shrink.xy;
                float2 centre = floor(position.xy) * shrink + 0.5 * (shrink - 1);
                // A tent two of the map's texels wide on each side.
                float sum = 0.0, weights = 0.0;
                [loop] for (int y = -2 * shrink.y; y <= 3 * shrink.y; y++) {
                    [loop] for (int x = -2 * shrink.x; x <= 3 * shrink.x; x++) {
                        int2 texel = (int2)floor(position.xy) * shrink + int2(x, y);
                        float2 away = abs(texel - centre) / (2.0 * shrink);
                        float weight = saturate(1.0 - away.x) * saturate(1.0 - away.y);
                        sum += weight * DtHeight(texel);
                        weights += weight;
                    }
                }
                float height = saturate((sum / weights - _Range.x) / (_Range.y - _Range.x));
                return float4(height.xxx, 1.0);
            }
            ENDHLSL
        }
    }
}
