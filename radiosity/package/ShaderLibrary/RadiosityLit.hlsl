#ifndef PRECOMPUTED_RADIOSITY_LIT_INCLUDED
#define PRECOMPUTED_RADIOSITY_LIT_INCLUDED

// Feeds the radiosity light texture to URP Lit's own pass code, for Precomputed Radiosity/Lit.
//
// Include it after LitInput.hlsl and before LitForwardPass.hlsl or LitGBufferPass.hlsl. Under _PRECOMPUTED_RADIOSITY the
// pass defines LIGHTMAP_ON, so URP's Varyings carry the mesh's UV1 to the fragment shader; this file points URP's two
// lightmap macros at the light texture instead of Unity's lightmaps:
//   - OUTPUT_LIGHTMAP_UV, in the vertex shader, places UV1 in the renderer's rect of the light texture, read from
//     _RadiosityRects at the renderer's index (Renderer.SetShaderUserValue), so the fragment shader does no buffer read;
//   - SAMPLE_GI, in the fragment shader, samples the light texture there: the indirect light the surface receives.
// A renderer without a rect (index 0, or none set) keeps URP's ambient probe.

#if defined(_PRECOMPUTED_RADIOSITY)

// Lighting.hlsl defines the two macros; it is included here, before the pass includes it (include guards keep it to
// once), so that they can be redefined before the pass uses them.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

// Per renderer index: UV1's scale (xy) and offset (zw) into the light texture. Index 0 has none (zero scale).
StructuredBuffer<float4> _RadiosityRects;
uint _RadiosityRectCount;
TEXTURE2D(_RadiosityLight);

// UV1 placed in the renderer's rect of the light texture, or (-1, -1) for a renderer without one.
float2 RadiosityLightUV(float2 uv1) {
    uint index = unity_RendererUserValue;
    float4 rect = index < _RadiosityRectCount ? _RadiosityRects[index] : float4(0.0, 0.0, 0.0, 0.0);
    return rect.x > 0.0 ? uv1 * rect.xy + rect.zw : float2(-1.0, -1.0);
}

// The indirect light at a pixel: the light texture at its UV, or URP's ambient probe for a renderer without a rect.
half3 RadiosityIrradiance(float2 lightUV, half3 normalWS) {
    if (lightUV.x < 0.0) {
        return EvaluateAmbientProbe(normalWS);
    }
    return SAMPLE_TEXTURE2D_LOD(_RadiosityLight, sampler_LinearClamp, lightUV, 0).rgb;
}

#undef OUTPUT_LIGHTMAP_UV
#define OUTPUT_LIGHTMAP_UV(lightmapUV, lightmapScaleOffset, OUT) OUT.xy = RadiosityLightUV(lightmapUV.xy);
#undef SAMPLE_GI
#define SAMPLE_GI(staticLmName, shName, normalWSName) RadiosityIrradiance(staticLmName, normalWSName)

#endif

#endif
