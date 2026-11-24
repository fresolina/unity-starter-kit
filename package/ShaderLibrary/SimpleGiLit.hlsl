#ifndef SIMPLE_GI_LIT_INCLUDED
#define SIMPLE_GI_LIT_INCLUDED

// Feeds Simple GI's light to URP Lit's own pass code, for Simple GI/Lit.
//
// Include it after LitInput.hlsl and before LitForwardPass.hlsl or LitGBufferPass.hlsl. When the pass
// defines _SCREEN_SPACE_IRRADIANCE (Simple GI/Lit does, under its own _SIMPLE_GI keyword, which URP
// does not strip), URP's InitializeBakedGIData reads its ambient light through the three-argument
// SAMPLE_GI(texture, positionCS.xy, normalWS). This file points that macro at the renderer's own box
// instead of URP's screen texture, so opaque and transparent surfaces both get it.

#if defined(_SIMPLE_GI)

#if !defined(_SCREEN_SPACE_IRRADIANCE)
    #error "Simple GI/Lit: define _SCREEN_SPACE_IRRADIANCE under _SIMPLE_GI before including LitInput.hlsl"
#endif

// Lighting.hlsl's own first includes, so that GlobalIllumination below can be redirected before Lighting.hlsl's
// UniversalFragmentPBR calls it.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/BRDF.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Debug/Debugging3D.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GlobalIllumination.hlsl"
#include "Packages/com.acurati.simple-gi/ShaderLibrary/SimpleGiSample.hlsl"

// Per colour, how the light around this pixel from its reflection's direction compares with the sky's light from
// there: the cache's light over the ambient probe's, both read for that direction. Set by SgLitIrradiance and applied
// to Lit's environment reflection by SgGlobalIllumination. URP's reflections come from the sky's reflection probe,
// which nothing occludes, so without it a metal bowl in a shaded arcade mirrors the full bright sky; scaled, the
// probe keeps its detail but takes the colour and brightness of what surrounds the point (the sunlit stone of a
// courtyard, the dark of an arcade). One number per colour, not one in all: a single ratio would keep the sky's blue
// and lay a blue sheen over every smooth surface beside a sunlit wall.
static half3 sg_ReflectionScale = 1.0h;

// The light a renderer's surface receives: its box's faces read at the point and blended by the normal, or
// URP's ambient probe (light probes or the sky, as Lit uses without Simple GI) for a renderer without a box.
// Also sets sg_ReflectionScale.
half3 SgLitIrradiance(float3 positionWS, float3 normalWS, half3 viewDirectionWS) {
    sg_ReflectionScale = 1.0h;
    uint box = SgRendererBox(unity_RendererUserValue);
    if (box == SG_NO_BOX) {
        return EvaluateAmbientProbe(normalWS);
    }
    float3 reflected = reflect(-viewDirectionWS, normalWS);
    half3 fromReflection = SgBoxIrradiance(box, positionWS, reflected);
    half3 skyFromReflection = EvaluateAmbientProbe(reflected);
    // Capped where the sky is nearly black from that direction, so the ratio cannot run away.
    sg_ReflectionScale = min(fromReflection / max(skyFromReflection, 1e-3h), 64.0h);
    return SgBoxIrradiance(box, positionWS, normalWS);
}

// URP's macro passes no world position or view direction, so this reads them from the InputData that Lit's
// forward and GBuffer passes have filled in by then (InitializeBakedGIData's `inputData`; Shadows.hlsl makes
// Lit interpolate positionWS in every variant).
#if !defined(REQUIRES_WORLD_SPACE_POS_INTERPOLATOR)
    #error "Simple GI/Lit needs the world position, which URP Lit no longer interpolates"
#endif
#undef SAMPLE_GI
#define SAMPLE_GI(irradianceTexture, positionSS, normalWS) \
    SgLitIrradiance(inputData.positionWS, normalWS, inputData.viewDirectionWS)

// URP's nine-argument GlobalIllumination (GlobalIllumination.hlsl, URP 17.6) with one change, marked Simple GI: the
// environment reflection is scaled by sg_ReflectionScale. The diffuse light and the occlusion are URP's own. Redo the
// copy on a URP upgrade.
half3 SgGlobalIllumination(BRDFData brdfData, BRDFData brdfDataClearCoat, float clearCoatMask,
    half3 bakedGI, half occlusion, float3 positionWS,
    half3 normalWS, half3 viewDirectionWS, float2 normalizedScreenSpaceUV)
{
// Prevent calling 'reflect' from causing NdotV to be computed twice on Adreno GPUs
#if (UNITY_PLATFORM_META_QUEST) // This is platform specific change targeting performance only
    half NdotV = dot(normalWS, viewDirectionWS);
    half NdotV2 = NdotV + NdotV;    // 2.0h * normalWS * NdotV was resulting in promotion to 32 bit precision
    half3 reflectVector = normalWS * NdotV2 - viewDirectionWS;
    half NoV = saturate(NdotV);
#else
    half3 reflectVector = reflect(-viewDirectionWS, normalWS);
    half NoV = saturate(dot(normalWS, viewDirectionWS));
#endif
    half fresnelTerm = Pow4(1.0 - NoV);

    half3 indirectDiffuse = bakedGI;
    half3 indirectSpecular = GlossyEnvironmentReflection(reflectVector, positionWS, brdfData.perceptualRoughness, 1.0h, normalizedScreenSpaceUV)
        * sg_ReflectionScale; // Simple GI

    half3 color = EnvironmentBRDF(brdfData, indirectDiffuse, indirectSpecular, fresnelTerm);

    if (IsOnlyAOLightingFeatureEnabled())
    {
        color = half3(1,1,1); // "Base white" for AO debug lighting mode
    }

#if defined(_CLEARCOAT) || defined(_CLEARCOATMAP)
    half3 coatIndirectSpecular = GlossyEnvironmentReflection(reflectVector, positionWS, brdfDataClearCoat.perceptualRoughness, 1.0h, normalizedScreenSpaceUV)
        * sg_ReflectionScale; // Simple GI
    // TODO: "grazing term" causes problems on full roughness
    half3 coatColor = EnvironmentBRDFClearCoat(brdfDataClearCoat, clearCoatMask, coatIndirectSpecular, fresnelTerm);

    // Blend with base layer using khronos glTF recommended way using NoV
    // Smooth surface & "ambiguous" lighting
    // NOTE: fresnelTerm (above) is pow4 instead of pow5, but should be ok as blend weight.
    half coatFresnel = kDielectricSpec.x + kDielectricSpec.a * fresnelTerm;
    return (color * (1.0 - coatFresnel * clearCoatMask) + coatColor) * occlusion;
#else
    return color * occlusion;
#endif
}

// Every later nine-argument call goes to the copy above: UniversalFragmentPBR's in Lighting.hlsl (included next, so
// its body is compiled with this macro) and LitGBufferPass's own. URP's functions above were compiled before it.
#define GlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, \
        viewDirectionWS, normalizedScreenSpaceUV) \
    SgGlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, \
        viewDirectionWS, normalizedScreenSpaceUV)

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

#endif

#endif
