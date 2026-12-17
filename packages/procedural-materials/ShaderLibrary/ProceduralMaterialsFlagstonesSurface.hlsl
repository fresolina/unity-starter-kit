// The surface of "Procedural Materials/Flagstones Lit": FlagstoneGenerator's floor of split stone worked out in every pixel, with
// no texture read. Irregular slabs, some split in two, worn flat, with cracks, damp and moss, and gritty earth in the joints.
// The layout is the baked one in kind, not in detail. The normal is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_FLAGSTONES_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_FLAGSTONES_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of this many metres, both ways.
#define FlagCells(metres) max((int2)round(_Tile.xy / (metres)), 1)

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel. Flags of half a metre fade out as it grows.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.05, 0.15, reach);
    uv = frac(uv);
    float rough = _Look.x;

    // Split stone has no straight edges.
    float2 warp = 0.5 * DtFastNoise2(uv, FlagCells(0.16), 11u) + 0.2 * DtFastNoise2(uv, FlagCells(0.06), 13u)
        + 0.09 * DtFastNoise2(uv, FlagCells(0.022), 15u);
    float2 bent = uv + warp * (0.012 + 0.03 * rough) / _Tile.xy;
    DtFastCell flag = DtFastVoronoi(bent, FlagCells(_Stone.x), 0.85, 21u);
    float2 local = (bent - flag.centre) * _Tile.xy;
    float3 h = frac(flag.value * float3(17.0, 263.0, 71.0) + float3(0.37, 0.71, 0.13));

    // Some flags are split in two, by a line near their middle. A pixel's own flag only: the split ends at its border.
    float edge = flag.edge;
    float part = 0.0;
    if (h.y < 0.3) {
        float angle = h.z * 3.14159265;
        float side = dot(local, float2(cos(angle), sin(angle))) - (h.x - 0.5) * 0.04;
        edge = min(edge, abs(side));
        part = side > 0.0 ? 1.0 : 0.0;
    }
    h = frac(h * float3(7.31, 3.17, 5.79) + part * float3(0.43, 0.71, 0.19));

    float2 broad = DtFastNoise2(uv, FlagCells(0.14), 45u);
    float2 mottle = DtFastNoise2(uv, FlagCells(0.05), 47u);
    float half_ = 0.5 * _Stone.y * (0.75 + 0.8 * saturate(0.5 + 0.75 * broad.y));
    float into = edge - half_;
    float face = smoothstep(-0.0015 - 0.5 * reach, 0.0025 + 0.5 * reach, into);

    // Grain of the stone and the grit, strongest in its finest sizes, down to the size of a pixel; and flecks of a light mineral
    // and a dark one.
    float grain = DtFastFbmReach(uv, FlagCells(0.014), 44u, 5, reach, 0.75);
    // Looked up where the mottling has moved the point to, or the grid of their cells would show.
    float2 flecked = uv + mottle * 0.006 / _Tile.xy;
    float light = DtFastDots(flecked, FlagCells(0.004), 46u, 0.2, 0.3, reach);
    float dark = DtFastDots(flecked, FlagCells(0.004), 48u, 0.3, 0.3, reach);

    // A rounded shoulder, a tilt, humps, and layers where the stone split along its bed.
    float shoulder = saturate(into / 0.025);
    shoulder = shoulder * (2.0 - shoulder);
    float layers = 2.0 * DtFastNoise(bent, FlagCells(0.35), 41u) + 0.5 * broad.x + h.z * 4.0;
    float terrace = floor(layers) + smoothstep(0.72, 1.0, frac(layers));
    float stoneHeight = -_Stone.z * (1.0 - shoulder) + dot(local, (h.xy - 0.5) * 0.035 * rough) + (h.z - 0.5) * 0.006
        + rough * (0.0035 * broad.x + 0.0028 * abs(mottle.x) + 0.0013 * (terrace - 3.0 * h.z)) + 0.0014 * grain - 0.0004 * dark;

    // Cracks across a flag: where a broad noise crosses zero, here and there. Its distance in metres from the noise's steepness.
    DtFastLine crackLine = (DtFastLine)0;
    [branch] if (h.x * 0.97 < _Look.y) {
        float wander = 0.5 * DtFastNoise(bent, FlagCells(0.55), 51u) + 0.25 * DtFastNoise(bent, FlagCells(0.27), 52u)
            + 0.11 * broad.y + 0.011 * mottle.y;
        crackLine = DtFastStripe(abs(wander) / 2.2, 0.0025, 0.0015, reach);
        crackLine.cover *= saturate(0.6 + 2.5 * DtFastNoise(uv, FlagCells(0.25), 57u)) * face;
    }
    float crack = crackLine.shape * crackLine.cover;
    stoneHeight -= 0.003 * crack;

    float gritHeight = -_Stone.z + 0.0016 * mottle.y + 0.0014 * grain;
    float height = lerp(gritHeight, max(stoneHeight, gritHeight), face);

    // The stone: each flag its own shade, some of another rock, weathered ochre in patches and grained.
    float3 rock = lerp(_DarkStone.rgb, _LightStone.rgb, h.x);
    if (h.y < _Stone.w) {
        rock = lerp(rock, _WarmStone.rgb, 0.85);
    }
    rock *= (1.0 + 0.2 * broad.y + 0.14 * mottle.x + 0.6 * grain + 0.45 * light) * (1.0 - 0.55 * dark);
    rock = lerp(rock, rock * float3(1.3, 1.12, 0.86), saturate(0.9 * broad.x + 0.5 * mottle.y));
    rock *= (0.8 + 0.4 * h.z) * (1.0 + 0.1 * saturate(into / 0.15));

    float3 colour = rock;
    float smoothness = 0.1 + 0.25 * saturate(grain - 0.05) + 0.15 * light;
    [branch] if (face < 1.0) {
        // Grit: earth with sand and small stones in it.
        float crumbs = DtFastNoise(uv, FlagCells(0.006), 210u) * (1.0 - smoothstep(0.0015, 0.004, reach));
        float pebble = DtFastDots(uv, FlagCells(0.012), 214u, 0.35, 0.3, reach);
        float3 grit = _Grit.rgb * (1.0 + 0.25 * mottle.y + 0.45 * crumbs + 0.5 * pebble + 0.3 * grain);
        colour = lerp(grit, rock, face);
        smoothness = lerp(0.03, smoothness, face);
    }
    colour *= 1.0 - 0.55 * crack;

    // Damp: dark, faintly green patches.
    float damp = 0.0;
    [branch] if (_Look.z > 0.001) {
        float wet = 0.5 * DtFastNoise(uv, FlagCells(0.7), 220u) + 0.25 * DtFastNoise(uv, FlagCells(0.35), 221u) + 0.12 * broad.x;
        damp = _Look.z * smoothstep(-0.1, 0.2, wet + 0.3 * _Look.z - 0.12);
    }
    colour *= lerp(1.0, float3(0.48, 0.52, 0.42), damp);
    smoothness += 0.34 * damp;

    // Moss: in the joints, and in ragged patches over the edges next to them.
    [branch] if (_Look.w > 0.001 && into < 0.042) {
        float patches = 0.5 * DtFastNoise(uv, FlagCells(0.5), 230u) + 0.25 * DtFastNoise(uv, FlagCells(0.25), 231u)
            + 0.25 * mottle.x + 0.15 * grain;
        float lower = 0.55 - 0.8 * _Look.w;
        float moss = smoothstep(lower, lower + 0.14, patches - 0.55 * saturate(into / 0.03)) * smoothstep(0.042, 0.012, into);
        [branch] if (moss > 0.0) {
            float speckle = DtFastFbmReach(uv, FlagCells(0.006), 240u, 2, reach, 0.4);
            colour = lerp(colour, float3(0.045, 0.085, 0.016) * (1.0 + 1.5 * speckle), moss);
            smoothness = lerp(smoothness, 0.03, moss);
            height += 0.0015 * moss * (1.0 + speckle);
        }
    }

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps.
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far) / (1.0 + 100.0 * max(reach - 0.003, 0.0));

    // Where one pixel holds many flags, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);
    smoothness = lerp(smoothness, 0.12, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = smoothness;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = lerp(0.7, 1.0, saturate(face * (1.0 - 0.6 * crack) + far));
    surface.alpha = 1.0;
}

#endif
