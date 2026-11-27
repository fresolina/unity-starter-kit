#ifndef TRACED_SURFACE_GI_LIT_INCLUDED
#define TRACED_SURFACE_GI_LIT_INCLUDED

// Feeds the traced light texture to URP Lit's own pass code, for Traced Surface GI/Lit.
//
// Include it after LitInput.hlsl and before LitForwardPass.hlsl or LitGBufferPass.hlsl. Under _TRACED_SURFACE_GI the
// pass defines LIGHTMAP_ON, so URP's Varyings carry the mesh's UV1 to the fragment shader; this file points URP's two
// lightmap macros at the light texture instead of Unity's lightmaps:
//   - OUTPUT_LIGHTMAP_UV, in the vertex shader, passes UV1 on as it is: a texel receiver's UV1 comes from the volume's
//     additional vertex stream, already placed in the light texture's atlas (docs/design.md, Atlas);
//   - SAMPLE_GI, in the fragment shader, samples the light texture there: the indirect light the surface receives.
// A probe reader (user value 2 + its index: a renderer with this shader that is not a texel receiver, a small or moving
// object) takes its light from the probes around it, as SH L1 at the pixel's normal, from _TracedGiReaderSH. Any other
// renderer (user value 0, the default) keeps URP's ambient probe: its UV1, if it has one, means nothing in the atlas.
//
// And it scales Lit's environment reflection by the traced light (docs/design.md, Reflections): URP reflects the
// reflection probes, by default the sky's, which nothing occludes, so without it every smooth surface in a closed room
// mirrors the bright sky, most at grazing angles where the Fresnel term is large.

#if defined(_TRACED_SURFACE_GI)

// Contact occlusion on the direct light (the volume's Occlusion On Direct Light, as URP's SSAO darkens direct light by its
// Direct Lighting Strength): URP's lights take their shadow terms from MainLightShadow and AdditionalLightShadow, so
// those are wrapped to multiply in tg_DirectOcclusion, which TracedGiIrradiance sets before the lights are evaluated.
// Shadows.hlsl is included first, the wrappers call the originals, and the names are redirected before
// GlobalIllumination.hlsl includes RealtimeLights.hlsl, whose GetMainLight and GetAdditionalLight call them. Forward and
// Forward+ only: deferred lighting evaluates the lights in a pass of its own.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

static half tg_DirectOcclusion = 1.0h;

half TracedGiMainLightShadow(float4 shadowCoord, float3 positionWS, half4 shadowMask, half4 occlusionProbeChannels) {
    return MainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels) * tg_DirectOcclusion;
}

half TracedGiAdditionalLightShadow(int lightIndex, float3 positionWS, half3 lightDirection, half4 shadowMask, half4 occlusionProbeChannels) {
    return AdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels) * tg_DirectOcclusion;
}

#define MainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels) \
    TracedGiMainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels)
#define AdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels) \
    TracedGiAdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels)

// Lighting.hlsl's own first includes, so that SAMPLE_GI and GlobalIllumination can be redirected before Lighting.hlsl's
// UniversalFragmentPBR uses them. OUTPUT_LIGHTMAP_UV is Lighting.hlsl's own, redefined after it.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/BRDF.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Debug/Debugging3D.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GlobalIllumination.hlsl"

TEXTURE2D(_TracedGiLight);
// Contact occlusion (docs/design.md, Contact occlusion), sparse: per light texture pixel an index word (its block's slot,
// and how a padding pixel stretches its texel's block), and blocks of 4 x 4 bytes, a row to a word. _TracedGiAoWidth is
// the light texture's width, or 0 when it is off.
StructuredBuffer<uint> _TracedGiAoIndex;
StructuredBuffer<uint> _TracedGiAoBlocks;
uint _TracedGiAoWidth;
uint _TracedGiAoHeight;
// The power the occlusion is raised to (the volume's Occlusion Strength), and how much of it darkens the direct light.
half _TracedGiAoStrength;
half _TracedGiAoDirect;

#define TRACED_GI_AO_SIDE 4

// One value, at a point of the finer grid (4 to a light texture pixel), clamped to the texture.
half TracedGiAoAt(int2 at) {
    uint2 grid = (uint2)clamp(at, 0, int2(_TracedGiAoWidth, _TracedGiAoHeight) * TRACED_GI_AO_SIDE - 1);
    uint2 pixel = grid / TRACED_GI_AO_SIDE;
    uint2 local = grid % TRACED_GI_AO_SIDE;
    uint entry = _TracedGiAoIndex[pixel.y * _TracedGiAoWidth + pixel.x];
    uint2 stretch = uint2((entry >> 28) & 3u, entry >> 30);
    local = stretch == 1u ? 0u : stretch == 2u ? TRACED_GI_AO_SIDE - 1u : local;
    uint row = _TracedGiAoBlocks[(entry & 0x0FFFFFFFu) * TRACED_GI_AO_SIDE + local.y];
    return ((row >> (local.x * 8u)) & 0xFFu) * (1.0h / 255.0h);
}

// The contact occlusion at a light texture UV, filtered bilinearly by hand: the blocks lie apart in their buffer.
half TracedGiAo(float2 lightUV) {
    if (_TracedGiAoWidth == 0u) {
        return 1.0h;
    }
    float2 at = lightUV * float2(_TracedGiAoWidth, _TracedGiAoHeight) * TRACED_GI_AO_SIDE - 0.5;
    int2 base = (int2)floor(at);
    half2 f = (half2)(at - base);
    half a = lerp(TracedGiAoAt(base), TracedGiAoAt(base + int2(1, 0)), f.x);
    half b = lerp(TracedGiAoAt(base + int2(0, 1)), TracedGiAoAt(base + int2(1, 1)), f.x);
    return pow(max(lerp(a, b, f.y), 1e-3h), _TracedGiAoStrength);
}
// Per probe reader, three float4: per colour, SH L1 (xyz) and L0 (w), convolved: the light a surface facing n receives is
// w + xyz . n, in the units URP multiplies by albedo.
StructuredBuffer<float4> _TracedGiReaderSH;
uint _TracedGiReaderCount;

// Per colour, the traced light at this pixel against the reflection probes' own light from the same direction: set by
// TracedGiIrradiance, applied to the environment reflection by TracedGiGlobalIllumination. The reflection keeps its
// detail and takes the colour and brightness of the light that reaches the surface: dark in a closed room, warm by a fire.
// One number per colour, so a sky's blue is not laid over every smooth surface lit by a lamp.
static half3 tg_ReflectionScale = 1.0h;

// UV1 in the light texture, or (-1, -1) for a renderer that is not a texel receiver (Renderer.SetShaderUserValue).
float2 TracedGiLightUV(float2 uv1) {
    return unity_RendererUserValue == 1u ? uv1 : float2(-1.0, -1.0);
}

// The light the reflection probes hold from a direction, as diffuse light: their blurriest mip there, without screen
// space reflections. In the same units as the traced light: under a uniform sky of radiance L both read L.
half3 TracedGiProbeLight(half3 direction, float3 positionWS, float2 normalizedScreenSpaceUV) {
#if defined(_ENVIRONMENTREFLECTIONS_OFF)
    return _GlossyEnvironmentColor.rgb;
#else
    if (_REFLECTION_PROBE_BLENDING) {
        return CalculateIrradianceFromReflectionProbes(direction, positionWS, 1.0h, normalizedScreenSpaceUV);
    }
    return GlossyEnvironmentReflection(direction, 1.0h, 1.0h);
#endif
}

// A probe reader's light from its SH, for a direction.
half3 TracedGiReaderLight(uint reader, half3 direction) {
    float4 r = _TracedGiReaderSH[reader * 3u];
    float4 g = _TracedGiReaderSH[reader * 3u + 1u];
    float4 b = _TracedGiReaderSH[reader * 3u + 2u];
    return max(0.0, half3(r.w + dot(r.xyz, direction), g.w + dot(g.xyz, direction), b.w + dot(b.xyz, direction)));
}

// The indirect light at a pixel: the light texture at its UV, a probe reader's light, or URP's ambient probe. Also sets
// tg_ReflectionScale: a texel receiver compares its light with the probes' at its normal, the only direction the light
// texture holds; a probe reader, along its reflection.
half3 TracedGiIrradiance(float2 lightUV, half3 normalWS, float3 positionWS, half3 viewDirectionWS, float2 normalizedScreenSpaceUV) {
    tg_ReflectionScale = 1.0h;
    tg_DirectOcclusion = 1.0h;
    half3 light;
    half3 compared;
    half3 direction = normalWS;
    if (lightUV.x >= 0.0) {
        // Darkened where surfaces meet, finer than the texels; the reflection with it (compared), and the direct light by
        // its share.
        half occlusion = TracedGiAo(lightUV);
        tg_DirectOcclusion = lerp(1.0h, occlusion, _TracedGiAoDirect);
        light = SAMPLE_TEXTURE2D_LOD(_TracedGiLight, sampler_LinearClamp, lightUV, 0).rgb * occlusion;
        compared = light;
    } else {
        uint reader = unity_RendererUserValue - 2u;
        if (unity_RendererUserValue < 2u || reader >= _TracedGiReaderCount) {
            return EvaluateAmbientProbe(normalWS);
        }
        light = TracedGiReaderLight(reader, normalWS);
        direction = reflect(-viewDirectionWS, normalWS);
        compared = TracedGiReaderLight(reader, direction);
    }
    // Capped where the probes are nearly black from that direction, so the ratio cannot run away.
    tg_ReflectionScale = min(compared / max(TracedGiProbeLight(direction, positionWS, normalizedScreenSpaceUV), 1e-3h), 64.0h);
    return light;
}

// URP's macro passes no world position or view direction, so this reads them from the InputData that Lit's forward and
// GBuffer passes have filled in by then (InitializeBakedGIData's `inputData`).
#undef SAMPLE_GI
#define SAMPLE_GI(staticLmName, shName, normalWSName) TracedGiIrradiance(staticLmName, normalWSName, \
    inputData.positionWS, inputData.viewDirectionWS, inputData.normalizedScreenSpaceUV)

// URP's nine-argument GlobalIllumination (GlobalIllumination.hlsl, URP 17.6) with one change, marked Traced Surface GI:
// the environment reflection is scaled by tg_ReflectionScale. The diffuse light and the occlusion are URP's own. Redo the
// copy on a URP upgrade.
half3 TracedGiGlobalIllumination(BRDFData brdfData, BRDFData brdfDataClearCoat, float clearCoatMask,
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
        * tg_ReflectionScale; // Traced Surface GI

    half3 color = EnvironmentBRDF(brdfData, indirectDiffuse, indirectSpecular, fresnelTerm);

    if (IsOnlyAOLightingFeatureEnabled())
    {
        color = half3(1,1,1); // "Base white" for AO debug lighting mode
    }

#if defined(_CLEARCOAT) || defined(_CLEARCOATMAP)
    half3 coatIndirectSpecular = GlossyEnvironmentReflection(reflectVector, positionWS, brdfDataClearCoat.perceptualRoughness, 1.0h, normalizedScreenSpaceUV)
        * tg_ReflectionScale; // Traced Surface GI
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

// Every later nine-argument call goes to the copy above: UniversalFragmentPBR's in Lighting.hlsl (included next, so its
// body is compiled with this macro) and LitGBufferPass's own. URP's functions above were compiled before it.
#define GlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, \
        viewDirectionWS, normalizedScreenSpaceUV) \
    TracedGiGlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, \
        viewDirectionWS, normalizedScreenSpaceUV)

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

#undef OUTPUT_LIGHTMAP_UV
#define OUTPUT_LIGHTMAP_UV(lightmapUV, lightmapScaleOffset, OUT) OUT.xy = TracedGiLightUV(lightmapUV.xy);

#endif

#endif
