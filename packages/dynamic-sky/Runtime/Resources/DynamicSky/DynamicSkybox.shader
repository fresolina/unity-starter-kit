// The sky itself (Docs/dynamic-sky/design.md, Rendering): URP draws it as the skybox, after the opaque objects, so only the pixels
// no surface covers are shaded. Everything it reads is global, set once a frame by DynamicSky.cs. Radiance is in nits,
// times URP's pre-exposure when the pipeline uses it.
Shader "Acurati/Dynamic Skybox" {
    SubShader {
        Tags { "RenderType" = "Background" "Queue" = "Background" "PreviewType" = "Skybox" "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off

        Pass {
            Name "Sky"

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ PRE_EXPOSE_SKY

            // Before Core.hlsl, which includes the exposure functions: with it unset they return 1.
            #ifdef PRE_EXPOSE_SKY
                #define _EXPOSURE 1
            #endif
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareExposureTexture.hlsl"
            #include "Packages/com.acurati.dynamic-sky/ShaderLibrary/SkyRender.hlsl"

            struct Attributes {
                float4 positionOS : POSITION;
            };

            struct Varyings {
                float4 positionCS : SV_POSITION;
                float3 dir : TEXCOORD0;
            };

            Varyings Vert(Attributes input) {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.dir = input.positionOS.xyz;
                return output;
            }

            float4 Frag(Varyings input) : SV_Target {
                float3 colour = DSkyRadiance(input.dir, true, true);
                colour *= GetPreExposureMultiplier();
                return float4(min(colour, 60000.0), 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
