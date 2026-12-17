// The shared parts of a surface generator's shader. Pass 0 draws the height in metres into r, with three values of the
// generator's own beside it. Pass 1 reads that and writes colour with smoothness and the normal, which come from the
// height here, so that colour, dents and shadowed joints always agree.
//
// Both passes draw one triangle over the whole target and work from the pixel's position alone, which is the texel
// with the same coordinates on every graphics API.
#ifndef PROCEDURAL_MATERIALS_DERIVE_INCLUDED
#define PROCEDURAL_MATERIALS_DERIVE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsNoise.hlsl"

float4 _Tile;           // metres in xy, texels in zw
Texture2D<float4> _Height;

float4 DtVertex(uint id : SV_VertexID) : SV_Position {
    return float4(float2((id << 1) & 2, id & 2) * 2.0 - 1.0, 0.0, 1.0);
}

float2 DtUv(float4 position) {
    return position.xy / _Tile.zw;
}

float DtHeight(int2 texel) {
    return _Height.Load(int3(DtWrap(texel, (int2)_Tile.zw), 0)).x;
}

// How open a texel is to the sky above it, 0 to 1, from the height round it.
float DtOcclusion(int2 texel, float height) {
    float2 texelSize = _Tile.xy / _Tile.zw;
    float open = 0.0;
    [loop] for (int k = 0; k < 8; k++) {
        float angle = k * 0.7853982;
        float2 direction = float2(cos(angle), sin(angle));
        float horizon = 0.0;
        [loop] for (int j = 1; j <= 3; j++) {
            float reach = 0.003 * j * j;
            float rise = DtHeight(texel + (int2)round(direction * reach / texelSize)) - height;
            horizon = max(horizon, rise / sqrt(rise * rise + reach * reach));
        }
        open += 1.0 - horizon;
    }
    return open / 8.0;
}

// The normal map's texel, stored as URP's UnpackNormalScale reads it on this platform.
float4 DtNormal(int2 texel) {
    float2 texelSize = _Tile.xy / _Tile.zw;
    float2 slope = float2(DtHeight(texel + int2(1, 0)) - DtHeight(texel - int2(1, 0)),
        DtHeight(texel + int2(0, 1)) - DtHeight(texel - int2(0, 1))) / (2.0 * texelSize);
    float3 n = normalize(float3(-slope, 1.0)) * 0.5 + 0.5;
#if defined(UNITY_ASTC_NORMALMAP_ENCODING)
    return float4(1.0, n.y, 1.0, n.x);
#else
    return float4(n, 1.0);
#endif
}

struct DtSurface {
    float4 colourSmoothness : SV_Target0;   // linear colour; the target is sRGB
    float4 normal : SV_Target1;
};

// With the map of SurfaceGenerator.ExtraMap: metal in red, or the linear colour that glows.
struct DtSurfaceExtra {
    float4 colourSmoothness : SV_Target0;
    float4 normal : SV_Target1;
    float4 extra : SV_Target2;
};

DtSurface DtWrite(int2 texel, float height, float3 colour, float smoothness) {
    DtSurface o;
    // Without an occlusion map, a third of the occlusion goes into the colour, which keeps joints dark.
    o.colourSmoothness = float4(colour * lerp(1.0, DtOcclusion(texel, height), 0.35), smoothness);
    o.normal = DtNormal(texel);
    return o;
}

DtSurfaceExtra DtWriteExtra(int2 texel, float height, float3 colour, float smoothness, float3 extra) {
    DtSurface surface = DtWrite(texel, height, colour, smoothness);
    DtSurfaceExtra o;
    o.colourSmoothness = surface.colourSmoothness;
    o.normal = surface.normal;
    o.extra = float4(extra, 1.0);
    return o;
}

#endif
