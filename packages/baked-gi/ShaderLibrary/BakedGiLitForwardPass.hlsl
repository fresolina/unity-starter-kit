#ifndef BAKED_GI_LIT_FORWARD_PASS_INCLUDED
#define BAKED_GI_LIT_FORWARD_PASS_INCLUDED

// URP Lit's forward pass, with a fragment entry point that first records the pixel's interpolated vertex normal for the
// geometric gate on the direct light (BakedGiLit.hlsl, BakedGiGeometricGate). Include it in place of
// LitForwardPass.hlsl, after BakedGiLit.hlsl, and name BakedGiLitPassFragment as the pass's fragment shader.
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"

// LitPassFragment's own signature (LitForwardPass.hlsl, URP 17.7): redo it on a URP upgrade.
void BakedGiLitPassFragment(
    Varyings input
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    bg_GeometricNormalWS = normalize(input.normalWS);
    LitPassFragment(input, outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}

#endif
