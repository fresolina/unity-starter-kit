// Multiplies the camera's HDR image by its auto exposure (SimpleGiExposure.compute), before URP's
// post-processing and tonemapping. Used by SimpleAutoExposureFeature through a render graph blit.
Shader "Hidden/SimpleGi/Exposure" {
    SubShader {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off
        ZTest Always
        Cull Off

        Pass {
            Name "SimpleGiExposure"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            StructuredBuffer<float> _SgExposure; // [0]: the exposure multiplier

            half4 Frag(Varyings input) : SV_Target {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half4 color = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, input.texcoord, 0);
                return half4(color.rgb * _SgExposure[0], color.a);
            }
            ENDHLSL
        }
    }
}
