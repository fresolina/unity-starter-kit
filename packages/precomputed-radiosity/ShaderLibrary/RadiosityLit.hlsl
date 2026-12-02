#ifndef PRECOMPUTED_RADIOSITY_LIT_INCLUDED
#define PRECOMPUTED_RADIOSITY_LIT_INCLUDED

// Feeds the radiosity light texture to URP Lit's own pass code, for Precomputed Radiosity/Lit.
//
// Include it after LitInput.hlsl and before LitForwardPass.hlsl or LitGBufferPass.hlsl. Under _PRECOMPUTED_RADIOSITY the
// pass turns on LIGHTMAP_ON, so URP's Varyings carry the mesh's UV1 to the fragment shader; this file points URP's two
// lightmap functions at the light texture instead of Unity's lightmaps:
//   - TransformLightmapUV, in the vertex shader, places UV1 in the renderer's rect of the light texture, read from
//     _RadiosityRects at the renderer's index (Renderer.SetShaderUserValue), so the fragment shader does no buffer read;
//   - InitializeBakedGI, in the fragment shader, samples the light texture there: the indirect light the surface
//     receives.
// A renderer without a rect (index 0, or none set) keeps URP's ambient probe.

#if defined(_PRECOMPUTED_RADIOSITY)

// Lighting.hlsl defines the two functions (by GlobalIllumination.hlsl and Lightmaps.hlsl); it is included here, before
// the pass includes it (include guards keep it to once), so that the pass's calls can be redirected.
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

// In place of URP's InitializeBakedGI (GlobalIllumination.hlsl), which Lit's forward and GBuffer passes call from their
// InitializeBakedGIData. The shadow mask is URP's own for a lightmapped surface.
void RadiosityInitializeBakedGI(GIParams giParams, out URP_LIGHT_ACCUM3 bakedGI, out half4 shadowMask) {
    bakedGI = RadiosityIrradiance(giParams.staticLightmapUV, giParams.normalWS);
    shadowMask = SampleShadowMask(giParams.staticLightmapUV);
}

#define InitializeBakedGI(giParams, bakedGI, shadowMask) RadiosityInitializeBakedGI(giParams, bakedGI, shadowMask)
#define TransformLightmapUV(lightmapUV, lightmapScaleOffset) RadiosityLightUV(lightmapUV)

#endif

#endif
