// The stars (SkyStarField.cs; Docs/dynamic-sky/design.md, Stars): a small quad each, drawn after the skybox and added to
// it, so that only the pixels round a star pay for one. The stars stand still in the world. Everything about a star that is
// the same over its few pixels (where it is, what the air and the clouds leave of it, its twinkle) is worked out in its vertices.
Shader "Hidden/Acurati/DynamicSkyStars" {
    SubShader {
        // First of the transparents: the skybox is drawn before them and would cover stars drawn with the opaques.
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-499" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Cull Off ZWrite Off ZTest LEqual
        Blend One One, Zero One

        Pass {
            Name "Stars"

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            // URP's keyword for what it draws after the skybox: PRE_EXPOSE_SKY, the skybox's own, is off again by then.
            #pragma multi_compile _ _EXPOSURE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareExposureTexture.hlsl"
            #include "Packages/com.acurati.dynamic-sky/ShaderLibrary/SkyRender.hlsl"

            #define DSKY_STAR_CELLS 64.0 // SkyStarField.Cells
            #define DSKY_STAR_REACH 3.5  // how far a quad reaches from its star, in the sigmas of the star's profile

            float4 _DSky_Stars;    // x peak radiance (nits), y the sky radiance that hides them (nits), z twinkle, w time (s)

            struct Attributes {
                float3 star : POSITION;    // xy the star in its cube face's grid of cells, z the face
                float4 corner : TEXCOORD0; // xy the corner of the quad, z the twinkle's phase, w its speed (0: a steady star)
                float3 light : TEXCOORD1;  // colour times brightness
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings {
                float4 positionCS : SV_POSITION;
                float2 offset : TEXCOORD0; // from the star, in sigmas
                nointerpolation float3 colour : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // The direction of a point of a cube face's grid, in the world: the same at every time of day.
            float3 StarDirection(uint face, float2 g) {
                float2 a = tan((g / DSKY_STAR_CELLS * 2.0 - 1.0) * (DSKY_PI / 4.0));
                float s = (face & 1u) != 0u ? -1.0 : 1.0;
                float3 d = face < 2u ? float3(s, a.x, a.y) : face < 4u ? float3(a.x, s, a.y) : float3(a.x, a.y, s);
                return normalize(d);
            }

            // Where a view ray towards dir, a little off a star's, meets the clouds' plane, as a step from the star's.
            float2 CloudStep(float3 dir, float2 q) {
                return dir.xz / max(dir.y, 0.04) - q;
            }

            // What the clouds let through of a star, by the same layers as the skybox draws.
            float ThroughClouds(float3 dir, float pixelAngle) {
                float3 t = normalize(cross(dir, abs(dir.y) < 0.99 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0)));
                DSkyCloudPlane plane;
                plane.q = dir.xz / max(dir.y, 0.04);
                plane.qx = CloudStep(dir + t * pixelAngle, plane.q);
                plane.qy = CloudStep(dir + cross(dir, t) * pixelAngle, plane.q);
                DSkyFrame frame = DSkyFrameSetup();
                float4 cirrus, cumulus;
                DSkyClouds(dir, frame, plane, DSkyCloudNoiseGrad(frame, plane), cirrus, cumulus);
                return cirrus.a * cumulus.a;
            }

            Varyings Vert(Attributes input) {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                // A star that cannot be seen: its four corners in one point, which covers no pixel.
                output.positionCS = 0.0;
                output.offset = 0.0;
                output.colour = 0.0;

                uint face = (uint)(input.star.z + 0.5);
                float3 dir = StarDirection(face, input.star.xy);
                if (dir.y <= 0.0) {
                    return output;
                }
                float visible = exp(-DSkyLuminance(DSkyAir(dir)) / _DSky_Stars.y) * smoothstep(0.0, 0.15, dir.y);
                if (visible <= 0.002) {
                    return output;
                }
                // The angle a pixel spans towards the star: its disc is as wide as that, so that it never shimmers and
                // never vanishes. Towards the sides of the view a pixel spans less: this is the larger of how far the
                // view ray turns from a pixel to the next across and up.
                float3 v = abs(mul((float3x3)UNITY_MATRIX_V, dir));
                float aside = max(v.x, v.y);
                float pixelAngle = 2.0 * v.z * sqrt(v.z * v.z + aside * aside) / (abs(UNITY_MATRIX_P._m11) * _ScaledScreenParams.y);
                visible *= ThroughClouds(dir, pixelAngle);
                if (visible <= 0.002) {
                    return output;
                }
                float pixel = max(pixelAngle / (0.5 * DSKY_PI / DSKY_STAR_CELLS), 1e-4);
                float sigma = clamp(pixel * 0.55, 0.01, 0.07);
                output.offset = input.corner.xy * DSKY_STAR_REACH;
                // A direction, not a place: the stars are infinitely far, for either eye. At the far plane, so that
                // whatever is drawn in front covers them.
                output.positionCS = mul(UNITY_MATRIX_VP, float4(StarDirection(face, input.star.xy + output.offset * sigma), 0.0));
                output.positionCS.z = UNITY_RAW_FAR_CLIP_VALUE * output.positionCS.w;
                // Two waves that do not repeat together, so that a twinkling star flickers rather than pulses.
                float twinkle = 1.0;
                if (input.corner.w > 0.0) {
                    float t = _DSky_Stars.w * input.corner.w;
                    twinkle += _DSky_Stars.z * (0.6 * sin(t + input.corner.z) + 0.4 * sin(t * 2.31 + input.corner.z * 3.7));
                }
                output.colour = input.light * (twinkle * _DSky_Stars.x * visible * GetPreExposureMultiplier());
                return output;
            }

            float4 Frag(Varyings input) : SV_Target {
                return float4(min(input.colour * exp(-0.5 * dot(input.offset, input.offset)), 60000.0), 0.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
