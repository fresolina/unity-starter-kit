// Cel-shaded "anime" look for URP: a hard light/shade boundary with a tinted shade colour instead
// of a smooth gradient, an optional hard specular highlight, a light-side rim, and an
// inverted-hull ink outline whose colour follows the base colour.
// Smooth normals matter: on flat-shaded meshes the shade boundary follows every facet.
Shader "Acurati Starter Kit/Anime"
{
    Properties
    {
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)

        [Header(Shading)]
        _ShadeColor("Shade Color (multiplies base)", Color) = (0.55, 0.52, 0.75, 1)
        _ShadeThreshold("Shade Threshold", Range(-1, 1)) = 0.05
        _ShadeSoftness("Shade Softness", Range(0.001, 0.5)) = 0.06

        [Header(Shadows)]
        _ShadowOffset("Shadow Offset (metres along the normal, 0 = off)", Range(0, 0.1)) = 0.03

        [Header(Highlight)]
        [HDR] _HighlightColor("Highlight Color (black = off)", Color) = (0, 0, 0, 1)
        _HighlightThreshold("Highlight Threshold", Range(0.5, 1)) = 0.96

        [Header(Rim)]
        [HDR] _RimColor("Rim Color (black = off)", Color) = (0.25, 0.25, 0.25, 1)
        _RimPower("Rim Power", Range(0.5, 10)) = 4

        [Header(Outline)]
        _OutlineColor("Outline Color", Color) = (0.3, 0.25, 0.3, 1)
        _OutlineBaseTint("Outline Tinted by Base", Range(0, 1)) = 0.7
        _OutlineWidth("Outline Width (pixels at 1080p, 0 = none)", Range(0, 8)) = 2

        [Header(Default Shading)]
        _Smoothness("Smoothness (URP Lit comparison only)", Range(0, 1)) = 0.3

        [HideInInspector] _Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog
            // Global switch for comparing against the default look: URP Lit's own PBR lighting, no outline.
            #pragma multi_compile_fragment _ ANIME_SHADING_OFF
            // URP's pre-exposure (Use Exposure in the Graphics settings): every shader multiplies its own
            // light by the exposure, and URP applies none afterwards.
            #pragma multi_compile_fragment _ _EXPOSURE
            #pragma multi_compile_instancing

            #include "AnimeInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareExposureTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half3 normalWS : TEXCOORD2;
                half fogFactor : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                VertexPositionInputs positions = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = positions.positionCS;
                output.positionWS = positions.positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.fogFactor = ComputeFogFactor(positions.positionCS.z);
                return output;
            }

            // 0 in shade, 1 in light, with a narrow soft edge between.
            half Band(half value)
            {
                return smoothstep(_ShadeThreshold - _ShadeSoftness, _ShadeThreshold + _ShadeSoftness, value);
            }

            half3 CelLight(Light light, half3 normalWS, half3 viewDirWS, half3 albedo, out half lit)
            {
                half nDotL = dot(normalWS, light.direction);
                half band = Band(nDotL);
                // The side turned away from the light gets it in the shade colour. Where something
                // stands between, the light does not arrive at all and the ambient shade shows: a
                // lamp behind a wall must not light the far side of the wall, even in shade.
                half unshadowed = smoothstep(0.2h, 0.8h, light.shadowAttenuation);
                lit = band * unshadowed;
                half3 shade = lerp(_ShadeColor.rgb, 1.0h, band) * unshadowed;

                half nDotH = dot(normalWS, SafeNormalize(light.direction + viewDirWS));
                half highlight = step(_HighlightThreshold, nDotH) * lit;

                // Light colour includes the intensity. Capped at full brightness, keeping its hue,
                // so close to a lamp a surface shows its base colour instead of washing out to
                // white; further away it falls off as usual. Full brightness is the screen's, so the
                // light is exposed first; in float, as a light in physical units overflows a half.
                float3 radiance = light.color * (light.distanceAttenuation * GetPreExposureMultiplier());
                radiance /= max(1.0h, max(radiance.r, max(radiance.g, radiance.b)));

                return (albedo * shade + _HighlightColor.rgb * highlight) * radiance;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * _BaseColor;
                half3 normalWS = normalize(input.normalWS);
                half3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalWS = normalWS;
                inputData.viewDirectionWS = viewDirWS;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                half4 shadowMask = half4(1, 1, 1, 1);

                #if defined(ANIME_SHADING_OFF)
                    inputData.fogCoord = input.fogFactor;
                    inputData.bakedGI = SampleSH(normalWS);
                    inputData.shadowMask = shadowMask;
                    SurfaceData surfaceData = (SurfaceData)0;
                    surfaceData.albedo = albedo.rgb;
                    surfaceData.alpha = 1;
                    surfaceData.smoothness = _Smoothness;
                    surfaceData.normalTS = half3(0, 0, 1);
                    surfaceData.occlusion = 1;
                    half4 pbr = UniversalFragmentPBR(inputData, surfaceData);
                    return half4(MixFog(pbr.rgb, input.fogFactor), 1);
                #else

                // The shadow lookup starts a little off the surface, along the shading normal. A seam whose smooth
                // normal faces the light is otherwise shadowed by its own triangle, and the cel band shows that
                // as dark dashes that move with the pose.
                float3 shadowPositionWS = input.positionWS + normalWS * _ShadowOffset;
                inputData.shadowCoord = TransformWorldToShadowCoord(shadowPositionWS);

                // Flat ambient (the probe's average, not per-normal) so the indirect light does not
                // reintroduce a smooth gradient across the form. It is a floor under the direct
                // light rather than added to it: a surface in full light shows its base colour, as
                // cel shading should, instead of base plus ambient (which blows bright walls out
                // to white under a strong indoor ambient).
                half3 ambient = albedo.rgb * _ShadeColor.rgb * (SampleSH(half3(0, 0, 0)) * GetPreExposureMultiplier());

                // Each surface takes its strongest light rather than the sum, so where two lamps
                // reach, it still shows its base colour and not a washed-out white.
                half lit;
                Light mainLight = GetMainLight(inputData.shadowCoord, inputData.positionWS, shadowMask);
                half3 color = max(ambient, CelLight(mainLight, normalWS, viewDirWS, albedo.rgb, lit));

                #if defined(_ADDITIONAL_LIGHTS)
                    uint pixelLightCount = GetAdditionalLightsCount();
                    half additionalLit;

                    #if USE_CLUSTER_LIGHT_LOOP
                    [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
                    {
                        CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
                        Light light = GetAdditionalLight(lightIndex, shadowPositionWS, shadowMask);
                        color = max(color, CelLight(light, normalWS, viewDirWS, albedo.rgb, additionalLit));
                        lit = max(lit, additionalLit);
                    }
                    #endif

                    LIGHT_LOOP_BEGIN(pixelLightCount)
                        Light light = GetAdditionalLight(lightIndex, shadowPositionWS, shadowMask);
                        color = max(color, CelLight(light, normalWS, viewDirWS, albedo.rgb, additionalLit));
                        lit = max(lit, additionalLit);
                    LIGHT_LOOP_END
                #endif

                // Rim only on the lit side (of any light), as a thin bright edge.
                half rim = pow(saturate(1.0h - dot(normalWS, viewDirWS)), _RimPower);
                color += _RimColor.rgb * step(0.5h, rim) * lit;

                color = MixFog(color, input.fogFactor);
                return half4(color, 1);
                #endif
            }
            ENDHLSL
        }

        Pass
        {
            // Inverted hull: back faces pushed out along the normal in screen space, so the line
            // keeps a constant pixel width at any distance.
            Name "Outline"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Front

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile_vertex _ ANIME_SHADING_OFF
            #pragma multi_compile_instancing

            #include "AnimeInput.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half fogFactor : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                float4 positionCS = TransformObjectToHClip(input.positionOS.xyz);
                float3 normalCS = mul((float3x3)UNITY_MATRIX_VP, TransformObjectToWorldNormal(input.normalOS));
                float2 direction = normalize(normalCS.xy + 1e-5);
                // Pixels at 1080p, scaled with the screen height; clip-space width is 2 per screen.
                float2 offset = direction * (_OutlineWidth * 2.0 / 1080.0);
                offset.x *= _ScreenParams.y / _ScreenParams.x;
                positionCS.xy += offset * positionCS.w;
                #if defined(ANIME_SHADING_OFF)
                    positionCS = float4(0, 0, 0, 1); // degenerate: no outline in the default look
                #endif
                // Width 0 draws no outline at all, rather than the back faces at their own place:
                // a one-sided face (a cutaway wall) would otherwise show them as a solid sheet.
                if (_OutlineWidth <= 0) positionCS = float4(0, 0, 0, 1);

                output.positionCS = positionCS;
                output.fogFactor = ComputeFogFactor(positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half3 color = _OutlineColor.rgb * lerp(1.0h, _BaseColor.rgb, _OutlineBaseTint);
                return half4(MixFog(color, input.fogFactor), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "AnimeInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma multi_compile_instancing

            #include "AnimeInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_instancing

            #include "AnimeInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthNormalsPass.hlsl"
            ENDHLSL
        }
    }
}
