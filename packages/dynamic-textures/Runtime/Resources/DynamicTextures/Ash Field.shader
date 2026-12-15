// The field of AshGenerator's per pixel shader (SurfaceGenerator.FieldShaderResource): what changes slowly, drawn once for
// the tile. r: which side of 0 the lumps of charcoal are (0.5 is 0); g: the height of the mounds, 0.5 and 50 a metre;
// b: where the fire was hottest; a: the flecks in the ash, 0.5 is 0. DynamicTexturesAsh.hlsl has what each is.
Shader "Hidden/Dynamic Textures/Ash Field" {
    Properties {
        [HideInInspector] _Ash("Ash", Color) = (1, 1, 1, 1)
        [HideInInspector] _Deep("Deep", Color) = (1, 1, 1, 1)
        [HideInInspector] _Charcoal("Charcoal", Color) = (1, 1, 1, 1)
        [HideInInspector] _Ember("Ember", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        Pass {
            Name "Field"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma editor_sync_compilation
            #pragma vertex DtVertex
            #pragma fragment Fragment
            #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesDerive.hlsl"

            float4 _Look;
            float4 _Ash, _Deep, _Charcoal, _Ember;

            #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesAsh.hlsl"

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                return float4(saturate(0.5 + AshLumps(uv)), saturate(0.5 + 50.0 * AshMounds(uv)), AshHot(uv),
                    saturate(0.5 + AshFlecks(uv)));
            }
            ENDHLSL
        }
    }
}
