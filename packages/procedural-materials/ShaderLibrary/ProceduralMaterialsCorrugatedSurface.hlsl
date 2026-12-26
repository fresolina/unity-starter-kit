// The surface of "Procedural Materials/Corrugated Lit": CorrugatedGenerator's waved sheets worked out in every pixel, with no
// texture read. Zinc gone dull, laid sheet over sheet, with nails on every other crest and rust that spreads from the laps and
// runs down (towards smaller V) from the nails. The sheets and the rows of nails lie as the baked ones do, the rest is like them in kind.
// The waves' slope is worked out, and fades before a pixel is as wide as a wave, or it would make a moire; the slope of the
// small relief comes from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_CORRUGATED_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_CORRUGATED_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of x by y metres.
#define CorrugatedCells(x, y) max((int2)round(_Tile.xy / float2(x, y)), 1)

// Two noises, each -1 to 1, a cell for each unit of x. They do not repeat with the tile, or a roof would show the same large patches
// every sheet or two.
float2 CorrugatedNoise2(float2 x, uint salt) {
    float2 cell = floor(x);
    float2 f = x - cell;
    f = f * f * (3.0 - 2.0 * f);
    int2 i = (int2)cell;
    return lerp(lerp(DtFast2(i, salt), DtFast2(i + int2(1, 0), salt), f.x),
        lerp(DtFast2(i + int2(0, 1), salt), DtFast2(i + int2(1, 1), salt), f.x), f.y) * 2.0 - 1.0;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel, and those across and along the waves: a roof seen along its waves shows them for long.
    float reach = max(length(dmx), length(dmy));
    float2 wide = float2(length(float2(dmx.x, dmy.x)), length(float2(dmx.y, dmy.y)));
    float far = smoothstep(0.03, 0.09, reach);
    float2 tile = floor(uv);
    uv -= tile;

    // The waves. A crest is where u times their number is whole.
    float pitch = _Tile.x / _Waves.x;
    float s, c;
    sincos(6.2831853 * frac(uv.x * _Waves.x), s, c);
    float shown = 1.0 - smoothstep(0.12 * pitch, 0.42 * pitch, wide.x);
    float crest = 0.5 + 0.5 * c * shown;
    float waveSlope = -3.14159265 * _Waves.y / pitch * s * shown;

    // The sheet: metres from its left edge and above its lower one, which lie over its neighbours, and to the next ones'. Sheets
    // of other tiles have tones of their own.
    float sheetX = (uv.x * _Waves.x + 0.25) / _Waves.z;
    float column = floor(sheetX);
    float2 jitter = DtFast2(int2(column >= 2.0 ? 0 : (int)column, 0), 5u);
    float left = (sheetX - column) * _Waves.z * pitch;
    float right = _Waves.z * pitch - left;
    float rise = uv.y - 0.5 - 0.004 * (jitter.x - 0.5);
    float above = frac(rise) * _Tile.y;
    float below = _Tile.y - above;
    float2 tone = DtFast2(int2(tile.x * 2.0 + column, tile.y + floor(rise)), 6u);

    float2 broad = CorrugatedNoise2(m / float2(0.17, 0.34), 42u);
    float2 mid = DtFastNoise2(uv, CorrugatedCells(0.06, 0.09), 2u);
    float2 small = DtFastNoise2(uv, CorrugatedCells(0.024, 0.024), 46u);
    float2 w = m + 0.03 * broad + 0.012 * mid;
    float grain = DtFastFbmReach(uv, CorrugatedCells(0.012, 0.012), 21u, 4, reach, 0.6);

    // The small relief, in metres: a sheet stands a little off the one it lies on.
    float ramp = max(0.0012, 1.5 * reach);
    float relief = 0.0013 * saturate(left / ramp) * (1.0 - smoothstep(0.0, 1.6 * pitch, left))
        + 0.0013 * saturate(above / ramp) * (1.0 - smoothstep(0.0, 0.16, above)) + 0.0005 * broad.y;

    // Shallow round dents, one to a cell at most, inside it.
    [branch] if (_Look.z > 0.001) {
        float2 x = m / 0.24;
        float2 cell = floor(x);
        float3 h = DtFast3((int2)cell, 10u);
        float2 p = (x - cell - (0.42 + 0.16 * h.xy)) * 0.24 + 0.006 * mid;
        float radius = 0.04 + 0.045 * h.z;
        float inside = saturate(1.0 - dot(p, p) / (radius * radius));
        relief -= 0.0035 * _Look.z * inside * inside * (0.4 + 0.6 * h.z);
    }

    // Nails on every other crest, one row just above the sheets' lower edges, and the rust that runs down from the one above.
    float washer = 0.0, head = 0.0, halo = 0.0, trail = 0.0;
    [branch] if (_Look.w > 0.001) {
        float rows = max(round(_Tile.y / 0.6), 1.0);
        float2 spacing = float2(2.0 * pitch, _Tile.y / rows);
        float2 at = float2(uv.x * _Waves.x * 0.5, (uv.y - 0.5 - 0.045 / _Tile.y) * rows);
        float across = floor(at.x + 0.5), row = floor(at.y + 0.5), over = ceil(at.y);
        // Counted on from tile to tile.
        int2 first = (int2)round(tile * float2(_Waves.x * 0.5, rows));
        float3 h = DtFast3(first + int2((int)across, (int)row), 7u);
        float2 p = (at - float2(across, row)) * spacing - 0.006 * (h.yz - 0.5);
        float away = length(p);
        // A nail narrower than a pixel is spread over about one and keeps its area.
        float blur = 0.8 * reach;
        float seen = sqrt(0.0115 * 0.0115 + blur * blur);
        float soft = max(0.001, blur);
        float kept = 0.0115 * 0.0115 / (seen * seen) * step(h.x, _Look.w);
        washer = kept * (1.0 - smoothstep(seen - soft, seen + soft, away));
        head = kept * (1.0 - smoothstep(0.0054 - soft, 0.0054 + soft, away)) * (1.0 - smoothstep(0.002, 0.006, reach));
        halo = kept * (1.0 - smoothstep(0.008, 0.032 + blur, away));
        relief += (0.0012 * washer + 0.0025 * head * sqrt(saturate(1.0 - away * away / (0.0064 * 0.0064))))
            * (1.0 - smoothstep(0.002, 0.006, reach));

        [branch] if (_Look.y > 0.001) {
            int2 cell = first + int2((int)across, (int)over);
            float3 k = DtFast3(cell, 7u);
            float2 l = DtFast2(cell, 8u);
            float down = (over - at.y) * spacing.y;
            float side = (at.x - across) * spacing.x - 0.006 * (k.y - 0.5) + 0.006 * smoothstep(0.0, 0.08, down) * (mid.x + small.x);
            float half_ = 0.0055 + 0.016 * down * l.y;
            float run = lerp(0.12, 0.52, l.x);
            DtFastLine line_ = DtFastStripe(abs(side), half_, 0.6 * half_, wide.x);
            trail = step(k.x, _Look.w) * line_.shape * line_.cover * (1.0 - smoothstep(0.1 * run, run, down))
                * smoothstep(0.0, 0.004, down);
        }
    }

    // Dirt that water has left down the sheet, more of it in the waves.
    float runs = 0.5 * DtFastNoise(uv + float2(0.006, 0.0) * mid / _Tile.xy, CorrugatedCells(0.025, 0.6), 26u) + 0.12 * small.y;
    float dirt = _Look.y * saturate(0.35 + 1.3 * runs) * lerp(1.0, 0.45, crest);

    // Rust breaks out in ragged patches, first at the laps and at the sheets' lower edges, and runs down from the lap above.
    float rust = 0.0;
    [branch] if (_Look.x > 0.001) {
        float patches = 0.5 * CorrugatedNoise2(w / float2(0.17, 0.34), 43u).x + 0.25 * CorrugatedNoise2(w / float2(0.085, 0.17), 44u).x
            + 0.1 * mid.y + 0.13 * small.x + 0.12 * grain;
        float edges = 0.42 * (1.0 - smoothstep(0.0, 0.22, above)) + 0.3 * (1.0 - smoothstep(0.0, 0.1, below))
            + 0.16 * (1.0 - smoothstep(0.0, 0.07, min(left, right)));
        edges += 0.3 * _Look.y * saturate(0.4 + 1.6 * runs) * (1.0 - smoothstep(0.05, 0.7, below));
        float level = lerp(0.62, -0.38, _Look.x);
        rust = smoothstep(level - 0.1, level + 0.18, patches + edges);
    }
    rust = max(rust, saturate(1.4 * _Look.y) * trail * saturate(0.75 + 0.4 * small.y + 0.4 * grain));
    rust = max(rust, halo * 0.7 * saturate(_Look.x + _Look.y));
    relief += rust * (0.0001 + 0.0002 * grain);

    // Zinc that weather has dulled in clouds, with the faint crystals that it set in.
    float worn = smoothstep(-0.35, 0.3, 0.5 * CorrugatedNoise2(w / float2(0.2, 0.4), 86u).x + 0.2 * mid.x + 0.1 * small.y
        + 0.3 * (tone.x - 0.5) + 0.06);
    float crystal = 0.0;
    [branch] if (reach < 0.006) {
        crystal = (DtFastVoronoi(uv, CorrugatedCells(0.014, 0.014), 0.9, 90u).value - 0.5) * (1.0 - smoothstep(0.002, 0.006, reach));
    }
    float3 colour = lerp(_Zinc.rgb, _Dull.rgb, worn) * (1.0 + 0.16 * (tone.x - 0.5) + 0.1 * crystal * (1.0 - 0.6 * worn)
        + 0.07 * grain);
    float metal = lerp(0.8, 0.55, worn);
    float smoothness = lerp(0.52, 0.38, worn) + 0.06 * (tone.y - 0.5) + 0.05 * crystal * (1.0 - worn);
    colour *= lerp(1.0, float3(0.72, 0.68, 0.62), 0.6 * dirt);
    metal *= 1.0 - 0.3 * dirt;
    smoothness -= 0.08 * dirt;

    // Lead washers and iron heads.
    colour = lerp(colour, _Dull.rgb * lerp(0.75, 0.6, head), washer);
    smoothness = lerp(smoothness, 0.34, washer);

    // Rust is grainy: old rust dark brown, new rust orange.
    rust *= 1.0 - 0.35 * washer;
    [branch] if (rust > 0.0) {
        float age = 0.5 * CorrugatedNoise2(w / float2(0.09, 0.16), 102u).x + 0.15 * mid.y;
        float3 skin = _Rust.rgb * (1.0 + 0.12 * small.x + 0.3 * grain)
            * lerp(float3(0.66, 0.6, 0.58), float3(1.22, 1.15, 0.95), smoothstep(-0.3, 0.3, age));
        colour = lerp(colour, skin, rust);
        metal *= 1.0 - rust;
        smoothness = lerp(smoothness, 0.17, rust);
    }

    // The shadow under the edge of the sheet that lies over this one.
    DtFastLine side_ = DtFastStripe(right, 0.0027, 0.0018, wide.x);
    DtFastLine lower = DtFastStripe(below, 0.003, 0.002, wide.y);
    float lip = max(side_.shape * side_.cover, lower.shape * lower.cover);
    colour *= 1.0 - 0.55 * lip;
    smoothness = lerp(smoothness, 0.17, 0.6 * lip);

    // The slope of the small relief across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(relief), ddy(relief));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps, and leaves the surface rougher.
    float flat_ = 1.0 / (1.0 + 150.0 * max(reach - 0.002, 0.0));
    slope = clamp(slope, -1.0, 1.0) * (1.0 - far) * flat_;
    slope.x += waveSlope;

    // Where one pixel holds many patches, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);
    metal = lerp(metal, 0.62 * (1.0 - _Waves.w), far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.metallic = metal;
    // Waves too narrow to see are roughness.
    surface.smoothness = saturate(smoothness - 0.05 * (1.0 - flat_) - 0.2 * (1.0 - shown));
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0 - 0.22 * (1.0 - crest);
    surface.alpha = 1.0;
}

#endif
