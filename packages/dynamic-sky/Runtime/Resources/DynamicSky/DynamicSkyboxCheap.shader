// The sky at its cheapest (DynamicSky.Quality, Docs/dynamic-sky/design.md, Super cheap): the air map, one cumulus layer
// lit without looking towards the light, and the ground; the sun's and moon's discs are drawn over it as over the full
// sky. No cirrus, no stars. The cloud's shape is the full sky's, so what dims the sun is what is seen in front of it. A
// shader of its own, so that a headset compiles a small program; what is the same everywhere is worked out in the
// vertices, exposed there, so that the pixel's colours fit in half precision.
Shader "Acurati/Dynamic Skybox Cheap" {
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
                // All exposed already.
                nointerpolation half3 cloudAmbient : TEXCOORD1;
                nointerpolation half3 cloudSun : TEXCOORD2;
                nointerpolation half3 cloudMoon : TEXCOORD3;
                nointerpolation half3 ground : TEXCOORD4;
                nointerpolation float exposure : TEXCOORD5;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input) {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.dir = input.positionOS.xyz;
                DSkyFrame frame = DSkyFrameSetup();
                float exposure = GetPreExposureMultiplier();
                float albedo = _DSky_CloudLight.w;
                output.cloudAmbient = frame.cloudAmbient * albedo * exposure;
                output.cloudSun = min(frame.sunTop * albedo * exposure, 30000.0);
                output.cloudMoon = _DSky_MoonE.rgb * albedo * exposure * step(0.5, _DSky_Flags.y) * step(0.0, _DSky_Moon.y);
                output.ground = _DSky_Ground.rgb * exposure;
                output.exposure = exposure;
                return output;
            }

            // The clouds' phase function, near enough, without a root or a divide: DSkyCloudPhase within a few hundredths
            // at its middle and ends.
            half CheapPhase(half c) {
                half forward = saturate(c);
                half squared = forward * forward;
                return 0.17 + 0.06 * c * c + 1.35 * squared * squared * forward;
            }

            float4 Frag(Varyings input) : SV_Target {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 dir = normalize(input.dir);

                // The cloud: two fetches in every pixel, with the hardware's own mip, so before any branch of the pixel's.
                half dens = 0.0;
                [branch] if (DSKY_HAS_CLOUDS && _DSky_LayersOff.y < 0.5) {
                    float2 base = dir.xz * (_DSky_Cloud0.w * _DSky_Cloud0.x / max(dir.y, 0.04));
                    half zoneMap = _DSky_Noise.Sample(sampler_DSkyLinearRepeat, base * _DSky_CloudZone.x + _DSky_CloudZone.yz).r;
                    half4 noise = _DSky_Noise.Sample(sampler_DSkyLinearRepeat, base + _DSky_CloudWind.xy);
                    dens = DSkyCloudShape(zoneMap, noise.g, noise.b, _DSky_Cloud0.y);
                }

                half3 air = DSkyAir(dir) * input.exposure;
                half3 colour = air;

                // Lit as if the cloud towards the light were some share of what it is at the point, fitted to the full sky:
                // the sun's taps usually find far thinner cloud than the point, the moon's hardly.
                [branch] if (dens > 0.001 && dir.y > 0.0) {
                    half opacity = (1.0 - exp(-dens * (half)_DSky_Cloud0.z)) * smoothstep(0.0, (half)_DSky_CloudLight.x, (half)dir.y);
                    half sunLit = exp(-dens * (half)_DSky_Cloud0.z * 0.04);
                    half3 cloud = input.cloudAmbient * (1.0 - 0.35 * dens)
                        + input.cloudSun * (CheapPhase(dot(dir, _DSky_Sun.xyz)) * sunLit);
                    [branch] if (DSKY_HAS_MOONLIGHT) {
                        half moonLit = exp(-dens * (half)_DSky_Cloud0.z * 0.18);
                        cloud += input.cloudMoon * (CheapPhase(dot(dir, _DSky_Moon.xyz)) * moonLit);
                    }
                    colour = lerp(colour, cloud, opacity);
                }

                [branch] if (dir.y < 0.02) {
                    half3 horizon = dir.y < 0.0 ? air : colour;
                    half3 land = lerp(horizon, input.ground, saturate(-dir.y / DSKY_GROUND_FADE));
                    colour = lerp(colour, land, saturate((0.02 - dir.y) / 0.03));
                }
                return float4(colour, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
