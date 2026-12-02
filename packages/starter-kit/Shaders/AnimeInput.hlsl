#ifndef ANIME_INPUT_INCLUDED
#define ANIME_INPUT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceData.hlsl"
// For UseNormalMap, which URP's DepthNormals pass asks; there is no normal map here, so it answers no.
#include "Packages/com.unity.render-pipelines.universal/Shaders/Utils/NormalMap.hlsl"

TEXTURE2D(_BaseMap);
SAMPLER(sampler_BaseMap);

// One CBUFFER for every pass keeps the material SRP Batcher compatible. _BaseMap_ST, _BaseColor
// and _Cutoff are the names URP's own ShadowCaster / DepthOnly / DepthNormals passes read.
CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    half4 _BaseColor;
    half4 _ShadeColor;
    half _ShadeThreshold;
    half _ShadeSoftness;
    float _ShadowOffset;
    half4 _HighlightColor;
    half _HighlightThreshold;
    half4 _RimColor;
    half _RimPower;
    half4 _OutlineColor;
    half _OutlineBaseTint;
    float _OutlineWidth;
    half _Smoothness;
    half _Cutoff;
CBUFFER_END

#endif
