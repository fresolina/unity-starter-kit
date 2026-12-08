#ifndef TRACED_SURFACE_GI_LIT_INCLUDED
#define TRACED_SURFACE_GI_LIT_INCLUDED

// Feeds the traced light texture to URP Lit's own pass code, for Traced Surface GI/Lit.
//
// Include it after LitInput.hlsl and before LitForwardPass.hlsl or LitGBufferPass.hlsl. Under _TRACED_SURFACE_GI the
// pass turns on LIGHTMAP_ON, so URP's Varyings carry the mesh's UV1 to the fragment shader; this file points URP's two
// lightmap functions at the light texture instead of Unity's lightmaps:
//   - TransformLightmapUV, in the vertex shader, passes UV1 on as it is: a texel receiver's UV1 comes from the volume's
//     additional vertex stream, already placed in the light texture's atlas (Docs/traced-surface-gi/design.md, Atlas);
//   - InitializeBakedGI, in the fragment shader, samples the light texture there: the indirect light the surface
//     receives.
// A probe reader (user value 2 + its index: a renderer with this shader that is not a texel receiver, a small or moving
// object) takes its light from the probes around it, as SH L1 at the pixel's normal, from _TracedGiReaderSH. Any other
// renderer (user value 0, the default) keeps URP's ambient probe: its UV1, if it has one, means nothing in the atlas.
//
// And it scales Lit's environment reflection by the traced light (Docs/traced-surface-gi/design.md, Reflections): URP reflects the
// reflection probes, by default the sky's, which nothing occludes, so without it every smooth surface in a closed room
// mirrors the bright sky, most at grazing angles where the Fresnel term is large.

// URP's lights take their shadow terms from MainLightShadow and AdditionalLightShadow, so those are wrapped to multiply
// in two terms of this package's own. Shadows.hlsl is included first, the wrappers call the originals, and the names
// are redirected before RealtimeLights.hlsl (included by GlobalIllumination.hlsl below, or by the pass's Lighting.hlsl
// without _TRACED_SURFACE_GI), whose GetMainLight and GetAdditionalLight call them. Forward and Forward+ only: deferred
// lighting evaluates the lights in a pass of its own.
//   - Contact occlusion on the direct light (the volume's Occlusion On Direct Light, as URP's SSAO darkens direct light
//     by its Direct Lighting Strength): tg_DirectOcclusion, which TracedGiIrradiance sets before the lights are
//     evaluated, under _TRACED_SURFACE_GI only.
//   - No sun in a sealed room (Docs/traced-surface-gi/design.md, No sun in a sealed room): tg_SunReach, 0 on surfaces of
//     a room the sun cannot light, whatever the shadow map says there. Main light only.
//   - The geometric gate (Docs/traced-surface-gi/design.md, Reading the light): no direct light on a surface whose geometry faces away
//     from the light. The shadow caster pass draws back faces only, so such a surface is its own object's far side: it
//     compares against itself in the shadow map and reads as unshadowed. Its N.L hides that, until a normal map tilts
//     some of its texels toward the light and they light up, in patches shaped by the shadow map: on the cabin's walls,
//     two open shells of logs, the moon lit the bark on the logs' room side. The gate takes the interpolated vertex
//     normal, which knows nothing of the normal map, and fades over the dark side only (N.L from -0.1 to 0), so a
//     surface facing the light keeps every bit of its normal-mapped shading. It applies in every variant: the leak
//     does not depend on the GI.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

static half tg_DirectOcclusion = 1.0h;
static half tg_SunReach = 1.0h;
// A bit per room the sun cannot light now (TracedGiVolume).
uint _TracedGiSunlessRooms;

// The pixel's interpolated vertex normal, set by TracedGiLitPassFragment (TracedGiLitForwardPass.hlsl) before the
// lights are evaluated. Zero in a pass that does not set it (GBuffer), which then has no gate.
static float3 tg_GeometricNormalWS = 0.0;

// How far into the lit side, in N.L, the direct light fades in. None of it on the dark side: a normal map's bevels face the
// light there, and lit the mortar joints along every edge the sun reached around.
#define TRACED_GI_GATE_FADE 0.1h

half TracedGiGeometricGate(half3 lightDirection) {
    if (dot(tg_GeometricNormalWS, tg_GeometricNormalWS) == 0.0) {
        return 1.0h;
    }
    half nDotL = dot((half3)tg_GeometricNormalWS, lightDirection);
    return smoothstep(0.0h, TRACED_GI_GATE_FADE, nDotL);
}

// URP 17.7's signatures, which RealtimeLights.hlsl calls; the shorter ones are deprecated (Shadows.deprecated.hlsl).
half TracedGiMainLightShadow(float4 shadowCoord, float3 positionWS, half4 shadowMask, half4 occlusionProbeChannels,
    bool receiveShadows, bool isSurfaceTypeTransparent) {
    return MainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels, receiveShadows, isSurfaceTypeTransparent)
        * tg_DirectOcclusion * tg_SunReach * TracedGiGeometricGate((half3)_MainLightPosition.xyz);
}

// lightDirection points from the surface to the light (RealtimeLights.hlsl, GetAdditionalPerObjectLight).
half TracedGiAdditionalLightShadow(int lightIndex, float3 positionWS, half3 lightDirection, half4 shadowMask,
    half4 occlusionProbeChannels, bool receiveShadows) {
    return AdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels, receiveShadows)
        * tg_DirectOcclusion * TracedGiGeometricGate(lightDirection);
}

#define MainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels, receiveShadows, isSurfaceTypeTransparent) \
    TracedGiMainLightShadow(shadowCoord, positionWS, shadowMask, occlusionProbeChannels, receiveShadows, isSurfaceTypeTransparent)
#define AdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels, receiveShadows) \
    TracedGiAdditionalLightShadow(lightIndex, positionWS, lightDirection, shadowMask, occlusionProbeChannels, receiveShadows)

#if defined(_TRACED_SURFACE_GI)

// Lighting.hlsl's own first includes, so that GlobalIllumination can be redirected before Lighting.hlsl's
// UniversalFragmentPBR uses it. GlobalIllumination.hlsl also defines TransformLightmapUV and InitializeBakedGI (by
// Lightmaps.hlsl), which the pass calls.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/BRDF.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Debug/Debugging3D.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GlobalIllumination.hlsl"

TEXTURE2D(_TracedGiLight);
TEXTURE2D(_TracedGiRoomAtlas);
float4 _TracedGiAtlasSize;
uint _TracedGiRoomCount;
uint _TracedGiRoomTapFilter;
TEXTURE2D(_TracedGiDoorLight);
TEXTURE2D(_TracedGiDoorFlickerLight0);
TEXTURE2D(_TracedGiDoorFlickerLight1);
uint _TracedGiDoorAtlasHeld;
TEXTURE2D(_TracedGiDebugAtlas);
uint _TracedGiDebugView;
uint _TracedGiLightDisplay;
float _TracedGiDebugExposureScale;
float4 _TracedGiLightLegend[8];
float4 _TracedGiLightLegendRange;
static bool tg_ShowDebug;
static half3 tg_DebugColor;
// Flickering lights (Docs/traced-surface-gi/design.md, Flickering lights): up to two lights whose brightness changes nearly every frame are
// left out of _TracedGiLight, each composed at unit strength into a map of its own, which is added times its multiplier
// (rgb; zero for an empty slot). A flicker changes only the multiplier. Compiled in only with _TRACED_GI_FLICKER, which
// the volume sets while a light flickers: unused, the extra reads still cost registers and so speed (0.15 ms on Quest).
TEXTURE2D(_TracedGiFlickerLight0);
TEXTURE2D(_TracedGiFlickerLight1);
float4 _TracedGiFlicker0;
float4 _TracedGiFlicker1;
// TracedGiRuntime.MaxReaders: each flickering light's readers' SH follow the readers' own, this many readers apart.
#define TRACED_GI_MAX_READERS 256u
// Contact occlusion (Docs/traced-surface-gi/design.md, Contact occlusion): R8, 4 x 4 texels to a light texture pixel, so the hardware
// filters it in one fetch. _TracedGiAoOn is 0 when it is off.
TEXTURE2D(_TracedGiAo);
uint _TracedGiAoOn;
// The power the occlusion is raised to (the volume's Occlusion Strength), and how much of it darkens the direct light.
half _TracedGiAoStrength;
half _TracedGiAoDirect;
// 1 to scale the reflections to the traced light (the volume's Reflections Follow Light), 0 to leave them as the probes'.
uint _TracedGiReflectionsFollowLight;

// The contact occlusion at a light texture UV.
half TracedGiAo(float2 lightUV) {
    if (_TracedGiAoOn == 0u) {
        return 1.0h;
    }
    half ao = SAMPLE_TEXTURE2D_LOD(_TracedGiAo, sampler_LinearClamp, lightUV, 0).r;
    return pow(max(ao, 1e-3h), _TracedGiAoStrength);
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
    return GlossyEnvironmentReflection(direction, 1.0h, 1.0h, true);
#endif
}

// A probe reader's light from its SH, for a direction, the flickering lights' added times their multipliers. Uniform
// branches: a slot with no light reads nothing.
half3 TracedGiReaderLight(uint reader, half3 direction) {
    float4 r = _TracedGiReaderSH[reader * 3u];
    float4 g = _TracedGiReaderSH[reader * 3u + 1u];
    float4 b = _TracedGiReaderSH[reader * 3u + 2u];
#if defined(_TRACED_GI_FLICKER)
    if (any(_TracedGiFlicker0.rgb != 0.0)) {
        uint at = (TRACED_GI_MAX_READERS + reader) * 3u;
        r += _TracedGiFlicker0.r * _TracedGiReaderSH[at];
        g += _TracedGiFlicker0.g * _TracedGiReaderSH[at + 1u];
        b += _TracedGiFlicker0.b * _TracedGiReaderSH[at + 2u];
    }
    if (any(_TracedGiFlicker1.rgb != 0.0)) {
        uint at = (2u * TRACED_GI_MAX_READERS + reader) * 3u;
        r += _TracedGiFlicker1.r * _TracedGiReaderSH[at];
        g += _TracedGiFlicker1.g * _TracedGiReaderSH[at + 1u];
        b += _TracedGiFlicker1.b * _TracedGiReaderSH[at + 2u];
    }
#endif
    return max(0.0, half3(r.w + dot(r.xyz, direction), g.w + dot(g.xyz, direction), b.w + dot(b.xyz, direction)));
}

uint TracedGiRoomTag(float2 lightUV) {
    return _TracedGiRoomCount > 0u
        ? (uint)round(SAMPLE_TEXTURE2D_LOD(_TracedGiRoomAtlas, sampler_PointClamp, lightUV, 0).r * 255.0) : 0u;
}

struct TracedGiRoomFilter {
    int2 pixel;
    float4 weights;
};

TracedGiRoomFilter TracedGiRoomFootprint(float2 lightUV, uint tag) {
    TracedGiRoomFilter filter = (TracedGiRoomFilter)0;
    if ((tag & 128u) == 0u) return filter;

    float2 pixel = lightUV * _TracedGiAtlasSize.xy - 0.5;
    filter.pixel = (int2)floor(pixel);
    float2 fraction = frac(pixel);
    filter.weights = float4((1.0 - fraction.x) * (1.0 - fraction.y), fraction.x * (1.0 - fraction.y),
        (1.0 - fraction.x) * fraction.y, fraction.x * fraction.y);
    [unroll]
    for (uint tap = 0u; tap < 4u; tap++) {
        int2 at = clamp(filter.pixel + int2(tap & 1u, tap >> 1u), 0, (int2)_TracedGiAtlasSize.xy - 1);
        uint room = (uint)round(LOAD_TEXTURE2D(_TracedGiRoomAtlas, at).r * 255.0) & 127u;
        if (room != (tag & 127u)) filter.weights[tap] = 0.0;
    }
    filter.weights /= max(dot(filter.weights, 1.0), 1e-6);
    return filter;
}

float3 TracedGiSampleAtlas(TEXTURE2D_PARAM(atlas, atlasSampler), float2 lightUV, uint tag, TracedGiRoomFilter filter) {
    if ((tag & 128u) == 0u) return SAMPLE_TEXTURE2D_LOD(atlas, atlasSampler, lightUV, 0).rgb;

    float3 light = 0.0;
    [unroll]
    for (uint tap = 0u; tap < 4u; tap++) {
        int2 at = clamp(filter.pixel + int2(tap & 1u, tap >> 1u), 0, (int2)_TracedGiAtlasSize.xy - 1);
        light += LOAD_TEXTURE2D(atlas, at).rgb * filter.weights[tap];
    }
    return light;
}

// A texel receiver's light from the light texture, the flickering lights' maps added times their multipliers.
float3 TracedGiTexelLight(float2 lightUV, bool heldDoor, uint tag) {
    if (_TracedGiRoomTapFilter == 0u) tag = 0u;
    TracedGiRoomFilter filter = TracedGiRoomFootprint(lightUV, tag);
    float3 light = heldDoor ? TracedGiSampleAtlas(TEXTURE2D_ARGS(_TracedGiDoorLight, sampler_LinearClamp), lightUV, tag, filter)
        : TracedGiSampleAtlas(TEXTURE2D_ARGS(_TracedGiLight, sampler_LinearClamp), lightUV, tag, filter);
#if defined(_TRACED_GI_FLICKER)
    if (any(_TracedGiFlicker0.rgb != 0.0)) {
        light += _TracedGiFlicker0.rgb * (heldDoor ? TracedGiSampleAtlas(TEXTURE2D_ARGS(_TracedGiDoorFlickerLight0, sampler_LinearClamp), lightUV, tag, filter)
            : TracedGiSampleAtlas(TEXTURE2D_ARGS(_TracedGiFlickerLight0, sampler_LinearClamp), lightUV, tag, filter));
    }
    if (any(_TracedGiFlicker1.rgb != 0.0)) {
        light += _TracedGiFlicker1.rgb * (heldDoor ? TracedGiSampleAtlas(TEXTURE2D_ARGS(_TracedGiDoorFlickerLight1, sampler_LinearClamp), lightUV, tag, filter)
            : TracedGiSampleAtlas(TEXTURE2D_ARGS(_TracedGiFlickerLight1, sampler_LinearClamp), lightUV, tag, filter));
    }
#endif
    return light;
}

// The fragment outputs the mapped color directly, after Lit's pre-exposed shading.
float3 TracedGiDisplayLight(float2 lightUV, bool heldDoor, uint tag) {
    float3 light = max(TracedGiTexelLight(lightUV, heldDoor, tag), 0.0);
    if (_TracedGiLightDisplay == 0u) {
        float3 exposed = light * _TracedGiDebugExposureScale;
        // A shared shoulder compresses highlights while preserving their RGB ratios.
        return exposed / (1.0 + Max3(exposed.r, exposed.g, exposed.b));
    }

    float luminance = dot(light, float3(0.2126, 0.7152, 0.0722));
    if (luminance <= 0.0) return 0.0;
    float stops = log2(luminance);
    float band = floor((stops - _TracedGiLightLegendRange.x) * _TracedGiLightLegendRange.y) + 1.0;
    return _TracedGiLightLegend[(uint)clamp(band, 0.0, _TracedGiLightLegendRange.z)].rgb;
}

// The indirect light at a pixel: the light texture at its UV, a probe reader's light, or URP's ambient probe. Also sets
// tg_ReflectionScale: a texel receiver compares its light with the probes' at its normal, the only direction the light
// texture holds; a probe reader, along its reflection.
Texture2D<float4> _TracedGiRoomLighting;
Texture2D<float4> _TracedGiPreviousRooms;
// The doorways, up to TracedGiVolume.MaxDoorways: x the room behind each, y the room beyond (the exterior's, the last
// one, when it leads outside); its plane, facing beyond; and the plane through its door's middle, along the door's forward.
uint _TracedGiDoorwayCount;
float4 _TracedGiDoorwayRooms[4];
float4 _TracedGiDoorwayPlanes[4];
float4 _TracedGiDoorMiddles[4];
// The rooms held through a door change, a bit per room.
uint _TracedGiDoorRoomMask;
float _TracedGiRoomBlend, _TracedGiRoomSurfaceWeight;

uint TracedGiDoorwaySide(uint room, float3 positionWS) {
    [loop]
    for (uint i = 0u; i < _TracedGiDoorwayCount; i++) {
        uint behind = (uint)_TracedGiDoorwayRooms[i].x, beyond = (uint)_TracedGiDoorwayRooms[i].y;
        float side = dot(_TracedGiDoorwayPlanes[i], float4(positionWS, 1.0));
        if (room == behind && side > 0.0) return beyond;
        // The exterior is on both sides of the plane.
        if (room == beyond && room != _TracedGiRoomCount - 1u && side < 0.0) return behind;
    }
    return room;
}

bool TracedGiDoorRoom(uint room) {
    return room == _TracedGiRoomCount - 1u || (room < 32u && (_TracedGiDoorRoomMask & (1u << room)) != 0u);
}

uint TracedGiSurfaceRoom(uint tag, float3 positionWS) {
    uint id = tag & 127u;
    return id > 0u && id <= _TracedGiRoomCount ? TracedGiDoorwaySide(id - 1u, positionWS) : 0xffffffffu;
}

// 0 in a room the sun cannot light, 1 elsewhere and where the room is unknown.
half TracedGiSunReach(uint room) {
    return room < 32u && (_TracedGiSunlessRooms & (1u << room)) != 0u ? 0.0h : 1.0h;
}

bool TracedGiHeldDoorSurface(uint room) {
    return _TracedGiDoorAtlasHeld != 0u && (room == 0xffffffffu || TracedGiDoorRoom(room));
}

half3 TracedGiRoomLight(uint room, half3 normalWS, bool blendPrevious) {
    float4 basis = float4(normalWS, 1.0);
    float3 light;
    for (uint c = 0; c < 3u; c++) {
        int3 at = int3(c, room, 0);
        float4 sh = _TracedGiRoomLighting.Load(at);
        if (blendPrevious && _TracedGiRoomBlend < 1.0 && (_TracedGiDoorAtlasHeld == 0u || TracedGiDoorRoom(room))) {
            sh = lerp(_TracedGiPreviousRooms.Load(at), sh, _TracedGiRoomBlend);
        }
        light[c] = dot(sh, basis);
    }
    return max(0.0, light);
}

half3 TracedGiIrradiance(float2 lightUV, half3 normalWS, float3 positionWS, half3 viewDirectionWS, float2 normalizedScreenSpaceUV) {
    tg_ReflectionScale = 1.0h;
    tg_DirectOcclusion = 1.0h;
    tg_SunReach = 1.0h;
    bool receiver = lightUV.x >= 0.0;
    uint reader = unity_RendererUserValue - 2u;
    if (!receiver && _TracedGiRoomCount == 0u && (unity_RendererUserValue < 2u || reader >= _TracedGiReaderCount)) {
        return EvaluateAmbientProbe(normalWS);
    }
    half3 light;
    half3 compared;
    half3 direction = normalWS;
    uint surfaceRoom = 0xffffffffu;
    if (receiver) {
        uint tag = 0u;
        if (_TracedGiRoomTapFilter != 0u || _TracedGiDoorAtlasHeld != 0u || _TracedGiRoomSurfaceWeight > 0.0
            || _TracedGiSunlessRooms != 0u) {
            tag = TracedGiRoomTag(lightUV);
        }
        if (_TracedGiDoorAtlasHeld != 0u || _TracedGiRoomSurfaceWeight > 0.0) {
            surfaceRoom = TracedGiSurfaceRoom(tag, positionWS);
        }
        if (_TracedGiSunlessRooms != 0u) tg_SunReach = TracedGiSunReach(TracedGiSurfaceRoom(tag, positionWS));
        // Darkened where surfaces meet, finer than the texels; the reflection with it (compared), and the direct light by
        // its share.
        half occlusion = TracedGiAo(lightUV);
        tg_DirectOcclusion = lerp(1.0h, occlusion, _TracedGiAoDirect);
        light = TracedGiTexelLight(lightUV, TracedGiHeldDoorSurface(surfaceRoom), tag) * occlusion;
        compared = light;
    } else if (_TracedGiRoomCount > 0u) {
        uint value = unity_RendererUserValue;
        uint room = _TracedGiRoomCount - 1u;
        if (value >= 291u && value - 291u < _TracedGiDoorwayCount) {
            uint door = value - 291u;
            // By the side of the door's middle the point is on: edges and mounted parts face neither room.
            room = (uint)(dot(_TracedGiDoorMiddles[door], float4(positionWS, 1.0)) < 0.0
                ? _TracedGiDoorwayRooms[door].x : _TracedGiDoorwayRooms[door].y);
        } else if (value >= 258u && value - 258u < _TracedGiRoomCount) {
            room = value - 258u;
        }
        tg_SunReach = TracedGiSunReach(room);
        light = TracedGiRoomLight(room, normalWS, true);
        direction = reflect(-viewDirectionWS, normalWS);
        compared = TracedGiRoomLight(room, direction, true);
    } else {
        light = TracedGiReaderLight(reader, normalWS);
        direction = reflect(-viewDirectionWS, normalWS);
        compared = TracedGiReaderLight(reader, direction);
    }
    if (surfaceRoom < _TracedGiRoomCount && _TracedGiRoomSurfaceWeight > 0.0
        && (_TracedGiDoorAtlasHeld == 0u || TracedGiDoorRoom(surfaceRoom))) {
        light = lerp(light, TracedGiRoomLight(surfaceRoom, normalWS, false) * TracedGiAo(lightUV), _TracedGiRoomSurfaceWeight);
        compared = light;
    }

    // Capped where the probes are nearly black from that direction, so the ratio cannot run away. A uniform branch: the
    // second probe evaluation is skipped for every pixel alike when the volume turns it off.
    if (_TracedGiReflectionsFollowLight != 0u) {
        tg_ReflectionScale = min(compared / max(TracedGiProbeLight(direction, positionWS, normalizedScreenSpaceUV), 1e-3h), 64.0h);
    }
    return light;
}

// In place of URP's InitializeBakedGI (GlobalIllumination.hlsl), which Lit's forward and GBuffer passes call from their
// InitializeBakedGIData. GIParams carries no screen UV, so the macro below reads it from InitializeBakedGIData's
// `inputData`, filled in by then. The shadow mask is URP's own for a lightmapped surface.
void TracedGiInitializeBakedGI(GIParams giParams, float2 normalizedScreenSpaceUV, out URP_LIGHT_ACCUM3 bakedGI,
    out half4 shadowMask) {
    float2 lightUV = giParams.staticLightmapUV;
    tg_ShowDebug = _TracedGiDebugView != 0u && lightUV.x >= 0.0;
    if (tg_ShowDebug) {
        if (_TracedGiDebugView == 3u) {
            uint tag = 0u;
            if (_TracedGiRoomTapFilter != 0u || _TracedGiDoorAtlasHeld != 0u) tag = TracedGiRoomTag(lightUV);
            bool heldDoor = _TracedGiDoorAtlasHeld != 0u && TracedGiHeldDoorSurface(TracedGiSurfaceRoom(tag, giParams.positionWS));
            tg_DebugColor = TracedGiDisplayLight(lightUV, heldDoor, tag);
        } else if (_TracedGiDebugView == 5u && (TracedGiRoomTag(lightUV) & 128u) != 0u) {
            tg_DebugColor = half3(1.0, 0.65, 0.015);
        } else {
            tg_DebugColor = SAMPLE_TEXTURE2D_LOD(_TracedGiDebugAtlas, sampler_PointClamp, lightUV, 0).rgb;
        }
    }
    bakedGI = TracedGiIrradiance(lightUV, giParams.normalWS, giParams.positionWS, giParams.viewDirWS,
        normalizedScreenSpaceUV);
    shadowMask = SampleShadowMask(giParams.staticLightmapUV);
}

#define InitializeBakedGI(giParams, bakedGI, shadowMask) \
    TracedGiInitializeBakedGI(giParams, inputData.normalizedScreenSpaceUV, bakedGI, shadowMask)
#define TransformLightmapUV(lightmapUV, lightmapScaleOffset) TracedGiLightUV(lightmapUV)

// URP's eleven-argument GlobalIllumination (GlobalIllumination.hlsl, URP 17.7) with one change, marked Traced Surface
// GI: the environment reflection is scaled by tg_ReflectionScale. The diffuse light and the occlusion are URP's own.
// Redo the copy on a URP upgrade.
URP_LIGHT_ACCUM3 TracedGiGlobalIllumination(BRDFData brdfData, BRDFData brdfDataClearCoat, float clearCoatMask,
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
        * tg_ReflectionScale; // Traced Surface GI

    URP_LIGHT_ACCUM3 color = EnvironmentBRDF(brdfData, indirectDiffuse, indirectSpecular, fresnelTerm);

    if (IsOnlyAOLightingFeatureEnabled())
    {
        color = half3(1,1,1); // "Base white" for AO debug lighting mode
    }

    if (useClearCoat)
    {
        half3 coatIndirectSpecular = GlossyEnvironmentReflection(reflectVector, positionWS, brdfDataClearCoat.perceptualRoughness, 1.0h, normalizedScreenSpaceUV, useEnvironmentReflections)
            * tg_ReflectionScale; // Traced Surface GI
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
    TracedGiGlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, \
        viewDirectionWS, normalizedScreenSpaceUV, useClearCoat, useEnvironmentReflections)

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

#endif

#endif
