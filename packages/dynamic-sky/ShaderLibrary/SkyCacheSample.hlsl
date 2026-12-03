#ifndef ACURATI_DYNAMIC_SKY_CACHE_SAMPLE
#define ACURATI_DYNAMIC_SKY_CACHE_SAMPLE

#include "SkyHemiOct.hlsl"

// Reads the sky cache (SkyCache.cs): two maps of the upper hemisphere, drawn a tile a frame, that hold the sky as it was
// when their drawing began.
//   back:    the air, with the cirrus over it; a is what the cirrus lets through
//   cumulus: the cumulus layer's own light; a is what it lets through
// A cloud layer is a flat plane, so what the wind has moved it since is exact to take out: the direction is shifted in
// proportion to its height, one multiply-add. The air in the back map moves with the cirrus by it, which the wind's
// speed at the cirrus' height keeps too small to see.
Texture2D _DSky_CacheCumulus;
Texture2D _DSky_CacheBack;
SamplerState sampler_DSkyCacheLinearClamp;

float4 _DSky_CacheShift; // xy the cumulus layer's shift, zw the cirrus layer's, per unit of the direction's height
float4 _DSky_CacheScale; // x what the stored light is multiplied by

void DSkyCacheSample(float3 dir, out float4 cumulus, out float4 back) {
    float3 d = float3(dir.x, max(dir.y, 0.0), dir.z);
    float3 low = float3(d.x + _DSky_CacheShift.x * d.y, d.y, d.z + _DSky_CacheShift.y * d.y);
    float3 high = float3(d.x + _DSky_CacheShift.z * d.y, d.y, d.z + _DSky_CacheShift.w * d.y);
    cumulus = _DSky_CacheCumulus.SampleLevel(sampler_DSkyCacheLinearClamp, DSkyHemiOctEncode(low), 0);
    back = _DSky_CacheBack.SampleLevel(sampler_DSkyCacheLinearClamp, DSkyHemiOctEncode(high), 0);
    cumulus.rgb *= _DSky_CacheScale.x;
    back.rgb *= _DSky_CacheScale.x;
}

#endif
