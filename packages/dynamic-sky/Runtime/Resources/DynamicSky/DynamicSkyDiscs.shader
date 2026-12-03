// The sun's and the moon's discs (SkyDiscQuads.cs; Docs/dynamic-sky/design.md, Rendering): a small quad each, drawn after
// the skybox and added to it, so that only the pixels round a disc pay for one. A disc is seen through the air, the clouds
// in front of it, read here as the skybox reads them, and the ground's fade below the horizon. Its edge is smoothed over a
// pixel here: it is thousands of times brighter than what is behind it, and inside a quad MSAA does not touch it.
Shader "Hidden/Acurati/DynamicSkyDiscs" {
    SubShader {
        // First of the transparents, as the stars: the skybox is drawn before them.
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-499" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Cull Off ZWrite Off ZTest LEqual
        Blend One One, Zero One

        Pass {
            Name "Discs"

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            // URP's keyword for what it draws after the skybox: PRE_EXPOSE_SKY, the skybox's own, is off again by then.
            #pragma multi_compile _ _EXPOSURE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareExposureTexture.hlsl"
            #include "Packages/com.acurati.dynamic-sky/ShaderLibrary/SkyRender.hlsl"

            #define DSKY_DISC_REACH 1.1 // how far a quad reaches from a disc's middle, in the disc's radii, besides the smoothed edge
            #define DSKY_DISC_EDGE 1.2  // the width of a disc's smoothed edge, in pixels

            float4 _DSky_DiscsOn;  // x the sun's disc may show, y the moon's
            float4 _DSky_MoonT;    // xyz the moon disc's right axis, w the disc's albedo
            float4 _DSky_MoonB;    // xyz its up axis
            float4 _DSky_MoonSun;  // xyz the sun's direction in the moon's frame (right, up, towards the viewer), w earthshine

            struct Attributes {
                float3 corner : POSITION; // xy the corner of the quad, z 0 the sun's, 1 the moon's
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings {
                float4 positionCS : SV_POSITION;
                float3 dir : TEXCOORD0;
                nointerpolation float3 through : TEXCOORD1; // what the air lets through of the disc
                nointerpolation float2 turn : TEXCOORD2;    // DSkyFrame's
                nointerpolation float2 values : TEXCOORD3;  // x 1 for the moon's, y URP's pre-exposure
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input) {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                bool moon = input.corner.z > 0.5;
                float4 body = moon ? _DSky_Moon : _DSky_Sun;
                float3 right = normalize(cross(abs(body.y) < 0.99 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0), body.xyz));
                float3 up = cross(body.xyz, right);
                // The angle a pixel spans in the middle of the view, where it spans the most.
                float pixelAngle = 2.0 / (abs(UNITY_MATRIX_P._m11) * _ScaledScreenParams.y);
                float reach = body.w * DSKY_DISC_REACH + pixelAngle * DSKY_DISC_EDGE;
                output.dir = body.xyz + (right * input.corner.x + up * input.corner.y) * reach;
                // A direction, not a place, at the far plane; a disc that cannot show has its corners in one point.
                output.positionCS = mul(UNITY_MATRIX_VP, float4(output.dir, 0.0));
                output.positionCS.z = UNITY_RAW_FAR_CLIP_VALUE * output.positionCS.w;
                if ((moon ? _DSky_DiscsOn.y : _DSky_DiscsOn.x) < 0.5) {
                    output.positionCS = 0.0;
                }
                output.through = DSkyTransmittance(_DSky_Planet.z, moon ? max(body.y, 0.0) : body.y);
                output.turn = DSkyFrameSetup().turn;
                output.values = float2(moon ? 1.0 : 0.0, GetPreExposureMultiplier());
                return output;
            }

            // A pixel's distance from a disc's middle, in the disc's radii. By the chord, which keeps its precision for a
            // disc this small.
            float DiscDistance(float3 dir, float4 body) {
                return length(dir - body.xyz) / body.w;
            }

            // The moon's radiance where the view meets it; a pixel just off the disc gets that of its rim.
            float3 MoonDisc(float3 dir, float3 through) {
                float2 xy = float2(dot(dir, _DSky_MoonT.xyz), dot(dir, _DSky_MoonB.xyz)) / _DSky_Moon.w;
                xy /= max(length(xy), 1.0);
                float z = sqrt(max(0.0, 1.0 - dot(xy, xy)));
                float3 n = float3(xy, z);
                float lit = saturate(dot(n, _DSky_MoonSun.xyz) * 1.5);
                float seas = _DSky_Noise.SampleLevel(sampler_DSkyLinearRepeat, xy * 0.35 + 0.5, 2.0).g;
                float albedo = _DSky_MoonT.w * lerp(0.55, 1.1, saturate((seas - 0.3) * 2.0));
                float limb = lerp(0.65, 1.0, z);
                float3 radiance = albedo * limb * (lit + _DSky_MoonSun.w) * _DSky_SunE.rgb / DSKY_PI;
                return radiance * through;
            }

            // The glow round the disc is the air's; the disc itself is a limb-darkened circle of the sun's radiance.
            float3 SunDisc(float x, float3 through) {
                float R = _DSky_Sun.w;
                float mu = sqrt(max(0.0, 1.0 - x * x));
                float limb = (1.0 - 0.6 * (1.0 - mu)) / (1.0 - 0.6 / 3.0);
                float3 radiance = _DSky_SunE.rgb / (DSKY_PI * R * R) * limb;
                return min(radiance * through, _DSky_SunE.w);
            }

            // What a pixel shows of a disc that covers a share of it. A plain share of a disc far over white is still white,
            // which leaves the edge as hard as without: when the picture is exposed here, the share is taken of what a
            // tonemapper makes of the light, near enough x / (1 + x). For a dim disc the two are the same.
            float3 Covered(float3 disc, float coverage) {
            #ifdef _EXPOSURE
                return disc * coverage / (1.0 + disc * (1.0 - coverage));
            #else
                return disc * coverage;
            #endif
            }

            float4 Frag(Varyings input) : SV_Target {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 dir = normalize(input.dir);
                // Only what the clouds let through is wanted: of the frame, how the cirrus is turned.
                DSkyFrame frame = (DSkyFrame)0;
                frame.turn = input.turn;
                // The clouds' noise before any branch of the pixel's, as its mips need.
                DSkyCloudPlane plane = (DSkyCloudPlane)0;
                DSkyCloudNoise noise = (DSkyCloudNoise)0;
                [branch] if (DSKY_HAS_CLOUDS) {
                    plane = DSkyCloudPlaneAt(dir);
                    noise = DSkyCloudNoiseAt(frame, plane.q);
                }
                bool moon = input.values.x > 0.5;
                float x = DiscDistance(dir, moon ? _DSky_Moon : _DSky_Sun);
                float coverage = saturate((1.0 - x) / max(fwidth(x) * DSKY_DISC_EDGE, 1e-4) + 0.5);
                float3 disc = 0.0;
                [branch] if (dir.y > -0.02 && coverage > 0.0) {
                    disc = moon ? MoonDisc(dir, input.through) : SunDisc(min(x, 1.0), input.through);
                }
                [branch] if (DSKY_HAS_CLOUDS && any(disc > 0.0)) {
                    float4 cirrus, cumulus;
                    DSkyClouds(dir, frame, plane, noise, cirrus, cumulus);
                    disc *= cirrus.a * cumulus.a;
                }
                // Below the horizon the ground covers it.
                if (dir.y < 0.0) {
                    disc *= 1.0 - smoothstep(0.02, -0.01, dir.y);
                }
                return float4(min(Covered(disc * input.values.y, coverage), 60000.0), 0.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
