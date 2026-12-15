// The surface of "Dynamic Textures/Ash Lit": AshGenerator's look worked out in every pixel (DynamicTexturesAsh.hlsl, which
// the baked textures come from too), so the charcoal and its cracks are sharp at any distance. The normal is the slope of
// the height, from two more evaluations of it a little to the side. Seen from afar, the detail fades to the mean.
#ifndef DYNAMIC_TEXTURES_ASH_SURFACE_INCLUDED
#define DYNAMIC_TEXTURES_ASH_SURFACE_INCLUDED

#include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesAsh.hlsl"

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    // Metres across a pixel. Blocks of a few centimetres and cracks of a millimetre fade out as it grows.
    float reach = max(length(ddx(m)), length(ddy(m)));
    float far = smoothstep(0.015, 0.05, reach);

    float4 v = AshHeight(uv, reach);
    float step = clamp(0.5 * reach, 0.0008, 0.01);
    float2 slope = float2(AshHeight(uv + float2(step / _Tile.x, 0.0), reach).x - v.x,
        AshHeight(uv + float2(0.0, step / _Tile.y), reach).x - v.x) / step * (1.0 - far);

    float3 colour, glow;
    float smoothness;
    AshShade(uv, v, reach, colour, smoothness, glow);
    // The mean of the bed, where one pixel holds many blocks: a little of what glows.
    colour = lerp(colour, _BaseColor.rgb, far);
    glow = lerp(glow, float3(0.06, 0.01, 0.0) * _Look.z, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = smoothness;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = lerp(0.75, 1.0, smoothstep(-0.006, 0.006, v.x));
    surface.emission = glow * _Glow;
    surface.alpha = 1.0;
}

#endif
