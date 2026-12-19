#ifndef BAKED_GI_LIT_FORWARD_PASS_INCLUDED
#define BAKED_GI_LIT_FORWARD_PASS_INCLUDED

// URP Lit's forward pass with entry points that do two things more: a pixel that a triangle only partly covers is shaded inside
// it, and the pixel's interpolated vertex normal is recorded for the geometric gate on the direct light (BakedGiLit.hlsl,
// BakedGiGeometricGate). Include it in place of LitForwardPass.hlsl, after BakedGiLit.hlsl, and name BakedGiLitPassVertex and
// BakedGiLitPassFragment as the pass's shaders. Less the gate, the same as TexelLinkedGiLitForwardPass.hlsl: change them together.
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"

// With multisampling, a pixel that a triangle only partly covers is shaded at its centre, outside the triangle, where the
// interpolated values have run off the surface: the light texture's UV reads whatever lies beside the surface's patch, and
// past an inside corner the position lies within the next wall, which the shadow map reads as lit. Both show as white
// specks in a dark room. So the point is kept inside, in one of two ways that show the same picture:
// - On Vulkan it is moved to the middle of the samples the triangle covers, as SV_Coverage tells.
// - Elsewhere the values are interpolated a second time as `centroid`. On a Quest 3 that costs 3 to 7 ms a frame as soon as one
//   value uses it, the other way about 1 (Docs/texel-linked-realtime-gi/performance.md, 2026-12-19). Direct3D would need
//   shader target 5.0 for the coverage, and WebGPU is not tried.
#if defined(SHADER_API_VULKAN)
#define BAKED_GI_INSIDE_BY_COVERAGE
#endif

#if defined(BAKED_GI_INSIDE_BY_COVERAGE)
struct BakedGiInside {
    uint coverage : SV_Coverage;
};
#define BAKED_GI_INSIDE_OUT(inside)
#define BAKED_GI_PASS_INSIDE(inside)

// The samples' places from the pixel's centre, in pixels: the first four across, down, the last four across, down. All
// zero without multisampling (BakedGiEdgePixels.cs).
float4 _BakedGiSamplePlaces[4];

float2 BakedGiCoveredPlace(uint coverage) {
    float4 first = (float4)((coverage >> uint4(0u, 1u, 2u, 3u)) & 1u);
    float2 place = float2(dot(first, _BakedGiSamplePlaces[0]), dot(first, _BakedGiSamplePlaces[1]));
    float count = dot(first, 1.0);
#if !defined(SHADER_API_MOBILE)
    float4 last = (float4)((coverage >> uint4(4u, 5u, 6u, 7u)) & 1u);
    place += float2(dot(last, _BakedGiSamplePlaces[2]), dot(last, _BakedGiSamplePlaces[3]));
    count += dot(last, 1.0);
#endif
    return place / max(count, 1.0);
}
#else
struct BakedGiInside {
    centroid float3 positionWS : BAKEDGIPOSITION;
    centroid float3 normalWS : BAKEDGINORMAL;
    centroid float2 lightUV : BAKEDGILIGHTUV;
};
#define BAKED_GI_INSIDE_OUT(inside) , out BakedGiInside inside
#define BAKED_GI_PASS_INSIDE(inside) , inside
#endif

void BakedGiLitPassVertex(Attributes input, out Varyings output BAKED_GI_INSIDE_OUT(inside)) {
    output = LitPassVertex(input);
#if !defined(BAKED_GI_INSIDE_BY_COVERAGE)
    inside = (BakedGiInside)0;
#if defined(REQUIRES_WORLD_SPACE_POS_INTERPOLATOR)
    inside.positionWS = output.positionWS;
#endif
    inside.normalWS = output.normalWS;
#if USE_LIGHTMAP_UV_INTERPOLATOR
    inside.lightUV = output.staticLightmapUV;
#endif
#endif
}

void BakedGiKeepInside(inout Varyings input, BakedGiInside inside) {
#if defined(BAKED_GI_INSIDE_BY_COVERAGE)
    // Divided by w the values are straight lines across the screen, so a step of their derivatives is exact however steep
    // the surface.
    float2 to = BakedGiCoveredPlace(inside.coverage);
    float over = 1.0 / input.positionCS.w;
    float back = 1.0 / (over + ddx(over) * to.x + ddy(over) * to.y);
#if defined(REQUIRES_WORLD_SPACE_POS_INTERPOLATOR)
    float3 position = input.positionWS * over;
    input.positionWS = (position + ddx(position) * to.x + ddy(position) * to.y) * back;
#endif
    float3 normal = input.normalWS * over;
    input.normalWS = (normal + ddx(normal) * to.x + ddy(normal) * to.y) * back;
#if USE_LIGHTMAP_UV_INTERPOLATOR
    float2 lightUV = input.staticLightmapUV * over;
    input.staticLightmapUV = (lightUV + ddx(lightUV) * to.x + ddy(lightUV) * to.y) * back;
#endif
#else
#if defined(REQUIRES_WORLD_SPACE_POS_INTERPOLATOR)
    input.positionWS = inside.positionWS;
#endif
    input.normalWS = inside.normalWS;
#if USE_LIGHTMAP_UV_INTERPOLATOR
    input.staticLightmapUV = inside.lightUV;
#endif
#endif
#if defined(REQUIRES_WORLD_SPACE_POS_INTERPOLATOR) && USE_VERTEX_SHADOW_COORD_INTERPOLATOR
    input.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
#endif
}

// LitPassFragment's own outputs (LitForwardPass.hlsl, URP 17.7): redo it on a URP upgrade.
void BakedGiLitPassFragment(
    Varyings input
    , BakedGiInside inside
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    BakedGiKeepInside(input, inside);
    bg_GeometricNormalWS = normalize(input.normalWS);
    LitPassFragment(input, outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}

#endif
