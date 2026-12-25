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
// A renderer without a rect takes the light of the probes of the room it stands in, and on the sides that face an opening near it that from beyond, when its
// index is past the rects' (TexelLinkedGiReaders.cs); with index 0, or none set, it keeps URP's ambient probe.
//
// And contact occlusion (Docs/texel-linked-realtime-gi/design.md, Ambient occlusion), finer than the texels, read in
// InitializeBakedGI too:
//   - on the indirect light and its reflection, through URP's CreateAmbientOcclusionFactor, wrapped to multiply it into the
//     surface's occlusion, lightened on bright surfaces by the GTAO paper's fit to multiple bounces; URP then takes the
//     smaller of that and its screen space occlusion, so a corner is not darkened twice;
//   - on the direct light by the volume's Occlusion On Direct Light, through wrappers of MainLightShadow and
//     AdditionalLightShadow, as Baked GI's copy does. Shadows.hlsl is included first, the wrappers call the originals, and
//     the names are redirected before RealtimeLights.hlsl (included by GlobalIllumination.hlsl below), whose GetMainLight
//     and GetAdditionalLight call them.
// Forward and Forward+ only: deferred lighting evaluates the lights in a pass of its own.

#if defined(_TEXEL_LINKED_GI)

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

// The contact occlusion at this pixel, and its share on the direct light: set by InitializeBakedGI; 1 for a renderer without
// a rect (a probe reader) or with contact occlusion off.
static half tlg_Ao = 1.0h;
static half tlg_DirectOcclusion = 1.0h;

half TexelLinkedGiMainLightShadow(float4 shadowCoord, float3 positionWS, half4 shadowMask, half4 occlusionProbeChannels,
    bool receiveShadows, bool isSurfaceTypeTransparent) {
    return MainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels, receiveShadows, isSurfaceTypeTransparent)
        * tlg_DirectOcclusion;
}

half TexelLinkedGiAdditionalLightShadow(int lightIndex, float3 positionWS, half3 lightDirection, half4 shadowMask,
    half4 occlusionProbeChannels, bool receiveShadows) {
    return AdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels, receiveShadows)
        * tlg_DirectOcclusion;
}

#define MainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels, receiveShadows, isSurfaceTypeTransparent) \
    TexelLinkedGiMainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels, receiveShadows, isSurfaceTypeTransparent)
#define AdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels, receiveShadows) \
    TexelLinkedGiAdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels, receiveShadows)

// GlobalIllumination.hlsl defines the functions replaced here (the lightmap UV's by Lightmaps.hlsl); it is included here, before
// Lighting.hlsl below and the pass (include guards keep it to once), so that their calls can be redirected.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/BRDF.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GlobalIllumination.hlsl"

// Per renderer index: UV1's scale (xy) and offset (zw) into the light texture. Index 0 has none (zero scale).
StructuredBuffer<float4> _TexelLinkedGiRects;
uint _TexelLinkedGiRectCount;
uint _TexelLinkedGiReflectionsFollowLight;
// Per probe reader, nine vectors: the light of its room and that beyond the openings near it, three each, one a colour: which way it comes from (xyz), its
// average (w); how much of a surface's view the openings to its left and those to its right fill, for one facing n: dot(xyz, n) + w; and outdoors, how much of URP's ambient
// light comes on top of the first (x), and by how much of itself the light beyond is brighter to the right than on average, and darker to the left, for each colour (yzw).
StructuredBuffer<float4> _TexelLinkedGiReaders;
#define TEXEL_LINKED_GI_READER_VECTORS 9u // TexelLinkedGiRuntime.ReaderVectors
uint _TexelLinkedGiReaderCount;
TEXTURE2D(_TexelLinkedGiLight);

// Contact occlusion in pages (TexelLinkedGiOcclusion.cs): per block of 8 x 8 light texture pixels, its page + 1 in
// _TexelLinkedGiAo, or 0: open. A page holds 4 x 4 values a pixel and one around them, 34 a side.
#define TEXEL_LINKED_GI_AO_BLOCK 8.0
#define TEXEL_LINKED_GI_AO_SIDE 4.0
#define TEXEL_LINKED_GI_AO_PAGE 34.0
TEXTURE2D(_TexelLinkedGiAo);
StructuredBuffer<uint> _TexelLinkedGiAoTable;
float4 _TexelLinkedGiAoSize; // the light texture's size, and one over the pages' texture's
uint _TexelLinkedGiAoBlocksWide;
uint _TexelLinkedGiAoPagesWide;
uint _TexelLinkedGiAoOn;
// The power the occlusion is raised to (the volume's Occlusion Strength), and how much of it darkens the direct light.
half _TexelLinkedGiAoStrength;
half _TexelLinkedGiAoDirect;

// The contact occlusion at a light texture UV: 1 open, 0 shut.
half TexelLinkedGiAo(float2 lightUV) {
    if (_TexelLinkedGiAoOn == 0u || lightUV.x < 0.0) {
        return 1.0h;
    }
    float2 pixel = lightUV * _TexelLinkedGiAoSize.xy;
    float2 block = floor(clamp(pixel, 0.0, _TexelLinkedGiAoSize.xy - 0.5) / TEXEL_LINKED_GI_AO_BLOCK);
    uint page = _TexelLinkedGiAoTable[(uint)block.y * _TexelLinkedGiAoBlocksWide + (uint)block.x];
    if (page == 0u) {
        return 1.0h;
    }
    page -= 1u;
    float2 origin = float2(page % _TexelLinkedGiAoPagesWide, page / _TexelLinkedGiAoPagesWide) * TEXEL_LINKED_GI_AO_PAGE;
    float2 at = (origin + 1.0 + (pixel - block * TEXEL_LINKED_GI_AO_BLOCK) * TEXEL_LINKED_GI_AO_SIDE) * _TexelLinkedGiAoSize.zw;
    half ao = SAMPLE_TEXTURE2D_LOD(_TexelLinkedGiAo, sampler_LinearClamp, at, 0).r;
    return pow(max(ao, 1e-3h), _TexelLinkedGiAoStrength);
}

// Occlusion lightened by the light a bright surface bounces back out of its own corner: the GTAO paper's fit to multiple
// bounces (Jimenez and others, Practical Realtime Strategies for Accurate Indirect Occlusion, 2016), per colour.
half3 TexelLinkedGiMultiBounce(half ao, half3 albedo) {
    half3 a = 2.0404h * albedo - 0.3324h;
    half3 b = -4.7951h * albedo + 0.6417h;
    half3 c = 2.7552h * albedo + 0.6903h;
    return max((half3)ao, ((ao * a + b) * ao + c) * ao);
}

// UV1 placed in the renderer's rect of the light texture, or (-1, -1) for a renderer without one.
float2 TexelLinkedGiLightUV(float2 uv1) {
    uint index = unity_RendererUserValue;
    float4 rect = index < _TexelLinkedGiRectCount ? _TexelLinkedGiRects[index] : float4(0.0, 0.0, 0.0, 0.0);
    return rect.x > 0.0 ? uv1 * rect.xy + rect.zw : float2(-1.0, -1.0);
}

// One colour of a reader's probe at a direction. Adding the two, as SH L1 does, goes below zero facing away from light that
// comes mostly from one side, such as a window. So they are combined as Geomerics' non-linear L1 reconstruction, which keeps
// the average, is exact for light from one point and never goes below zero (Baked GI's BakedGiProbeChannel).
float TexelLinkedGiProbeChannel(float4 sh, float3 direction) {
    float average = max(sh.w, 0.0);
    float3 towards = 0.5 * sh.xyz;
    float reach = length(towards);
    float focus = saturate(reach / max(average, 1e-6));
    float facing = saturate(0.5 + 0.5 * dot(towards / max(reach, 1e-6), direction));
    float power = 1.0 + 2.0 * focus;
    float lowest = (1.0 - focus) / (1.0 + focus);
    return average * (lowest + (1.0 - lowest) * (power + 1.0) * pow(max(facing, 1e-5), power));
}

float3 TexelLinkedGiProbe(uint first, float3 direction) {
    return float3(TexelLinkedGiProbeChannel(_TexelLinkedGiReaders[first], direction), TexelLinkedGiProbeChannel(_TexelLinkedGiReaders[first + 1u], direction),
        TexelLinkedGiProbeChannel(_TexelLinkedGiReaders[first + 2u], direction));
}

// A probe reader's light on a surface facing a direction: its room's, and in place of it, by how much of the surface's view the openings fill, that from beyond.
half3 TexelLinkedGiReaderLight(uint reader, float3 direction) {
    uint first = reader * TEXEL_LINKED_GI_READER_VECTORS;
    float4 left = _TexelLinkedGiReaders[first + 6u], right = _TexelLinkedGiReaders[first + 7u], more = _TexelLinkedGiReaders[first + 8u];
    float toLeft = max(dot(left.xyz, direction) + left.w, 0.0), toRight = max(dot(right.xyz, direction) + right.w, 0.0), beyond = toLeft + toRight;
    float3 light = TexelLinkedGiProbe(first, direction);
    // Away from the openings an object outdoors ends with what it has without a light of its own, so that nothing shows as it loses it.
    UNITY_BRANCH
    if (more.x > 0.0) {
        light += more.x * EvaluateAmbientProbe((half3)direction);
    }
    UNITY_BRANCH
    if (beyond > 0.0) {
        light = light * max(1.0 - beyond, 0.0) + TexelLinkedGiProbe(first + 3u, direction) * (beyond + (toRight - toLeft) * more.yzw) / max(beyond, 1.0);
    }
    return (half3)light;
}

// For a renderer of a door's leaf (TexelLinkedGiDoors.cs), the plane through the leaf's middle in the world, its normal a unit long; 0 for any other.
float4 _TexelLinkedGiLeaf;
// And the light on what faces along the leaf (rgb), as its edges do, by how far it has come out of its wall (a, 0 to 1).
float4 _TexelLinkedGiLeafEdges;

// The indirect light at a pixel: the light texture at its UV, or for a renderer without a rect that of the probes near it, or outdoors, away from any opening, URP's
// ambient probe.
half3 TexelLinkedGiIrradiance(float2 lightUV, half3 normalWS, float3 positionWS) {
    half3 light;
    uint index = unity_RendererUserValue;
    if (lightUV.x >= 0.0) {
        light = SAMPLE_TEXTURE2D_LOD(_TexelLinkedGiLight, sampler_LinearClamp, lightUV, 0).rgb;
    } else if (index >= _TexelLinkedGiRectCount && index - _TexelLinkedGiRectCount < _TexelLinkedGiReaderCount) {
        light = TexelLinkedGiReaderLight(index - _TexelLinkedGiRectCount, normalWS);
    } else if (any(_TexelLinkedGiLeaf.xyz != 0.0)) {
        // A leaf's probe holds the light on its two sides, which may be a cellar's and the day's. A point takes that of its own side of the
        // leaf, however it is tilted: by its normal, the slopes of the gaps between boards would take much of the day's light into the
        // cellar. Only what faces along the leaf takes the edges', once the leaf stands in a room.
        half3 leaf = (half3)_TexelLinkedGiLeaf.xyz;
        float side = dot(_TexelLinkedGiLeaf.xyz, positionWS) + _TexelLinkedGiLeaf.w;
        half along = 1.0h - saturate((abs(dot(normalWS, leaf)) - 0.1h) / 0.3h);
        light = lerp(EvaluateAmbientProbe(side < 0.0 ? -leaf : leaf), (half3)_TexelLinkedGiLeafEdges.rgb, along * (half)_TexelLinkedGiLeafEdges.a);
    } else {
        light = EvaluateAmbientProbe(normalWS);
    }
    return light;
}

// How strong the environment reflection is at this pixel: the light it receives against the reflection probes' own from the
// same direction. URP reflects the probes, by default the sky's, which nothing occludes: without this every smooth surface
// in a closed room mirrors the bright sky, most at grazing angles. Set by InitializeBakedGI; 1 with the volume's Reflections
// Follow Light off.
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
    bakedGI = TexelLinkedGiIrradiance(giParams.staticLightmapUV, giParams.normalWS, giParams.positionWS);
    shadowMask = SampleShadowMask(giParams.staticLightmapUV);
    tlg_Ao = TexelLinkedGiAo(giParams.staticLightmapUV);
    tlg_DirectOcclusion = lerp(1.0h, tlg_Ao, _TexelLinkedGiAoDirect);
    tlg_ReflectionScale = 1.0h;
    // A renderer without texels too, an object or a door's leaf: it reflects as dimly as the light it is given.
    if (_TexelLinkedGiReflectionsFollowLight != 0u) {
        tlg_ReflectionScale = min((half3)bakedGI
            / max(TexelLinkedGiProbeLight(giParams.normalWS, giParams.positionWS, normalizedScreenSpaceUV), 1e-3h), 1.0h);
    }
}

#define InitializeBakedGI(giParams, bakedGI, shadowMask) \
    TexelLinkedGiInitializeBakedGI(giParams, inputData.normalizedScreenSpaceUV, bakedGI, shadowMask)

// In place of URP's CreateAmbientOcclusionFactor (AmbientOcclusion.hlsl, URP 17.7, included above by RealtimeLights.hlsl),
// which UniversalFragmentPBR calls: the contact occlusion multiplied into the surface's, with the multi-bounce fit by the
// surface's albedo (its mean, as URP's occlusion is one number), before URP takes the smaller of it and SSAO's.
AmbientOcclusionFactor TexelLinkedGiAoFactor(InputData inputData, SurfaceData surfaceData, bool isSurfaceTypeTransparent) {
    half3 bounced = TexelLinkedGiMultiBounce(tlg_Ao, surfaceData.albedo);
    surfaceData.occlusion *= (bounced.r + bounced.g + bounced.b) / 3.0h;
    return CreateAmbientOcclusionFactor(inputData, surfaceData, isSurfaceTypeTransparent);
}

AmbientOcclusionFactor TexelLinkedGiAoFactor(float2 normalizedScreenSpaceUV, half occlusion, bool isSurfaceTypeTransparent) {
    return CreateAmbientOcclusionFactor(normalizedScreenSpaceUV, occlusion * tlg_Ao, isSurfaceTypeTransparent);
}

#define CreateAmbientOcclusionFactor(first, second, isSurfaceTypeTransparent) TexelLinkedGiAoFactor(first, second, isSurfaceTypeTransparent)
#define TransformLightmapUV(lightmapUV, lightmapScaleOffset) TexelLinkedGiLightUV(lightmapUV)

// A reflection held to what the surface can reflect of the light it receives. A probe's blurred mips mix in what lies behind the
// surface: beside a window, the wall it is in mirrored the window itself near its corners, a thousand times brighter than anything that
// wall sees. The light received leaks nothing, and a GGX lobe can gather at most 1 / (a^2 (4 - 3a)) times its mean: the mean itself
// from a rough surface, and all but unlimited from a polished one.
half3 TexelLinkedGiLimitReflection(half3 reflection, half3 received, half roughness) {
    if (_TexelLinkedGiReflectionsFollowLight == 0u) {
        return reflection;
    }
    float a = max((float)roughness, 0.01);
    return (half3)min((float3)reflection, (float3)received / (a * a * (4.0 - 3.0 * a)));
}

// URP's eleven-argument GlobalIllumination (GlobalIllumination.hlsl, URP 17.7) with one change, marked Texel
// Linked GI: the environment reflection is scaled by tlg_ReflectionScale and limited by the light received. Redo the copy on a URP upgrade.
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
    indirectSpecular = TexelLinkedGiLimitReflection(indirectSpecular, (half3)bakedGI, brdfData.roughness); // Texel Linked GI

    URP_LIGHT_ACCUM3 color = EnvironmentBRDF(brdfData, indirectDiffuse, indirectSpecular, fresnelTerm);

    if (IsOnlyAOLightingFeatureEnabled())
    {
        color = half3(1,1,1); // "Base white" for AO debug lighting mode
    }

    if (useClearCoat)
    {
        half3 coatIndirectSpecular = GlossyEnvironmentReflection(reflectVector, positionWS, brdfDataClearCoat.perceptualRoughness, 1.0h, normalizedScreenSpaceUV, useEnvironmentReflections)
            * tlg_ReflectionScale; // Texel Linked GI
        coatIndirectSpecular = TexelLinkedGiLimitReflection(coatIndirectSpecular, (half3)bakedGI, brdfDataClearCoat.roughness); // Texel Linked GI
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
