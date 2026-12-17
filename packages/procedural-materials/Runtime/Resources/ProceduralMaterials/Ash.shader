// Draws the textures of AshGenerator. See ProceduralMaterialsDerive.hlsl for what the passes write, and ProceduralMaterialsAsh.hlsl
// for the look, which "Ash Lit" works out in every pixel instead. Ash is a soft, dull powder that drifts into mounds and
// clumps; pieces of charcoal stand in it, cracked into blocks, and embers glow in the gaps under them and through their
// cracks. The third target is what glows.
Shader "Hidden/Procedural Materials/Ash" {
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
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"

        float4 _Look;       // pieces, mounds, embers
        float4 _Ash, _Deep, _Charcoal, _Ember;

        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsAsh.hlsl"
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                return AshHeight(DtUv(position), 0.0);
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
                float3 colour, glow;
                float smoothness;
                float4 v = _Height.Load(int3(texel, 0));
                AshShade(DtUv(position), v, 0.0, colour, smoothness, glow);
                return DtWriteExtra(texel, v.x, colour, smoothness, glow);
            }
            ENDHLSL
        }
    }
}
