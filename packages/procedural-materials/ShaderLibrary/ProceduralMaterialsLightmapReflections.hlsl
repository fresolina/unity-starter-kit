#ifndef PROCEDURAL_MATERIALS_LIGHTMAP_REFLECTIONS_INCLUDED
#define PROCEDURAL_MATERIALS_LIGHTMAP_REFLECTIONS_INCLUDED

// Reflections of a surface with a lightmap, held to the light the lightmap says it receives. URP reflects the reflection probes, by
// default the sky's, which nothing occludes: in a closed room every surface would mirror the bright sky, a hundred times brighter than
// the room itself. The same rule as Texel Linked GI's Reflections Follow Light. Included by ProceduralMaterialsLitSetup.hlsl after LitInput.hlsl.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/BRDF.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GlobalIllumination.hlsl"

// The light received against what the reflection probes hold from the same direction, as diffuse light: their blurriest mip there.
half3 DtReflectionScale(half3 received, float3 positionWS, half3 normalWS, float2 normalizedScreenSpaceUV) {
#if defined(_ENVIRONMENTREFLECTIONS_OFF)
    half3 probes = _GlossyEnvironmentColor.rgb;
#else
    half3 probes = _REFLECTION_PROBE_BLENDING
        ? CalculateIrradianceFromReflectionProbes(normalWS, positionWS, 1.0h, normalizedScreenSpaceUV)
        : GlossyEnvironmentReflection(normalWS, 1.0h, 1.0h, true);
#endif
    return min(received / max(probes, 1e-3h), 1.0h);
}

// And no brighter than the surface can reflect of that light: a probe's blurred mips mix in what lies behind the surface, and a GGX lobe
// gathers at most 1 / (a^2 (4 - 3a)) times the mean.
half3 DtLimitReflection(half3 reflection, half3 received, half roughness) {
    float a = max((float)roughness, 0.01);
    return (half3)min((float3)reflection, (float3)received / (a * a * (4.0 - 3.0 * a)));
}

// URP's eleven-argument GlobalIllumination (GlobalIllumination.hlsl, URP 17.7), changed where marked Procedural Materials. Redo the
// copy on a URP upgrade.
URP_LIGHT_ACCUM3 DtGlobalIllumination(BRDFData brdfData, BRDFData brdfDataClearCoat, float clearCoatMask,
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
    half3 reflectionScale = DtReflectionScale((half3)bakedGI, positionWS, normalWS, normalizedScreenSpaceUV); // Procedural Materials
    half3 indirectSpecular = GlossyEnvironmentReflection(reflectVector, positionWS, brdfData.perceptualRoughness, 1.0h, normalizedScreenSpaceUV, useEnvironmentReflections)
        * reflectionScale; // Procedural Materials
    indirectSpecular = DtLimitReflection(indirectSpecular, (half3)bakedGI, brdfData.roughness); // Procedural Materials

    URP_LIGHT_ACCUM3 color = EnvironmentBRDF(brdfData, indirectDiffuse, indirectSpecular, fresnelTerm);

    if (IsOnlyAOLightingFeatureEnabled())
    {
        color = half3(1,1,1); // "Base white" for AO debug lighting mode
    }

    if (useClearCoat)
    {
        half3 coatIndirectSpecular = GlossyEnvironmentReflection(reflectVector, positionWS, brdfDataClearCoat.perceptualRoughness, 1.0h, normalizedScreenSpaceUV, useEnvironmentReflections)
            * reflectionScale; // Procedural Materials
        coatIndirectSpecular = DtLimitReflection(coatIndirectSpecular, (half3)bakedGI, brdfDataClearCoat.roughness); // Procedural Materials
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

// Every later eleven-argument call goes to the copy above: UniversalFragmentPBR's in Lighting.hlsl, included next.
#define GlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, \
        viewDirectionWS, normalizedScreenSpaceUV, useClearCoat, useEnvironmentReflections) \
    DtGlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, \
        viewDirectionWS, normalizedScreenSpaceUV, useClearCoat, useEnvironmentReflections)

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

#endif
