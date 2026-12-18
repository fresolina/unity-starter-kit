// Texel Linked GI's injection (Docs/texel-linked-realtime-gi/design.md, Direct light: drawn from each light): the static
// geometry, the bake's GI mesh, drawn from a light into a target of four words a pixel, for TexelLinkedGiUpdate.compute's
// CSInject: the light texture pixel the surface holds there + 1, or 0 for none; the light's flux through the pixel, for a
// white light of unit intensity, after URP's range fade and spot cone; the area of the surface the pixel covers; and where in
// its light texture pixel it lands (16-bit fractions, x low). A face
// turned away from the light, or a blocker without texels, writes none and still hides what lies behind it: a single-sided
// wall seen from outside does not light its inside. The second pass draws a door's leaf so.
Shader "Hidden/Texel Linked GI/Texel Id"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma target 4.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            // The light being drawn (TexelLinkedGiRuntime.RecordInjection): position, or the direction it shines in for a
            // directional light (xyz), and its kind (w: 0 directional, 1 point, 2 spot); 1 / range^2 (x), the spot's scale and
            // offset (y, z); the spot's direction (xyz); the target's pixels a side (x), the tangent of the view's half angle
            // or, for a directional light, the view's half width in metres (y).
            float4 _TexelLinkedGiInjectLight;
            float4 _TexelLinkedGiInjectFade;
            float4 _TexelLinkedGiInjectSpot;
            float4 _TexelLinkedGiInjectView;

            struct Attributes {
                float3 positionWS : POSITION;
                float3 normalWS : NORMAL;
                float2 atlas : TEXCOORD0;
                float2 receiver : TEXCOORD1;
            };

            struct Varyings {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 atlas : TEXCOORD1;
                nointerpolation float4 normalAndReceiver : TEXCOORD2;
            };

            Varyings Vertex(Attributes input) {
                Varyings output;
                output.positionCS = TransformWorldToHClip(input.positionWS);
                output.positionWS = input.positionWS;
                output.atlas = input.atlas;
                output.normalAndReceiver = float4(input.normalWS, input.receiver.x);
                return output;
            }

            uint4 Fragment(Varyings input) : SV_Target {
                float3 normal = input.normalAndReceiver.xyz;
                float kind = _TexelLinkedGiInjectLight.w;
                float pixels = _TexelLinkedGiInjectView.x;
                float3 toLight;
                float flux, footprint;
                if (kind < 0.5) {
                    toLight = -_TexelLinkedGiInjectLight.xyz;
                    float side = 2.0 * _TexelLinkedGiInjectView.y / pixels;
                    flux = side * side;
                    float cosine = dot(normal, toLight);
                    footprint = flux / max(cosine, 0.05);
                } else {
                    float3 offset = input.positionWS - _TexelLinkedGiInjectLight.xyz;
                    float distanceSqr = max(dot(offset, offset), 1e-8);
                    float distance = sqrt(distanceSqr);
                    float3 direction = offset / distance;
                    toLight = -direction;
                    // The pixel's solid angle, from its place in the view: (2 t / N)^2 / (1 + u^2 + v^2)^(3/2).
                    float3 view = mul(UNITY_MATRIX_V, float4(input.positionWS, 1.0)).xyz;
                    float2 uv = view.xy / max(abs(view.z), 1e-6);
                    float tangent = _TexelLinkedGiInjectView.y;
                    float side = 2.0 * tangent / pixels;
                    float solidAngle = side * side * pow(1.0 + dot(uv, uv), -1.5);
                    // URP's DistanceAttenuation without its 1 / d^2, which the footprint's area cancels; and its spot cone.
                    float factor = distanceSqr * _TexelLinkedGiInjectFade.x;
                    float smoothFactor = saturate(1.0 - factor * factor);
                    float attenuation = smoothFactor * smoothFactor;
                    if (kind > 1.5) {
                        float spot = saturate(dot(_TexelLinkedGiInjectSpot.xyz, direction) * _TexelLinkedGiInjectFade.y + _TexelLinkedGiInjectFade.z);
                        attenuation *= spot * spot;
                    }
                    flux = solidAngle * attenuation;
                    float cosine = dot(normal, toLight);
                    footprint = solidAngle * distanceSqr / max(cosine, 0.05);
                }
                bool receiver = input.normalAndReceiver.w > 0.5;
                if (!receiver || dot(normal, toLight) <= 0.0 || flux <= 0.0) {
                    return uint4(0u, 0u, 0u, 0u);
                }
                float2 atlas = max(input.atlas, 0.0);
                uint2 pixel = (uint2)floor(atlas);
                // Where in its pixel, in 16-bit fractions, for the scatter's bilinear splat.
                uint2 within = (uint2)(frac(atlas) * 65535.0 + 0.5);
                return uint4((pixel.x | (pixel.y << 16)) + 1u, asuint(flux), asuint(footprint), within.x | (within.y << 16));
            }
            ENDHLSL
        }

        // A blocker (TexelLinkedGiRuntime.Blocker), a door's leaf: drawn with its own transform, it writes no texel and hides
        // what lies behind it.
        Pass
        {
            Name "Blocker"
            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma target 4.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 Vertex(float3 positionOS : POSITION) : SV_POSITION {
                return TransformObjectToHClip(positionOS);
            }

            uint4 Fragment() : SV_Target {
                return uint4(0u, 0u, 0u, 0u);
            }
            ENDHLSL
        }
    }
}
