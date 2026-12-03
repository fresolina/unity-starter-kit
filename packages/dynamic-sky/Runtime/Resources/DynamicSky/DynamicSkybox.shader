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
            // The air and the clouds from the sky cache (SkyCache.cs) instead of computed here.
            #pragma multi_compile_local_fragment _ DSKY_CACHED
            // Smaller programs while there is no cloud, and while there is no moonlight.
            #pragma multi_compile_local_fragment _ DSKY_NO_CLOUDS
            #pragma multi_compile_local_fragment _ DSKY_NO_MOON

            // Before Core.hlsl, which includes the exposure functions: with it unset they return 1.
            #ifdef PRE_EXPOSE_SKY
                #define _EXPOSURE 1
            #endif
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareExposureTexture.hlsl"
            #include "Packages/com.acurati.dynamic-sky/ShaderLibrary/SkyRender.hlsl"

            struct Attributes {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings {
                float4 positionCS : SV_POSITION;
                float3 dir : TEXCOORD0;
                // DSkyFrame, worked out here: the same at every vertex.
                nointerpolation float3 cloudAmbient : TEXCOORD1;
                nointerpolation float3 sunTop : TEXCOORD2;
                nointerpolation float2 turn : TEXCOORD3;
                // URP's pre-exposure is a texture of one texel: read here, not in every pixel.
                nointerpolation float exposure : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input) {
                Varyings output;
                // In VR both eyes are drawn at once, an instance each: without these every instance went to the left eye.
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.dir = input.positionOS.xyz;
                DSkyFrame frame = DSkyFrameSetup();
                output.cloudAmbient = frame.cloudAmbient;
                output.sunTop = frame.sunTop;
                output.turn = frame.turn;
                output.exposure = GetPreExposureMultiplier();
                return output;
            }

            float4 Frag(Varyings input) : SV_Target {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                DSkyFrame frame;
                frame.cloudAmbient = input.cloudAmbient;
                frame.sunTop = input.sunTop;
                frame.turn = input.turn;
                float3 colour = DSkyRadiance(input.dir, frame);
                colour *= input.exposure;
                return float4(min(colour, 60000.0), 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
