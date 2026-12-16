#ifndef BAKED_GI_LIT_INCLUDED
#define BAKED_GI_LIT_INCLUDED

// Feeds the baked light texture to URP Lit's own pass code, for Baked GI/Lit.
//
// Include it after LitInput.hlsl and before LitForwardPass.hlsl or LitGBufferPass.hlsl. Under _BAKED_GI the pass turns on
// LIGHTMAP_ON, so URP's Varyings carry the mesh's UV1 to the fragment shader; this file points URP's two lightmap functions
// at the light texture instead of Unity's lightmaps:
//   - TransformLightmapUV, in the vertex shader, passes UV1 on as it is: a texel receiver's UV1 comes from the volume's
//     additional vertex stream, already placed in the light texture's atlas (Docs/baked-gi/design.md, Atlas);
//   - InitializeBakedGI, in the fragment shader, samples the light texture there: the indirect light the surface receives.
// A probe reader (user value 2 + the index of its room: a renderer with this shader that is not a texel receiver, a small or
// moving object) takes its light from its room's probe, as SH L1 at the pixel's normal (BakedGiProbeChannel), from _BakedGiRoomProbes. Any other
// renderer (user value 0, the default) keeps URP's ambient probe: its UV1, if it has one, means nothing in the atlas.
//
// And it scales Lit's environment reflection by the baked light (Docs/baked-gi/design.md, Reflections): URP reflects the
// reflection probes, by default the sky's, which nothing occludes, so without it every smooth surface in a closed room
// mirrors the bright sky, most at grazing angles where the Fresnel term is large.

// URP's lights take their shadow terms from MainLightShadow and AdditionalLightShadow, so those are wrapped to multiply
// in two terms of this package's own. Shadows.hlsl is included first, the wrappers call the originals, and the names
// are redirected before RealtimeLights.hlsl (included by GlobalIllumination.hlsl below, or by the pass's Lighting.hlsl
// without _BAKED_GI), whose GetMainLight and GetAdditionalLight call them. Forward and Forward+ only: deferred
// lighting evaluates the lights in a pass of its own.
//   - Contact occlusion on the direct light (the volume's Occlusion On Direct Light, as URP's SSAO darkens direct light
//     by its Direct Lighting Strength): bg_DirectOcclusion, which BakedGiIrradiance sets before the lights are
//     evaluated, under _BAKED_GI only.
//   - The geometric gate (Docs/baked-gi/design.md, Reading the light): no direct light on a surface whose geometry faces away
//     from the light. The shadow caster pass draws back faces, so such a surface is its own object's far side: it
//     compares against itself in the shadow map and reads as unshadowed. Its N.L hides that, until a normal map tilts
//     some of its texels toward the light and they light up, in patches shaped by the shadow map. The gate takes the
//     interpolated vertex normal, which knows nothing of the normal map, and fades over the lit side (N.L from 0 to 0.1),
//     so a surface facing the light keeps every bit of its normal-mapped shading. It applies in every variant.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

static half bg_DirectOcclusion = 1.0h;

// Shadow masks (Docs/baked-gi/design.md, Shadow masks): how much of each baked point and spot lamp the pixel sees. Set by
// BakedGiIrradiance before the lights are evaluated. 0 in bg_MaskKind: no masks here (not under _BAKED_GI, or a renderer
// outside the volume), 1: a texel receiver, 2: a probe reader, which takes its room's value.
static uint bg_MaskKind = 0u;
static uint bg_MaskRoom = 0u;
// A partly open door's second room, and how far it has faded to it.
static uint bg_MaskOpenRoom = 0u;
static half bg_MaskOpen = 0.0h;
static uint4 bg_MaskLamps = 0u;
static half4 bg_Mask = 0.0h;
// Per additional light of this camera, 1 + the baked lamp it is, or 0 (BakedGiMasks).
float _BakedGiLampIds[MAX_VISIBLE_LIGHTS];
uint _BakedGiMaskOn;
TEXTURE2D(_BakedGiLampRooms);

half BakedGiLampVisibility(int lightIndex) {
    if (bg_MaskKind == 0u) {
        return 1.0h;
    }
    uint lamp = (uint)_BakedGiLampIds[lightIndex];
    if (lamp == 0u) {
        return 1.0h;
    }
    if (bg_MaskKind == 2u) {
        half visible = LOAD_TEXTURE2D_LOD(_BakedGiLampRooms, uint2(lamp - 1u, bg_MaskRoom), 0).r;
        if (bg_MaskOpen > 0.0h) {
            visible = lerp(visible, LOAD_TEXTURE2D_LOD(_BakedGiLampRooms, uint2(lamp - 1u, bg_MaskOpenRoom), 0).r, bg_MaskOpen);
        }
        return visible;
    }
    // A lamp the block does not hold is seen nowhere in it.
    return dot(bg_Mask, (half4)(bg_MaskLamps == lamp));
}

// The pixel's interpolated vertex normal, set by BakedGiLitPassFragment (BakedGiLitForwardPass.hlsl) before the
// lights are evaluated. Zero in a pass that does not set it (GBuffer), which then has no gate.
static float3 bg_GeometricNormalWS = 0.0;

// How far into the lit side, in N.L, the direct light fades in. None of it on the dark side: a normal map's bevels face the
// light there, and lit the mortar joints along every edge the sun reached around.
#define BAKED_GI_GATE_FADE 0.1h

half BakedGiGeometricGate(half3 lightDirection) {
    if (dot(bg_GeometricNormalWS, bg_GeometricNormalWS) == 0.0) {
        return 1.0h;
    }
    half nDotL = dot((half3)bg_GeometricNormalWS, lightDirection);
    return smoothstep(0.0h, BAKED_GI_GATE_FADE, nDotL);
}

// URP 17.7's signatures, which RealtimeLights.hlsl calls; the shorter ones are deprecated (Shadows.deprecated.hlsl).
half BakedGiMainLightShadow(float4 shadowCoord, float3 positionWS, half4 shadowMask, half4 occlusionProbeChannels,
    bool receiveShadows, bool isSurfaceTypeTransparent) {
    return MainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels, receiveShadows, isSurfaceTypeTransparent)
        * bg_DirectOcclusion * BakedGiGeometricGate((half3)_MainLightPosition.xyz);
}

// lightDirection points from the surface to the light (RealtimeLights.hlsl, GetAdditionalPerObjectLight).
half BakedGiAdditionalLightShadow(int lightIndex, float3 positionWS, half3 lightDirection, half4 shadowMask,
    half4 occlusionProbeChannels, bool receiveShadows) {
    return AdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels, receiveShadows)
        * bg_DirectOcclusion * BakedGiGeometricGate(lightDirection) * BakedGiLampVisibility(lightIndex);
}

#define MainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels, receiveShadows, isSurfaceTypeTransparent) \
    BakedGiMainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels, receiveShadows, isSurfaceTypeTransparent)
#define AdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels, receiveShadows) \
    BakedGiAdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels, receiveShadows)

#if defined(_BAKED_GI)

// Lighting.hlsl's own first includes, so that GlobalIllumination can be redirected before Lighting.hlsl's
// UniversalFragmentPBR uses it. GlobalIllumination.hlsl also defines TransformLightmapUV and InitializeBakedGI (by
// Lightmaps.hlsl), which the pass calls.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/BRDF.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Debug/Debugging3D.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GlobalIllumination.hlsl"

// The composed light (the baked layers times their lights' colours, see BakedGiVolume), one bilinear fetch per pixel.
TEXTURE2D(_BakedGiLight);
// Contact occlusion (Docs/baked-gi/design.md, Contact occlusion): R8, 4 x 4 texels to a light texture pixel, so the hardware
// filters it in one fetch. _BakedGiAoOn is 0 when it is off.
TEXTURE2D(_BakedGiAo);
uint _BakedGiAoOn;
// The occlusion in pages (BakedGiVolume.CreateOcclusionPages), per block of the light texture its page plus
// one in _BakedGiAo, or 0: open. A page is 34 texels a side.
uint _BakedGiAoPaged;
StructuredBuffer<uint> _BakedGiAoPages;
float4 _BakedGiAoSize; // the light texture's size, and one over the pages' texture's
uint _BakedGiAoBlocksWide;
uint _BakedGiAoPagesWide;
// The power the occlusion is raised to (the volume's Occlusion Strength), and how much of it darkens the direct light.
half _BakedGiAoStrength;
half _BakedGiAoDirect;
// 1 to scale the reflections to the baked light (the volume's Reflections Follow Light), 0 to leave them as the probes'.
uint _BakedGiReflectionsFollowLight;
// The rooms' probes, three float4 each: per colour, SH L1 (xyz) and L0 (w), convolved: the light a surface facing n
// receives is w + xyz . n, in the units URP multiplies by albedo. The last room is the exterior.
// A texture, three texels a room, so that a volume has as many rooms as its building.
TEXTURE2D_FLOAT(_BakedGiRoomProbes);
uint _BakedGiRoomCount;

// The shadow masks: per block of the light texture its lamps (16 bits each), its tile (0: none) and without one each
// lamp's visibility (a byte each); and the tiles.
StructuredBuffer<uint4> _BakedGiMaskBlocks;
uint _BakedGiMaskBlocksWide;
TEXTURE2D(_BakedGiMask);
float4 _BakedGiMaskSize; // the light texture's size, and one over the tiles'
uint _BakedGiMaskTilesWide;

// As BakedGiBake: BlockSide, MaskScale and MaskTileSide.
#define BAKED_GI_BLOCK 8.0
#define BAKED_GI_MASK_SCALE 4.0
#define BAKED_GI_MASK_TILE 34u

void BakedGiReadMask(float2 lightUV) {
    float2 pixel = lightUV * _BakedGiMaskSize.xy;
    float2 block = floor(pixel / BAKED_GI_BLOCK);
    uint4 entry = _BakedGiMaskBlocks[(uint)block.y * _BakedGiMaskBlocksWide + (uint)block.x];
    bg_MaskKind = 1u;
    bg_MaskLamps = uint4(entry.x & 0xFFFFu, entry.x >> 16, entry.y & 0xFFFFu, entry.y >> 16);
    if (entry.z == 0u) {
        bg_Mask = half4(entry.w & 255u, (entry.w >> 8) & 255u, (entry.w >> 16) & 255u, entry.w >> 24) / 255.0h;
        return;
    }
    uint tile = entry.z - 1u;
    float2 origin = float2(tile % _BakedGiMaskTilesWide, tile / _BakedGiMaskTilesWide) * BAKED_GI_MASK_TILE;
    float2 texel = origin + 1.0 + (pixel - block * BAKED_GI_BLOCK) * BAKED_GI_MASK_SCALE;
    bg_Mask = SAMPLE_TEXTURE2D_LOD(_BakedGiMask, sampler_LinearClamp, texel * _BakedGiMaskSize.zw, 0);
}

// Per colour, the baked light at this pixel against the reflection probes' own light from the same direction: set by
// BakedGiIrradiance, applied to the environment reflection by BakedGiGlobalIllumination. The reflection keeps its
// detail and takes the colour and brightness of the light that reaches the surface: dark in a closed room, warm by a fire.
// One number per colour, so a sky's blue is not laid over every smooth surface lit by a lamp.
static half3 bg_ReflectionScale = 1.0h;

// The contact occlusion at a light texture UV.
half BakedGiAo(float2 lightUV) {
    if (_BakedGiAoOn == 0u) {
        return 1.0h;
    }
    float2 at = lightUV;
    if (_BakedGiAoPaged != 0u) {
        if (lightUV.x < 0.0) {
            return 1.0h; // not a texel receiver (BakedGiLightUV)
        }
        float2 pixel = lightUV * _BakedGiAoSize.xy;
        float2 block = floor(clamp(pixel, 0.0, _BakedGiAoSize.xy - 0.5) / 8.0);
        uint page = _BakedGiAoPages[(uint)block.y * _BakedGiAoBlocksWide + (uint)block.x];
        if (page == 0u) {
            return 1.0h;
        }
        page -= 1u;
        float2 origin = float2(page % _BakedGiAoPagesWide, page / _BakedGiAoPagesWide) * 34.0;
        at = (origin + 1.0 + (pixel - block * 8.0) * 4.0) * _BakedGiAoSize.zw;
    }
    half ao = SAMPLE_TEXTURE2D_LOD(_BakedGiAo, sampler_LinearClamp, at, 0).r;
    return pow(max(ao, 1e-3h), _BakedGiAoStrength);
}

// UV1 in the light texture, or (-1, -1) for a renderer that is not a texel receiver (Renderer.SetShaderUserValue).
float2 BakedGiLightUV(float2 uv1) {
    return unity_RendererUserValue == 1u ? uv1 : float2(-1.0, -1.0);
}

// The light the reflection probes hold from a direction, as diffuse light: their blurriest mip there, without screen
// space reflections. In the same units as the baked light: under a uniform sky of radiance L both read L.
half3 BakedGiProbeLight(half3 direction, float3 positionWS, float2 normalizedScreenSpaceUV) {
#if defined(_ENVIRONMENTREFLECTIONS_OFF)
    return _GlossyEnvironmentColor.rgb;
#else
    if (_REFLECTION_PROBE_BLENDING) {
        return CalculateIrradianceFromReflectionProbes(direction, positionWS, 1.0h, normalizedScreenSpaceUV);
    }
    return GlossyEnvironmentReflection(direction, 1.0h, 1.0h, true);
#endif
}

// The bounce of the lights that were not baked (Docs/baked-gi/design.md, Bounce of a carried light): a colour per room,
// and per block of the light texture the room of its pixels, or -1 - n for the block whose pixels' rooms are at n.
uint _BakedGiFillOn;
float4 _BakedGiFillAtlas; // the light texture's size
TEXTURE2D_FLOAT(_BakedGiRoomFill);
TEXTURE2D_FLOAT(_BakedGiBlockRooms);
TEXTURE2D_FLOAT(_BakedGiMixedRooms);

half3 BakedGiRoomFill(uint room) {
    return (half3)LOAD_TEXTURE2D_LOD(_BakedGiRoomFill, uint2(0u, room), 0).rgb;
}

uint BakedGiRoomOfPixel(float2 lightUV) {
    uint2 pixel = (uint2)(lightUV * _BakedGiFillAtlas.xy);
    float entry = LOAD_TEXTURE2D_LOD(_BakedGiBlockRooms, pixel / 8u, 0).r;
    if (entry >= 0.0) {
        return (uint)entry;
    }
    uint mixed = (uint)(-entry) - 1u;
    uint2 texel = uint2((mixed % 16u) * 64u + (pixel.y % 8u) * 8u + pixel.x % 8u, mixed / 16u);
    return (uint)LOAD_TEXTURE2D_LOD(_BakedGiMixedRooms, texel, 0).r;
}

// One colour of a room's probe (xyz: which way its light comes from, w: its average) at a direction. Adding the two, as SH
// L1 does, goes below zero facing away from light that comes mostly from one side, such as a window: black, where the room
// has bounced light. So they are combined as Geomerics' non-linear L1 reconstruction, which keeps the average, is exact for
// light from one point and never goes below zero.
half BakedGiProbeChannel(float4 sh, float3 direction) {
    float average = max(sh.w, 0.0);
    float3 towards = 0.5 * sh.xyz;
    float reach = length(towards);
    float focus = saturate(reach / max(average, 1e-6));
    float facing = saturate(0.5 + 0.5 * dot(towards / max(reach, 1e-6), direction));
    float power = 1.0 + 2.0 * focus;
    float lowest = (1.0 - focus) / (1.0 + focus);
    return (half)(average * (lowest + (1.0 - lowest) * (power + 1.0) * pow(max(facing, 1e-5), power)));
}

// A room's probe at a direction.
half3 BakedGiRoomLight(uint room, half3 direction) {
    return half3(BakedGiProbeChannel(LOAD_TEXTURE2D_LOD(_BakedGiRoomProbes, uint2(0u, room), 0), direction),
        BakedGiProbeChannel(LOAD_TEXTURE2D_LOD(_BakedGiRoomProbes, uint2(1u, room), 0), direction),
        BakedGiProbeChannel(LOAD_TEXTURE2D_LOD(_BakedGiRoomProbes, uint2(2u, room), 0), direction));
}

// A probe reader's light from one room: at its normal, and along its reflection for the probes' to be compared with.
void BakedGiReaderLight(uint room, half3 normalWS, half3 reflection, out half3 light, out half3 compared) {
    light = BakedGiRoomLight(room, normalWS);
    compared = BakedGiRoomLight(room, reflection);
    if (_BakedGiFillOn != 0u) {
        half3 fill = BakedGiRoomFill(room);
        light += fill;
        compared += fill;
    }
}

// From one room's light to another's by equal ratios, which the eye sees as even: mixed by equal amounts, a door between
// daylight and a cellar would stay bright until the last of its swing.
half3 BakedGiFadeLight(half3 from, half3 to, half t) {
    return (half3)exp2(lerp(log2(max((float3)from, 1e-5)), log2(max((float3)to, 1e-5)), (float)t));
}

// The indirect light at a pixel: the light texture at its UV, a probe reader's room's probe, or URP's ambient probe. Also
// sets bg_ReflectionScale: a texel receiver compares its light with the probes' at its normal, the only direction the light
// texture holds; a probe reader, along its reflection.
half3 BakedGiIrradiance(float2 lightUV, half3 normalWS, float3 positionWS, half3 viewDirectionWS, float2 normalizedScreenSpaceUV) {
    bg_ReflectionScale = 1.0h;
    bg_DirectOcclusion = 1.0h;
    bg_MaskKind = 0u;
    bool receiver = lightUV.x >= 0.0;
    // A probe reader's value: bits 0-7 2 + the room its front reads, 8-15 the room its back reads + 1 (0: one room), 16-23 the
    // yaw its front faces in 256 steps (BakedGiVolume.ReaderValue). A pixel facing the back reads the back's room.
    uint value = unity_RendererUserValue;
    uint room = (value & 0xFFu) - 2u;
    if (!receiver && ((value & 0xFFu) < 2u || room >= _BakedGiRoomCount)) {
        return EvaluateAmbientProbe(normalWS);
    }
    uint back = (value >> 8) & 0xFFu;
    // A door in a switch's doorway: bits 24-30 how open the switch is, bit 31 whether it swings into the back's room.
    uint openRoom = (value >> 31) != 0u ? back - 1u : room;
    half open = 0.0h;
    if (!receiver && back != 0u && back - 1u < _BakedGiRoomCount) {
        open = (half)((value >> 24) & 0x7Fu) / 127.0h;
        float yaw = (float)((value >> 16) & 0xFFu) * (6.2831853 / 256.0);
        float2 facing = float2(sin(yaw), cos(yaw));
        float side = dot(normalWS.xz, facing);
        if (abs(side) < 0.5) {
            // An edge face has no front or back to its normal: the side of the object's pivot it lies on says (the lock plate's
            // rim on each side of a door).
            side = dot(positionWS.xz - GetObjectToWorldMatrix()._m03_m23, facing);
        }
        if (side < 0.0) {
            room = back - 1u;
        }
        if (openRoom == room) {
            open = 0.0h;
        }
    }
    half3 light;
    half3 compared;
    half3 direction = normalWS;
    if (receiver) {
        // Darkened where surfaces meet, finer than the texels; the reflection with it (compared), and the direct light by
        // its share.
        half occlusion = BakedGiAo(lightUV);
        bg_DirectOcclusion = lerp(1.0h, occlusion, _BakedGiAoDirect);
        if (_BakedGiMaskOn != 0u) {
            BakedGiReadMask(lightUV);
        }
        light = max(SAMPLE_TEXTURE2D_LOD(_BakedGiLight, sampler_LinearClamp, lightUV, 0).rgb, 0.0);
        if (_BakedGiFillOn != 0u) {
            light += BakedGiRoomFill(BakedGiRoomOfPixel(lightUV));
        }
        light *= occlusion;
        compared = light;
    } else {
        if (_BakedGiMaskOn != 0u) {
            bg_MaskKind = 2u;
            bg_MaskRoom = room;
        }
        direction = reflect(-viewDirectionWS, normalWS);
        BakedGiReaderLight(room, normalWS, direction, light, compared);
        // Partly open (BakedGiVolume.TryDoorwayValue): faded to the room the door swings into, its lamps' visibility too.
        if (open > 0.0h) {
            half3 openLight;
            half3 openCompared;
            BakedGiReaderLight(openRoom, normalWS, direction, openLight, openCompared);
            light = BakedGiFadeLight(light, openLight, open);
            compared = BakedGiFadeLight(compared, openCompared, open);
            bg_MaskOpenRoom = openRoom;
            bg_MaskOpen = open;
        }
    }

    // Capped where the probes are nearly black from that direction, so the ratio cannot run away. A uniform branch: the
    // second probe evaluation is skipped for every pixel alike when the volume turns it off.
    if (_BakedGiReflectionsFollowLight != 0u) {
        bg_ReflectionScale = min(compared / max(BakedGiProbeLight(direction, positionWS, normalizedScreenSpaceUV), 1e-3h), 64.0h);
    }
    return light;
}

// In place of URP's InitializeBakedGI (GlobalIllumination.hlsl), which Lit's forward and GBuffer passes call from their
// InitializeBakedGIData. GIParams carries no screen UV, so the macro below reads it from InitializeBakedGIData's
// `inputData`, filled in by then. The shadow mask is URP's own for a lightmapped surface.
void BakedGiInitializeBakedGI(GIParams giParams, float2 normalizedScreenSpaceUV, out URP_LIGHT_ACCUM3 bakedGI,
    out half4 shadowMask) {
    bakedGI = BakedGiIrradiance(giParams.staticLightmapUV, giParams.normalWS, giParams.positionWS, giParams.viewDirWS,
        normalizedScreenSpaceUV);
    shadowMask = SampleShadowMask(giParams.staticLightmapUV);
}

#define InitializeBakedGI(giParams, bakedGI, shadowMask) \
    BakedGiInitializeBakedGI(giParams, inputData.normalizedScreenSpaceUV, bakedGI, shadowMask)
#define TransformLightmapUV(lightmapUV, lightmapScaleOffset) BakedGiLightUV(lightmapUV)

// URP's eleven-argument GlobalIllumination (GlobalIllumination.hlsl, URP 17.7) with one change, marked Baked GI: the
// environment reflection is scaled by bg_ReflectionScale. The diffuse light and the occlusion are URP's own.
// Redo the copy on a URP upgrade.
URP_LIGHT_ACCUM3 BakedGiGlobalIllumination(BRDFData brdfData, BRDFData brdfDataClearCoat, float clearCoatMask,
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
        * bg_ReflectionScale; // Baked GI

    URP_LIGHT_ACCUM3 color = EnvironmentBRDF(brdfData, indirectDiffuse, indirectSpecular, fresnelTerm);

    if (IsOnlyAOLightingFeatureEnabled())
    {
        color = half3(1,1,1); // "Base white" for AO debug lighting mode
    }

    if (useClearCoat)
    {
        half3 coatIndirectSpecular = GlossyEnvironmentReflection(reflectVector, positionWS, brdfDataClearCoat.perceptualRoughness, 1.0h, normalizedScreenSpaceUV, useEnvironmentReflections)
            * bg_ReflectionScale; // Baked GI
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
// its body is compiled with this macro) and LitGBufferPass's own. URP's functions above were compiled before it.
#define GlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, \
        viewDirectionWS, normalizedScreenSpaceUV, useClearCoat, useEnvironmentReflections) \
    BakedGiGlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, \
        viewDirectionWS, normalizedScreenSpaceUV, useClearCoat, useEnvironmentReflections)

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

#endif

#endif
