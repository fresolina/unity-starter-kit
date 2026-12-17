#ifndef TEXEL_LINKED_GI_LIT_INCLUDED
#define TEXEL_LINKED_GI_LIT_INCLUDED

// Feeds the light texture to URP Lit's own pass code, for Texel Linked GI/Lit.
//
// Include it after LitInput.hlsl and before LitForwardPass.hlsl or LitGBufferPass.hlsl. Under _TEXEL_LINKED_GI the
// pass turns on LIGHTMAP_ON, so URP's Varyings carry the mesh's UV1 to the fragment shader; this file points URP's two
// lightmap functions at the light texture instead of Unity's lightmaps:
//   - TransformLightmapUV, in the vertex shader, places UV1 in the renderer's rect of the light texture, read from
//     _TexelLinkedGiRects at the renderer's index (Renderer.SetShaderUserValue), so the fragment shader does no buffer read;
//   - InitializeBakedGI, in the fragment shader, samples the light texture there: the indirect light the surface
//     receives.
// A renderer without a rect (index 0, or none set) keeps URP's ambient probe.

#if defined(_TEXEL_LINKED_GI)

// GlobalIllumination.hlsl defines the functions replaced here (the lightmap UV's by Lightmaps.hlsl); it is included here, before
// Lighting.hlsl below and the pass (include guards keep it to once), so that their calls can be redirected.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/BRDF.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GlobalIllumination.hlsl"

// Per renderer index: UV1's scale (xy) and offset (zw) into the light texture. Index 0 has none (zero scale).
StructuredBuffer<float4> _TexelLinkedGiRects;
uint _TexelLinkedGiRectCount;
uint _TexelLinkedGiReflectionsFollowLight;
TEXTURE2D(_TexelLinkedGiLight);

// UV1 placed in the renderer's rect of the light texture, or (-1, -1) for a renderer without one.
float2 TexelLinkedGiLightUV(float2 uv1) {
    uint index = unity_RendererUserValue;
    float4 rect = index < _TexelLinkedGiRectCount ? _TexelLinkedGiRects[index] : float4(0.0, 0.0, 0.0, 0.0);
    return rect.x > 0.0 ? uv1 * rect.xy + rect.zw : float2(-1.0, -1.0);
}

// The indirect light at a pixel: the light texture at its UV, or URP's ambient probe for a renderer without a rect.
half3 TexelLinkedGiIrradiance(float2 lightUV, half3 normalWS) {
    if (lightUV.x < 0.0) {
        return EvaluateAmbientProbe(normalWS);
    }
    return SAMPLE_TEXTURE2D_LOD(_TexelLinkedGiLight, sampler_LinearClamp, lightUV, 0).rgb;
}

// How strong the environment reflection is at this pixel: the light it receives against the reflection probes' own from the
// same direction. URP reflects the probes, by default the sky's, which nothing occludes: without this every smooth surface
// in a closed room mirrors the bright sky, most at grazing angles. Set by InitializeBakedGI; 1 for a renderer without a rect,
// or with the volume's Reflections Follow Light off.
static half3 tlg_ReflectionScale = 1.0h;

// The light the reflection probes hold from a direction, as diffuse light: their blurriest mip there.
half3 TexelLinkedGiProbeLight(half3 direction, float3 positionWS, float2 normalizedScreenSpaceUV) {
#if defined(_ENVIRONMENTREFLECTIONS_OFF)
    return _GlossyEnvironmentColor.rgb;
#else
    if (_REFLECTION_PROBE_BLENDING) {
        return CalculateIrradianceFromReflectionProbes(direction, positionWS, 1.0h, normalizedScreenSpaceUV);
    }
    return GlossyEnvironmentReflection(direction, 1.0h, 1.0h, true);
#endif
}

// In place of URP's InitializeBakedGI (GlobalIllumination.hlsl), which Lit's forward and GBuffer passes call from their
// InitializeBakedGIData. GIParams carries no screen UV, so the macro below reads it from InitializeBakedGIData's
// `inputData`, filled in by then. The shadow mask is URP's own for a lightmapped surface.
void TexelLinkedGiInitializeBakedGI(GIParams giParams, float2 normalizedScreenSpaceUV, out URP_LIGHT_ACCUM3 bakedGI,
    out half4 shadowMask) {
    bakedGI = TexelLinkedGiIrradiance(giParams.staticLightmapUV, giParams.normalWS);
    shadowMask = SampleShadowMask(giParams.staticLightmapUV);
    tlg_ReflectionScale = 1.0h;
    if (giParams.staticLightmapUV.x >= 0.0 && _TexelLinkedGiReflectionsFollowLight != 0u) {
        tlg_ReflectionScale = min((half3)bakedGI
            / max(TexelLinkedGiProbeLight(giParams.normalWS, giParams.positionWS, normalizedScreenSpaceUV), 1e-3h), 1.0h);
    }
}

#define InitializeBakedGI(giParams, bakedGI, shadowMask) \
    TexelLinkedGiInitializeBakedGI(giParams, inputData.normalizedScreenSpaceUV, bakedGI, shadowMask)
#define TransformLightmapUV(lightmapUV, lightmapScaleOffset) TexelLinkedGiLightUV(lightmapUV)

// URP's eleven-argument GlobalIllumination (GlobalIllumination.hlsl, URP 17.7) with one change, marked Texel
// Linked GI: the environment reflection is scaled by tlg_ReflectionScale. Redo the copy on a URP upgrade.
URP_LIGHT_ACCUM3 TexelLinkedGiGlobalIllumination(BRDFData brdfData, BRDFData brdfDataClearCoat, float clearCoatMask,
    URP_LIGHT_ACCUM3 bakedGI, half occlusion, float3 positionWS,
    half3 normalWS, half3 viewDirectionWS, float2 normalizedScreenSpaceUV, bool useClearCoat, bool useEnvironmentReflections)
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

    URP_LIGHT_ACCUM3 indirectDiffuse = bakedGI;
    half3 indirectSpecular = GlossyEnvironmentReflection(reflectVector, positionWS, brdfData.perceptualRoughness, 1.0h, normalizedScreenSpaceUV, useEnvironmentReflections)
        * tlg_ReflectionScale; // Texel Linked GI

    URP_LIGHT_ACCUM3 color = EnvironmentBRDF(brdfData, indirectDiffuse, indirectSpecular, fresnelTerm);

    if (IsOnlyAOLightingFeatureEnabled())
    {
        color = half3(1,1,1); // "Base white" for AO debug lighting mode
    }

    if (useClearCoat)
    {
        half3 coatIndirectSpecular = GlossyEnvironmentReflection(reflectVector, positionWS, brdfDataClearCoat.perceptualRoughness, 1.0h, normalizedScreenSpaceUV, useEnvironmentReflections)
            * tlg_ReflectionScale; // Texel Linked GI
        // TODO: "grazing term" causes problems on full roughness
        half3 coatColor = EnvironmentBRDFClearCoat(brdfDataClearCoat, clearCoatMask, coatIndirectSpecular, fresnelTerm);

        // Blend with base layer using khronos glTF recommended way using NoV
        // Smooth surface & "ambiguous" lighting
        // NOTE: fresnelTerm (above) is pow4 instead of pow5, but should be ok as blend weight.
        half coatFresnel = kDielectricSpec.x + kDielectricSpec.a * fresnelTerm;
        color = color * (1.0 - coatFresnel * clearCoatMask) + coatColor;
    }
    return color * occlusion;
}

// Every later eleven-argument call goes to the copy above: UniversalFragmentPBR's in Lighting.hlsl (included next, so
// its body is compiled with this macro) and LitGBufferPass's own.
#define GlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, \
        viewDirectionWS, normalizedScreenSpaceUV, useClearCoat, useEnvironmentReflections) \
    TexelLinkedGiGlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, \
        viewDirectionWS, normalizedScreenSpaceUV, useClearCoat, useEnvironmentReflections)

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

#endif

#endif
