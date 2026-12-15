// The surface of "Dynamic Textures/Ash Lit": AshGenerator's look with the sharp parts worked out in every pixel, the blocks
// of charcoal, their edges and cracks, so that they stay sharp at any distance. What changes slowly comes from the field
// (Ash Field.shader), once for the tile, and the fine grain from the shared detail texture: the same layout as the baked
// textures (DynamicTexturesAsh.hlsl), with the fractal sums read instead of summed, which is what makes it affordable. The
// normal is the slope of the height from the pixel's neighbours, not from more evaluations of it.
#ifndef DYNAMIC_TEXTURES_ASH_SURFACE_INCLUDED
#define DYNAMIC_TEXTURES_ASH_SURFACE_INCLUDED

#include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesSurface.hlsl"

TEXTURE2D(_Field);
SAMPLER(sampler_Field);

#define DT_VORONOI_REACH 1
#define ASH_LUMPS(uv) (SAMPLE_TEXTURE2D_LOD(_Field, sampler_Field, (uv), 0).r - 0.5)
#include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesAsh.hlsl"

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel. Blocks of a few centimetres and cracks of a millimetre fade out as it grows.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.015, 0.05, reach);
    float fine = 1.0 - smoothstep(0.003, 0.012, reach);

    float4 field = SAMPLE_TEXTURE2D(_Field, sampler_Field, uv);
    float4 grain = SAMPLE_TEXTURE2D(_Detail, sampler_Detail, m / DT_DETAIL_METRES);
    AshBlock b = AshBlocks(uv);
    float crack = AshCracks(b, uv, reach);

    // The height in metres, as AshHeight has it.
    float top = b.inside * lerp(smoothstep(0.0, 0.0035 + reach, b.edge), 1.0, b.beyond);
    float rim = (1.0 - b.inside) * b.beyond * (1.0 - smoothstep(0.0, 0.008 + reach, b.edge));
    float height = (field.g - 0.5) * 0.02 + 0.0008 * fine * (grain.b - 0.5)
        + top * (0.004 + 0.004 * (grain.a - 0.5) - 0.0011 * crack) - 0.0016 * rim;

    // Colour as AshShade has it.
    float low = smoothstep(-0.006, 0.008, height);
    float3 colour = lerp(_Deep.rgb, _Ash.rgb, low);
    colour *= 0.78 + 0.5 * (field.a * 2.0 - 1.0) + 0.15 * fine * (grain.b - 0.5);
    colour *= 1.0 - 0.5 * fine * smoothstep(0.7, 0.9, grain.a);
    float smoothness = 0.04;

    float3 coal = _Charcoal.rgb * (0.75 + 0.5 * (grain.b - 0.5));
    float dust = smoothstep(0.1, 0.7, 0.9 * (grain.a - 0.5) + 0.15);
    coal = lerp(coal, _Ash.rgb * 0.75, 0.3 * dust);
    coal = lerp(coal, _Deep.rgb * 0.9, 0.55 * crack);
    colour = lerp(colour, coal, smoothstep(0.0, 0.6, top));
    smoothness = lerp(smoothness, 0.3 * (1.0 - dust) * (1.0 - crack), smoothstep(0.0, 0.6, top));

    float flicker = saturate(0.65 + 0.8 * (grain.b - grain.a));
    float heat = saturate((rim + 0.8 * crack) * field.b * flicker * 1.3);
    float3 glow = lerp(float3(0.2, 0.005, 0.0), _Ember.rgb, smoothstep(0.2, 0.8, heat));
    glow = lerp(glow, float3(1.0, 0.6, 0.15), smoothstep(0.8, 1.0, heat)) * smoothstep(0.02, 0.5, heat);
    glow += float3(0.045, 0.004, 0.0) * field.b * flicker * (1.0 - top) * smoothstep(0.1, 0.9, 1.0 - low);
    colour *= 1.0 - 0.6 * saturate(heat * 1.5);
    glow = saturate(glow);

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far) + (grain.rg * 2.0 - 1.0) * 0.012 * (1.0 - far);

    // Where one pixel holds many blocks, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);
    glow = lerp(glow, float3(0.06, 0.01, 0.0) * _Look.z, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = smoothness;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = lerp(0.7, 1.0, smoothstep(-0.006, 0.006, height)) * (1.0 - 0.3 * crack);
    surface.emission = glow * _Glow;
    surface.alpha = 1.0;
}

#endif
