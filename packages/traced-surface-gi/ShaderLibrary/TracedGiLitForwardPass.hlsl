#ifndef TRACED_SURFACE_GI_LIT_FORWARD_PASS_INCLUDED
#define TRACED_SURFACE_GI_LIT_FORWARD_PASS_INCLUDED

// URP Lit's forward pass, with a fragment entry point that first records the pixel's interpolated vertex normal for the
// geometric gate on the direct light (TracedGiLit.hlsl, TracedGiGeometricGate). Include it in place of
// LitForwardPass.hlsl, after TracedGiLit.hlsl, and name TracedGiLitPassFragment as the pass's fragment shader.
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"

// LitPassFragment's own signature (LitForwardPass.hlsl, URP 17.7): redo it on a URP upgrade.
void TracedGiLitPassFragment(
    Varyings input
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    tg_GeometricNormalWS = normalize(input.normalWS);
    LitPassFragment(input, outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
#if defined(_TRACED_SURFACE_GI)
    if (tg_ShowDebug) outColor.rgb = tg_DebugColor;
#endif
}

#endif
