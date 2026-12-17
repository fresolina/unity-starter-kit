// The surface of "Procedural Materials/Soot Lit": SootGenerator's smoke blackened stonework worked out in every pixel, with no
// texture read. Rounded stones in mortar, a velvet of soot over them, thicker in trails up the wall and thinner on the stones'
// crowns, and black creosote that glazes it. The layout is the baked one in kind, not in detail. The normal is the slope of the
// height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_SOOT_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_SOOT_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of x by y metres, up the wall being y.
#define SootCells(x, y) max((int2)round(_Tile.xy / float2(x, y)), 1)

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel. Stones of a hand and more fade out as it grows.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.04, 0.12, reach);
    uv = frac(uv);

    // The stones' outlines wander: the point is moved by noise before the scatter is looked up.
    float2 warp = 0.022 * DtFastNoise2(uv, SootCells(0.12, 0.12), 3u) + 0.007 * DtFastNoise2(uv, SootCells(0.05, 0.05), 5u);
    DtFastCell stone = DtFastVoronoi(uv + warp / _Tile.xy, SootCells(0.2, 0.2), 0.85, 10u);
    float h2 = frac(stone.value * 17.0 + 0.37);
    float h3 = frac(stone.value * 263.0 + 0.71);
    // Each stone is a rounded lump standing out of its mortar, with a joint of some 12 mm between.
    float t = saturate((stone.edge - 0.006 + 0.5 * reach) / 0.045);
    // A square root, as the baked stone has: a steep shoulder at the joint that catches the light, softened by a pixel.
    float face = sqrt(t + 0.02 + 2.0 * reach) - sqrt(0.02 + 2.0 * reach);
    face /= sqrt(1.02 + 2.0 * reach) - sqrt(0.02 + 2.0 * reach);

    // Grain down to the size of a pixel: of the stone, the mortar and the soot.
    float grain = DtFastFbmReach(uv, SootCells(0.03, 0.03), 14u, 6, reach, 0.6);

    // Smoke goes up the wall: trails of thicker soot, long and narrow, wandering as they rise.
    float2 rise = uv + 0.02 * DtFastNoise2(uv, SootCells(0.2, 0.2), 22u) / _Tile.xy;
    float trail = (0.5 * DtFastNoise(rise, SootCells(0.028, 0.5), 26u) + 0.25 * DtFastNoise(rise, SootCells(0.014, 0.25), 27u)) * _Look.y;
    // Soot builds up in the joints and thins on the stones' crowns.
    float2 broad = DtFastNoise2(uv, SootCells(0.25, 0.25), 58u);
    float rubbed = smoothstep(0.1, 0.45, 0.6 * broad.x + 0.4 * (0.5 - _Look.x));
    float thick = _Look.x * 1.2 + 0.7 * trail + 0.2 - smoothstep(0.35, 1.0, face) * (0.25 * (0.5 + 0.5 * h3) + 0.45 * rubbed);

    float2 mottle = DtFastNoise2(uv, SootCells(0.04, 0.04), 30u);
    // The height in metres. Every term is continuous across a border: a step is a spike in its slope.
    float height = _Look.w * (0.016 + 0.004 * h2) * face + 0.0018 * saturate(thick)
        + (0.0035 * DtFastNoise(uv + warp / _Tile.xy, SootCells(0.07, 0.07), 18u) + 0.0018 * mottle.y) * (0.5 + 0.5 * face) + 0.0012 * grain;

    // The stone under the soot: each stone its own shade, mortar between.
    float3 rock = _Stone.rgb * (0.65 + 0.7 * stone.value) * (0.85 + 0.2 * mottle.x + 0.25 * grain);
    float3 under = lerp(_Mortar.rgb * (0.8 + 0.3 * mottle.y + 0.3 * grain), rock, smoothstep(0.05, 0.5, face));

    // Soot: how much of it, in a velvet layer with a faint grain that smears up the wall.
    float smear = 0.5 * DtFastNoise(uv, SootCells(0.012, 0.09), 42u) + 0.25 * DtFastNoise(uv, SootCells(0.006, 0.045), 43u);
    float cover = smoothstep(0.35, 0.95, thick + 0.2 * smear);
    float3 soot = _Soot.rgb * (0.7 + 0.9 * smear + 0.4 * grain);
    float3 colour = lerp(under, soot, cover);

    // Creosote has run down in drips and pooled: black glaze, wet looking, over the soot.
    float glaze = 0.0;
    [branch] if (_Look.z > 0.001) {
        float drip = 0.5 * DtFastNoise(rise, SootCells(0.03, 0.3), 54u) + 0.25 * DtFastNoise(rise, SootCells(0.015, 0.15), 55u);
        glaze = smoothstep(0.1, 0.3, drip + 0.5 * (_Look.z - 0.3)) * cover;
    }
    colour *= 1.0 - 0.45 * glaze;
    float smoothness = lerp(lerp(0.22, 0.07, cover), 0.55, glaze);
    // A glaze is wet and smooth: it fills the grain, which would sparkle on it.
    height -= 0.001 * grain * glaze;

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps.
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far) / (1.0 + 100.0 * max(reach - 0.003, 0.0));

    // Where one pixel holds many stones, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);
    smoothness = lerp(smoothness, 0.14, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = smoothness;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = lerp(0.75, 1.0, saturate(face + 0.4 * far));
    surface.alpha = 1.0;
}

#endif
