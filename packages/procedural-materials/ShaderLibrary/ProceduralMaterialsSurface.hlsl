// Shared by the per pixel surface functions.
#ifndef PROCEDURAL_MATERIALS_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsNoise.hlsl"

#define DT_DETAIL_METRES 0.4    // DetailMetres in ProceduralTextureCache.cs

TEXTURE2D(_Detail);
SAMPLER(sampler_Detail);

// The share of a footprint w wide round x that pieces cover, x and w in cells, a piece filling duty of each cell's middle.
float DtCovered(float x, float duty, float w) {
    float2 ends = x + float2(-0.5, 0.5) * w;
    float2 sum = floor(ends) * duty + clamp(frac(ends) - 0.5 * (1.0 - duty), 0.0, duty);
    return (sum.y - sum.x) / w;
}

#endif
