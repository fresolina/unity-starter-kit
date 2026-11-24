// Draws a mesh for BoxCoverage from one face of its box, straight inward (orthographic, both sides of every
// triangle): each pixel holds how deep below the face the nearest surface lies, as a fraction of the box's
// extent along that axis (0 at the face, 1 at the opposite face). Pixels with no surface keep the clear value 1.
Shader "Hidden/SimpleGi/CoverageDraw" {
    SubShader {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass {
            Name "SimpleGiCoverage"
            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 _SgCaptureAxis;   // xyz: the face's axis; w: +1 for the + face, -1 for the - face
            float4 _SgCaptureCenter; // xyz: the box's centre; w: its half size along the axis

            struct Varyings {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            Varyings Vert(float3 positionOS : POSITION) {
                Varyings output;
                output.positionWS = TransformObjectToWorld(positionOS);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                return output;
            }

            float Frag(Varyings input) : SV_Target {
                float along = dot(input.positionWS - _SgCaptureCenter.xyz, _SgCaptureAxis.xyz);
                float halfSize = _SgCaptureCenter.w;
                return saturate((halfSize - _SgCaptureAxis.w * along) / (2.0 * halfSize));
            }
            ENDHLSL
        }
    }
}
