// The surface of "Procedural Materials/Earth Lit": EarthGenerator's earth worked out in every pixel, with no texture read. Trodden
// soil with clods and grit, pebbles, gravel, loose straws, roots through a dug face, the strokes of the spade that dug it, larger
// stones buried in it, damp patches and puddles, each behind its own switch. The layout is the baked one in kind, not in detail. The
// normal is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_EARTH_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_EARTH_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of x by y metres.
#define EarthCells(x, y) max((int2)round(_Tile.xy / float2(x, y)), 1)

// Water stands at this height, in basins that sink the ground where they lie.
static const float EarthWaterLevel = -0.007;

// What lies on the soil at the pixel.
struct EarthTop {
    float rise;         // metres above the soil
    float cover;        // how much of the pixel pebbles and stones take, 0 to 1
    float shade;
    float gravel;       // 1 where it is a stone of gravel
    float buried;       // 1 where it is a larger stone, partly buried
};

// 1 where a pixel can show a feature this many metres wide, 0 where it cannot.
float EarthShows(float size, float reach) {
    return 1.0 - smoothstep(0.35 * size, 0.8 * size, reach);
}

// One layer of pebbles, at most one in each cell of a size in metres and inside it. p is the uv, bent for ragged outlines.
void EarthPebbles(float2 p, float cell, float share, uint salt, float reach, inout EarthTop top) {
    int2 count = EarthCells(cell, cell);
    float2 size = _Tile.xy / count;
    float2 at = p * count;
    int2 id = DtWrapOnce((int2)floor(at), count);
    float3 h = DtFast3(id, salt);
    float3 k = DtFast3(id, salt + 1u);
    [flatten] if (h.x <= share) {
        float2 d = (frac(at) - 0.4 - 0.2 * h.yz) * size;
        float2 axis;
        sincos(k.x * 6.2831853, axis.y, axis.x);
        d = float2(dot(d, axis), dot(d, float2(-axis.y, axis.x)));
        float radius = cell * (0.1 + 0.28 * k.y * k.y);
        float r = length(d / float2(1.0, 0.55 + 0.4 * k.z)) / radius;
        float soft = reach / radius;
        float cover = smoothstep(1.0 + soft, 1.0 - soft, r) * EarthShows(2.0 * radius, reach);
        float rise = radius * 0.4 * saturate(1.0 - r * r);
        [flatten] if (cover > 0.0 && rise >= top.rise) {
            top.rise = rise;
            top.shade = frac(k.x * 17.0 + h.x * 5.0);
            top.cover = max(top.cover, cover);
        }
    }
}

// Gravel: stones heaped against one another, a scatter of which each cell is a stone or, by the share, a hole.
void EarthStones(float2 p, float cell, float lift, uint salt, float reach, inout EarthTop top) {
    DtFastCell s = DtFastVoronoi(p, EarthCells(cell, cell), 0.9, salt);
    float value = frac(s.value * 7.31);
    [flatten] if (value < _More.x) {
        float from = length((p - s.centre) * _Tile.xy);
    float inside = min(s.edge - 0.0006, cell * (0.42 + 0.26 * s.value) - from);
    float dome = saturate(inside / (cell * 0.4));
        float rise = lift * (0.4 + 1.2 * s.value) + cell * 0.17 * dome * (2.0 - dome);
        float cover = smoothstep(-0.6 * reach, 0.0008 + 1.4 * reach, inside);
        [flatten] if (cover > 0.0 && rise > top.rise) {
            top.rise = lerp(top.rise, rise, cover);
            top.shade = frac(s.value * 31.0);
            top.cover = max(top.cover, cover);
            top.gravel = 1.0;
        }
    }
}

// Larger stones partly buried in the earth, 3 to 12 cm across: at most one in each cell of 17 cm and inside it.
void EarthBuried(float2 p, float reach, inout EarthTop top) {
    int2 count = EarthCells(0.17, 0.17);
    float2 size = _Tile.xy / count;
    float2 at = p * count;
    int2 id = DtWrapOnce((int2)floor(at), count);
    float3 h = DtFast3(id, 720u), k = DtFast3(id, 721u);
    [flatten] if (h.x < _More.w * 0.5) {
        float2 d = (frac(at) - 0.37 - 0.26 * h.yz) * size;
        float2 axis;
        sincos(k.x * 6.2831853, axis.y, axis.x);
        d = float2(dot(d, axis), dot(d, float2(-axis.y, axis.x)));
        float radius = 0.015 + 0.045 * k.y;
        d /= radius * float2(1.0, 0.6 + 0.35 * k.z);
        // Flats on its sides, as a broken stone has.
        float r = max(length(d), max(abs(d.x + 0.45 * d.y), abs(d.y - 0.4 * d.x)) * 1.02);
        float soft = (0.0006 + reach) / radius;
        float cover = smoothstep(1.0 + soft, 1.0 - soft, r) * EarthShows(2.0 * radius, reach);
        float rise = 0.002 + radius * 0.3 * saturate(1.0 - r * r * r * r);
        [flatten] if (cover > 0.0 && rise >= top.rise) {
            top.rise = rise;
            top.shade = frac(k.x * 23.0 + h.y * 7.0);
            top.cover = max(top.cover, cover);
            top.gravel = 0.0;
            top.buried = 1.0;
        }
    }
}

// The strokes of a spade down a dug face, one to a cell and reaching over the next ones, each leaning a little its own way:
// shallow scoops, deepest near their lower ends, of which the deepest at a place is the one that shows. p is the uv. Returns how
// deep it is cut in metres; face is 1 on a smooth cut, lip 1 on the crumbs pushed up at a stroke's lower end. The cells are
// so large that a stroke ends within a cell of its cell's middle: the four nearest are all that reach a pixel.
float EarthSpade(float2 p, float reach, out float face, out float lip) {
    int2 count = EarthCells(0.16, 0.26);
    float2 size = _Tile.xy / count;
    float2 at = p * count;
    int2 first = (int2)floor(at - 0.5);
    float cut = 0.0;
    face = 0.0;
    lip = 0.0;
    [unroll] for (int j = 0; j <= 1; j++) {
        [unroll] for (int i = 0; i <= 1; i++) {
            int2 c = first + int2(i, j);
            int2 id = DtWrapOnce(c, count);
            float3 h = DtFast3(id, 700u), k = DtFast3(id, 701u);
            float2 d = (at - c - 0.5 - 0.4 * (h.xy - 0.5)) * size;
            float2 axis;
            sincos(0.06 + 0.26 * (h.z - 0.5), axis.y, axis.x);
            d = float2(dot(d, axis), dot(d, float2(-axis.y, axis.x)));
            // Half as wide and as tall as the cut: 12 to 18 cm by 20 to 30.
            float2 wide = float2(0.06 + 0.03 * k.x, 0.1 + 0.05 * k.y);
            d /= wide;
            // 0 at the stroke's upper end, 1 at its lower one, whose edge is no sharper than a pixel.
            float t = 0.5 - 0.5 * d.y;
            float soft = reach / wide.y;
            float across = saturate(1.0 - d.x * d.x * (0.4 + 0.6 * d.x * d.x));
            float deep = (0.011 + 0.008 * k.z) * across * saturate(t) * smoothstep(1.0, 0.84 - soft, t);
            [flatten] if (deep > cut) {
                cut = deep;
                face = saturate(deep / (0.003 + 0.1 * reach)) * smoothstep(0.96, 0.82 - soft, t);
            }
            lip = max(lip, smoothstep(0.88, 0.99, t) * smoothstep(1.12, 1.01, t) * smoothstep(0.0, 0.5, across));
        }
    }
    // From afar the cuts are their mean, and the crumbs are gone.
    face = lerp(0.5, face, EarthShows(0.12, reach));
    lip *= EarthShows(0.03, reach);
    return cut;
}

// Loose straws, at most one in each cell of 14 cm and inside it: how much of the pixel one takes, and its shade.
float EarthStraws(float2 p, float reach, out float shade) {
    int2 count = EarthCells(0.14, 0.14);
    float2 size = _Tile.xy / count;
    float2 at = p * count;
    int2 id = DtWrapOnce((int2)floor(at), count);
    float3 h = DtFast3(id, 300u), k = DtFast3(id, 301u);
    float2 d = (frac(at) - 0.43 - 0.14 * h.yz) * size;
    float2 axis;
    sincos(k.x * 6.2831853, axis.y, axis.x);
    float half_ = 0.02 + 0.04 * k.y;
    float away = length(d - axis * clamp(dot(d, axis), -half_, half_));
    DtFastLine line_ = DtFastStripe(away, 0.0009 + 0.0009 * k.z, 0.0007, reach);
    shade = k.z;
    return line_.shape * line_.cover * step(h.x, _Look.y);
}

// One set of roots reaching down: each in a column of its own, wandering, thick here and gone there. p is the uv. Returns how
// far a root rises above the soil, and how much of the pixel it takes.
float EarthRoots(float2 p, float column, float thick, float slant, uint salt, float reach, inout float cover,
    inout float shade) {
    int2 count = EarthCells(column, 0.6);
    float width = _Tile.x / count.x;
    float x = p.x * count.x;
    int first = (int)floor(x - 0.5);
    float rise = 0.0;
    [unroll] for (int i = 0; i <= 1; i++) {
        int c = first + i;
        int2 id = DtWrapOnce(int2(c, 0), count);
        float3 h = DtFast3(id, salt);
        [flatten] if (h.z <= _More.z * 0.9) {
            float2 line_ = float2(h.x, p.y);
            float2 way = DtFastNoise2(line_, int2(1, max(count.y * 2, 1)), salt + 1u);
            // A slant that comes back round with the tile.
            float centre = (c + 0.25 + 0.5 * h.y) * width + 0.045 * way.x + 0.006 * sin(6.2831853 * (p.y * count.y * 9.0 + h.y))
                + slant * 0.09 * sin(6.2831853 * (p.y * count.y * 0.5 + h.x));
            float radius = thick * (0.35 + h.x) * smoothstep(-0.55, 0.05, way.y);
            float away = abs(p.x * _Tile.x - centre);
            float on = smoothstep(radius + reach, radius - reach, away) * step(1e-4, radius);
            float t = saturate(away / max(radius, 1e-4));
            float up = 0.004 + 0.9 * radius * saturate(1.0 - t * t);
            [flatten] if (on > 0.0 && up > rise) {
                rise = up;
                shade = h.y;
                cover = max(cover, on);
            }
        }
    }
    return rise;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.025, 0.08, reach);
    uv = frac(uv);

    float2 ragged = DtFastNoise2(uv, EarthCells(0.02, 0.02), 11u);
    float2 bent = uv + ragged * 0.006 / _Tile.xy;

    // Trodden unevenness, clods and grit.
    float clod = DtFastNoise(uv, EarthCells(0.025, 0.025), 28u);
    float soil = 0.009 * DtFastNoise(uv, EarthCells(0.4, 0.4), 20u) + 0.0035 * DtFastNoise(uv, EarthCells(0.2, 0.2), 21u)
        + 0.003 * DtFastNoise(uv, EarthCells(0.07, 0.07), 24u) + 0.0018 * abs(clod) * EarthShows(0.025, reach);
    float grit = 0.0009 * DtFastNoise(uv, EarthCells(0.005, 0.005), 32u) * EarthShows(0.005, reach)
        + 0.0005 * DtFastNoise(uv, EarthCells(0.0022, 0.0022), 33u) * EarthShows(0.0022, reach);
    // A dug face is rougher: clods and the marks of the spade.
    [branch] if (_More.z > 0.0) {
        soil += _More.z * 0.016 * abs(DtFastNoise(bent, EarthCells(0.16, 0.16), 36u)
            + 0.5 * DtFastNoise(bent, EarthCells(0.08, 0.08), 37u));
    }
    float face = 0.0;
    [branch] if (_Look.w > 0.0) {
        // The cuts are straighter than what is torn: bent by less.
        float lip;
        float cut = EarthSpade(lerp(uv, bent, 0.3), reach, face, lip);
        face *= _Look.w;
        soil = soil * (1.0 - 0.75 * face) - _Look.w * cut + (_Look.w - face) * lip * (0.003 + 0.007 * abs(clod));
        grit *= 1.0 - 0.6 * face;
    }

    EarthTop top = (EarthTop)0;
    [branch] if (_Look.x > 0.0 && _More.x < 0.5) {
        EarthPebbles(bent, 0.09, _Look.x * 0.6, 100u, reach, top);
        EarthPebbles(bent + 0.37, 0.035, _Look.x, 110u, reach, top);
        EarthPebbles(bent + 0.71, 0.012, _Look.x * 0.8, 120u, reach, top);
    }
    [branch] if (_More.x > 0.0) {
        [branch] if (reach < 0.02) {
            EarthStones(bent, 0.032, 0.003, 400u, reach, top);
            // Small stones heaped between and over them, each a layer of pebbles: a second scatter would cost as much again.
            EarthPebbles(bent + 0.53, 0.02, _More.x, 130u, reach, top);
            EarthPebbles(bent + 0.19, 0.016, _More.x, 140u, reach, top);
        } else {
            top.cover = _More.x;
            top.gravel = 1.0;
            top.shade = 0.5;
        }
    }
    [branch] if (_More.w > 0.0) {
        EarthBuried(bent, reach, top);
    }
    float root = 0.0, rootShade = 0.5, rootRise = 0.0;
    [branch] if (_More.z > 0.0) {
        float wide = EarthRoots(bent, 0.31, 0.021, 0.6, 500u, reach, root, rootShade);
        float thin = EarthRoots(bent + 0.13, 0.14, 0.0055, 1.0, 520u, reach, root, rootShade);
        rootRise = max(wide, thin);
    }
    float straw = 0.0, strawShade = 0.5;
    [branch] if (_Look.y > 0.0 && reach < 0.008) {
        straw = EarthStraws(bent, reach, strawShade) * (1.0 - smoothstep(0.004, 0.008, reach));
    }

    float basin = 0.0;
    [branch] if (_More.y > 0.0) {
        float low = 0.65 * DtFastNoise(uv, EarthCells(0.8, 0.8), 600u) + 0.3 * DtFastNoise(uv, EarthCells(0.4, 0.4), 601u)
            + 0.1 * DtFastNoise(uv, EarthCells(0.08, 0.08), 604u);
        basin = smoothstep(-0.1, 0.25, -low - 0.36 + 0.55 * _More.y);
    }

    // The stones of gravel are smoother than the soil.
    float height = soil + grit * (1.0 - 0.7 * top.gravel * top.cover) + lerp(0.0, max(top.rise, rootRise), max(top.cover, root))
        + 0.0015 * straw - 0.018 * basin;
    // Water lies level over what is below it.
    float water = _More.y > 0.0 ? saturate((EarthWaterLevel - height) / (0.0012 + 0.3 * reach)) : 0.0;
    float shore = _More.y > 0.0 ? smoothstep(EarthWaterLevel + 0.005, EarthWaterLevel, height) : 0.0;
    height = water > 0.0 ? max(height, EarthWaterLevel) : height;

    float2 broad = DtFastNoise2(uv, EarthCells(0.55, 0.55), 40u);
    float trodden = saturate((broad.x + 0.45 * DtFastNoise(uv, EarthCells(0.2, 0.2), 41u)) * 1.6 + 0.4);
    float3 colour = lerp(_Soil.rgb, _Dust.rgb, trodden);
    float coarse = DtFastNoise(uv, EarthCells(0.006, 0.006), 45u) * EarthShows(0.006, reach);
    float fine = DtFastNoise(uv, EarthCells(0.0024, 0.0024), 46u) * EarthShows(0.0024, reach);
    float2 mottle = DtFastNoise2(uv, EarthCells(0.09, 0.09), 50u);
    colour *= 1.0 + 0.28 * mottle.x + 0.14 * clod + 0.3 * coarse + 0.3 * fine;
    // Pale and dark grains of sand.
    colour *= 1.0 + 0.7 * saturate((coarse + fine - 0.9) * 2.0) - 0.45 * saturate((-coarse - fine - 0.9) * 2.0);
    float3 pebble = _Pebble.rgb * (0.55 + 0.75 * top.shade) * (1.0 + 0.2 * mottle.y * clod + 0.2 * coarse + 0.15 * fine);
    // Washed stones of several kinds: some brown, a few pale.
    float other = frac(top.shade * 13.0);
    float3 washed = pebble * (other < 0.25 ? float3(1.05, 0.86, 0.68) : (other > 0.9 ? 1.45 : 1.0));
    washed = lerp(washed, _Pebble.rgb * 0.9, 0.45 * smoothstep(0.0008, 0.0028, reach));
    // Dust lies on the pebbles too.
    float3 lying = top.gravel > 0.5 ? lerp(washed, colour, 0.08 + 0.15 * trodden) : lerp(pebble, colour, 0.25 + 0.3 * trodden);
    [branch] if (_More.w > 0.0) {
        // Grey rock, as light as the pebbles, with earth stuck to it.
        float3 rock = dot(_Pebble.rgb, float3(0.2126, 0.7152, 0.0722)) * float3(0.98, 1.0, 1.03) * (0.6 + 0.6 * top.shade)
            * (1.0 + 0.2 * clod * EarthShows(0.025, reach) + 0.2 * coarse + 0.15 * fine);
        lying = lerp(lying, lerp(rock, colour, 0.12 + 0.3 * trodden), top.buried);
    }
    // Earth that a spade has cut is smooth and moist.
    [branch] if (_Look.w > 0.0) {
        face *= 1.0 - max(top.cover, root);
        colour *= 1.0 - 0.12 * face;
    }
    colour = lerp(colour, lying, top.cover);
    float3 wood = _Root.rgb * (0.75 + 0.55 * rootShade) * (1.0 + 0.35 * DtFastNoise(uv, EarthCells(0.006, 0.03), 70u)
        * EarthShows(0.006, reach) + 0.2 * coarse);
    colour = lerp(colour, wood, root);
    colour = lerp(colour, _Straw.rgb * (0.6 + 0.7 * strawShade), straw);
    float damp = _Look.z * smoothstep(-0.05, 0.22, 0.65 * broad.y + 0.3 * DtFastNoise(uv, EarthCells(0.3, 0.3), 60u)
        + 0.2 * _Look.z - 0.1);
    colour *= lerp(1.0, float3(0.5, 0.48, 0.42), damp);
    float smoothness = lerp(0.05, 0.16, top.cover) + 0.35 * damp + 0.13 * face;
    // The shore is wet mud.
    colour *= lerp(1.0, 0.7, shore);
    smoothness = lerp(smoothness, 0.55, shore);
    colour *= lerp(1.0, float3(0.55, 0.52, 0.46), water);
    smoothness = lerp(smoothness, 0.93, water);

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps. Water is level.
    slope = clamp(slope, -1.5, 1.5) * (1.0 - far) * (1.0 - water) / (1.0 + lerp(120.0, 600.0, _More.x) * max(reach - 0.0007, 0.0));

    surface = (SurfaceData)0;
    surface.albedo = lerp(colour, _BaseColor.rgb, far);
    surface.smoothness = smoothness;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0;
    surface.alpha = 1.0;
}

#endif
