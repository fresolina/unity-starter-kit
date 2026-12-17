#ifndef TEXEL_LINKED_GI_LIT_FORWARD_PASS_INCLUDED
#define TEXEL_LINKED_GI_LIT_FORWARD_PASS_INCLUDED

// URP Lit's forward pass with entry points that interpolate what places the pixel a second time, as `centroid` (after
// Baked GI's BakedGiLitForwardPass.hlsl). Include it in place of LitForwardPass.hlsl, after TexelLinkedGiLit.hlsl, and
// name TexelLinkedGiLitPassVertex and TexelLinkedGiLitPassFragment as the pass's shaders.
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"

// With multisampling, a pixel that a triangle only partly covers is shaded at its centre, outside the triangle, where the
// interpolated values have run off the surface: the light texture's UV reads whatever lies beside the surface's chart, and
// past an inside corner the position lies within the next wall, which the shadow map reads as lit. Both show as white
// specks in a dark room. `centroid` keeps the point inside.
struct TexelLinkedGiCentroid {
    centroid float3 positionWS : TEXELLINKEDGIPOSITION;
    centroid float3 normalWS : TEXELLINKEDGINORMAL;
    centroid float2 lightUV : TEXELLINKEDGILIGHTUV;
};

void TexelLinkedGiLitPassVertex(Attributes input, out Varyings output, out TexelLinkedGiCentroid inside) {
    output = LitPassVertex(input);
    inside = (TexelLinkedGiCentroid)0;
#if defined(REQUIRES_WORLD_SPACE_POS_INTERPOLATOR)
    inside.positionWS = output.positionWS;
#endif
    inside.normalWS = output.normalWS;
#if USE_LIGHTMAP_UV_INTERPOLATOR
    inside.lightUV = output.staticLightmapUV;
#endif
}

// LitPassFragment's own outputs (LitForwardPass.hlsl, URP 17.7): redo it on a URP upgrade.
void TexelLinkedGiLitPassFragment(
    Varyings input
    , TexelLinkedGiCentroid inside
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
    LitPassFragment(input, outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}

#endif
