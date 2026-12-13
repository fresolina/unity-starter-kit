#ifndef BAKED_GI_LIT_FORWARD_PASS_INCLUDED
#define BAKED_GI_LIT_FORWARD_PASS_INCLUDED

// URP Lit's forward pass with entry points that do two things more: what places the pixel is interpolated a second time as
// `centroid`, and the pixel's interpolated vertex normal is recorded for the geometric gate on the direct light
// (BakedGiLit.hlsl, BakedGiGeometricGate). Include it in place of LitForwardPass.hlsl, after BakedGiLit.hlsl, and name
// BakedGiLitPassVertex and BakedGiLitPassFragment as the pass's shaders.
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"

// With multisampling, a pixel that a triangle only partly covers is shaded at its centre, outside the triangle, where the
// interpolated values have run off the surface. Past an inside corner that point lies within the next wall, which the sun's
// shadow map (back faces) reads as lit, and the light texture's UV has run into whatever lies beside the surface's patch:
// both show as white specks in a dark room. `centroid` keeps the point inside.
struct BakedGiCentroid {
    centroid float3 positionWS : BAKEDGIPOSITION;
    centroid float3 normalWS : BAKEDGINORMAL;
    centroid float2 lightUV : BAKEDGILIGHTUV;
};

void BakedGiLitPassVertex(Attributes input, out Varyings output, out BakedGiCentroid inside) {
    output = LitPassVertex(input);
    inside = (BakedGiCentroid)0;
#if defined(REQUIRES_WORLD_SPACE_POS_INTERPOLATOR)
    inside.positionWS = output.positionWS;
#endif
    inside.normalWS = output.normalWS;
#if USE_LIGHTMAP_UV_INTERPOLATOR
    inside.lightUV = output.staticLightmapUV;
#endif
}

// LitPassFragment's own outputs (LitForwardPass.hlsl, URP 17.7): redo it on a URP upgrade.
void BakedGiLitPassFragment(
    Varyings input
    , BakedGiCentroid inside
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
#if defined(REQUIRES_WORLD_SPACE_POS_INTERPOLATOR)
    input.positionWS = inside.positionWS;
#if USE_VERTEX_SHADOW_COORD_INTERPOLATOR
    input.shadowCoord = TransformWorldToShadowCoord(inside.positionWS);
#endif
#endif
    input.normalWS = inside.normalWS;
#if USE_LIGHTMAP_UV_INTERPOLATOR
    input.staticLightmapUV = inside.lightUV;
#endif
    bg_GeometricNormalWS = normalize(input.normalWS);
    LitPassFragment(input, outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}

#endif
