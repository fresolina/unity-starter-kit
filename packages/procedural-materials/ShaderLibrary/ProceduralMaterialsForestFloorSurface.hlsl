// The surface of "Procedural Materials/ForestFloor Lit": ForestFloorGenerator's forest floor worked out in every pixel, with no
// texture read. Soil under layers of paired pine needles, with fallen leaves, crooked twigs, cones and clumps of moss. The
// layout is the baked one in kind, not in detail. The normal is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_FOREST_FLOOR_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_FOREST_FLOOR_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of this many metres, both ways.
#define FloorCells(metres) max((int2)round(_Tile.xy / (metres)), 1)

// What lies uppermost at the pixel so far. order is how high it was laid, height how high it reads.
struct FloorTop {
    float order, height, smoothness;
    float3 colour;
};

// Lays a thing over what is there, by the share of the pixel that it covers.
void FloorLay(inout FloorTop top, float order, float cover, float height, float3 colour, float smoothness) {
    [flatten] if (cover > 0.0 && order > top.order) {
        top.order = cover > 0.5 ? order : top.order;
        top.height = lerp(top.height, height, cover);
        top.colour = lerp(top.colour, colour, cover);
        top.smoothness = lerp(top.smoothness, smoothness, cover);
    }
}

// How much of the pixel a thing covers whose half width is width, at a distance from its middle.
float FloorCover(float distance, float width, float reach) {
    return smoothstep(width + 1.7 * reach, width - 1.2 * reach, distance);
}

float2 FloorSegment(float2 p, float2 a, float2 b) {
    float2 pa = p - a, ba = b - a;
    float t = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-12));
    return float2(length(pa - ba * t), t);
}

// One layer of pairs of pine needles joined at their base, a pair to a long cell.
void FloorNeedles(float2 m, float angle, float share, float ground, float lift, uint salt, float reach, inout FloorTop top) {
    DtFastStrand n = DtFastStrands(m, angle, float2(0.058, 0.014));
    float3 h = DtFast3(n.cell, salt);
    float2 g = DtFast2(n.cell, salt + 1u);
    float along = n.s / 0.88 + 0.5;
    float centre = (h.y - 0.5) * 0.003 + (g.x - 0.5) * 0.011 * n.s;
    // The two part from the base towards their tips, each a little curved.
    float spread = (0.0008 + 0.003 * g.y) * saturate(along) + 0.0016 * (h.z - 0.5) * sin(3.14159 * saturate(along));
    float t = n.t - centre;
    float distance = min(abs(t - spread), abs(t + spread * 0.7));
    float width = 0.0008 + 0.0004 * frac(h.x * 13.0);
    float cover = FloorCover(distance, width, reach) * step(along, 1.0) * step(0.0, along) * step(h.x, share);
    float value = frac(g.x * 11.0 + h.y * 3.0);
    float round_ = saturate(1.0 - distance / width);
    float order = lift + 0.0008 * round_ + 0.0008 * frac(h.x * 7.0);
    float3 colour = lerp(_Needle.rgb, _OldNeedle.rgb, smoothstep(0.25, 0.75, value)) * (0.7 + 0.55 * frac(value * 7.0));
    FloorLay(top, ground + order, cover, ground + lift * 0.45 + 0.0006 * round_, colour, 0.16);
}

// A fallen leaf, at most one to a cell and inside it, broad near the stem and pointed at the tip, with a midrib and side veins.
void FloorLeaves(float2 uv, float share, float ground, float reach, float spots, inout FloorTop top) {
    int2 count = FloorCells(0.09);
    float2 size = _Tile.xy / count;
    float2 at = uv * count;
    int2 id = DtWrapOnce((int2)floor(at), count);
    float3 h = DtFast3(id, 200u), g = DtFast3(id, 201u);
    float2 q = (frac(at) - 0.4 - 0.2 * h.yz) * size;
    float half_ = 0.018 + 0.015 * g.y;
    [branch] if (h.x <= share && dot(q, q) < 0.0025) {
        float2 along;
        sincos(g.x * 6.2831853, along.y, along.x);
        float2 p = float2(dot(q, along), dot(q, float2(-along.y, along.x)));
        float u = p.x / half_;
        float wide = half_ * (0.55 + 0.25 * g.z) * sqrt(saturate(1.0 - u * u)) * (1.0 - 0.3 * u)
            * (1.0 + 0.022 * sin(u * 38.0 + h.y * 6.0));
        float leaf = FloorCover(abs(p.y), wide, reach) * step(abs(u), 1.0);
        float stem = FloorCover(FloorSegment(p, float2(-half_ - 0.008, 0.0), float2(-half_, 0.0)).x, 0.0009, reach);
        float across = p.y / max(wide, 1e-4);
        float vein = saturate(1.0 - abs(p.y) / (0.0009 + reach));
        float side = frac((p.x - abs(p.y) * 1.1) / 0.0085);
        vein = max(vein, saturate(1.0 - min(side, 1.0 - side) / (0.09 + reach * 100.0)) * 0.7);
        float value = frac(g.x * 5.0 + h.x * 3.0);
        float order = 0.0075 + 0.005 * g.y;
        float tilt = (g.z - 0.5) * 0.14 * p.x;
        float rim = min(wide - abs(p.y), (1.0 - abs(u)) * half_);
        float body = 0.003 + 0.002 * g.y + 0.003 * across * across * (0.3 + g.z) + tilt;
        float3 colour = lerp(_Leaf.rgb, _OldLeaf.rgb, smoothstep(0.3, 0.7, value)) * (0.8 + 0.35 * frac(value * 13.0));
        colour = lerp(colour, colour * float3(0.55, 0.45, 0.4), spots * 0.8) * (1.0 + 0.55 * vein);
        FloorLay(top, ground + order + tilt, max(leaf, stem),
            ground + lerp(0.0012, max(body, 0.0) * smoothstep(0.0, 0.008, rim) + 0.00025 * vein, leaf), colour, 0.2);
    }
}

// A fallen twig: a crooked stick of three parts with a side branch, at most one to a cell and inside it.
void FloorTwigs(float2 uv, float share, float ground, float reach, float grit, inout FloorTop top) {
    int2 count = FloorCells(0.33);
    float2 size = _Tile.xy / count;
    float2 at = uv * count;
    int2 id = DtWrapOnce((int2)floor(at), count);
    float3 h = DtFast3(id, 300u), g = DtFast3(id, 301u);
    float2 p = (frac(at) - 0.42 - 0.16 * h.yz) * size;
    [branch] if (h.x <= share && dot(p, p) < 0.02) {
        float radius = 0.0022 + 0.003 * g.y * g.y;
        float angle = g.x * 6.2831853;
        float part = 0.04 + 0.03 * g.z;
        float2 joint = -float2(cos(angle), sin(angle)) * part * 1.5;
        float3 b = DtFast3(id, 302u);
        float distance = 1e9, thick = radius, side = 1e9;
        [unroll] for (int k = 0; k < 3; k++) {
            float turn = k == 0 ? b.x : (k == 1 ? b.y : b.z);
            angle += (turn - 0.5) * 0.9;
            float2 next = joint + float2(cos(angle), sin(angle)) * part;
            float d = FloorSegment(p, joint, next).x;
            [flatten] if (d < distance) {
                distance = d;
                thick = radius * (1.0 - 0.18 * k);
            }
            // A side branch from the middle part's middle.
            [flatten] if (k == 1) {
                float fork = angle + (b.x < 0.5 ? 0.8 : -0.8);
                float2 from = (joint + next) * 0.5;
                side = FloorSegment(p, from, from + float2(cos(fork), sin(fork)) * part * (0.5 + b.y)).x;
            }
            joint = next;
        }
        float3 colour = _Twig.rgb * (0.8 + 0.45 * b.y) * (1.0 + 0.3 * grit);
        float round_ = saturate(1.0 - distance * distance / (thick * thick));
        FloorLay(top, 0.0145 + 2.0 * thick, FloorCover(distance, thick, reach), ground + (1.2 * thick + 0.001) * round_, colour, 0.1);
        float thin = thick * 0.55;
        round_ = saturate(1.0 - side * side / (thin * thin));
        FloorLay(top, 0.014 + 1.2 * thick, FloorCover(side, thin, reach), ground + (0.7 * thick + 0.001) * round_, colour, 0.1);
    }
}

// Cones: an egg of overlapping scales, at most one to a cell and inside it.
void FloorCones(float2 uv, float share, float ground, float reach, inout FloorTop top) {
    int2 count = FloorCells(0.4);
    float2 size = _Tile.xy / count;
    float2 at = uv * count;
    int2 id = DtWrapOnce((int2)floor(at), count);
    float3 h = DtFast3(id, 400u), g = DtFast3(id, 401u);
    float2 q = (frac(at) - 0.25 - 0.5 * h.yz) * size;
    float half_ = 0.022 + 0.014 * g.y;
    [branch] if (h.x <= share && dot(q, q) < half_ * half_) {
        float2 along;
        sincos(g.x * 6.2831853, along.y, along.x);
        float2 p = float2(dot(q, along), dot(q, float2(-along.y, along.x)));
        float u = p.x / half_;
        float wide = half_ * 0.52 * sqrt(saturate(1.0 - u * u)) * (1.0 - 0.18 * u);
        float cover = FloorCover(abs(p.y), wide, reach) * step(abs(u), 1.0);
        float v = clamp(p.y / max(wide, 1e-4), -1.0, 1.0);
        // The scales: a diamond lattice wrapped round the egg.
        float turn = asin(v) * 1.3;
        float2 f = frac(float2(u * 3.4 + turn, u * 3.4 - turn)) - 0.5;
        float tip = saturate(1.0 - 2.0 * max(abs(f.x), abs(f.y)));
        float lip = saturate((f.x + f.y) * 1.6);
        float dome = (1.0 - v * v) * (1.0 - u * u * 0.7);
        float body = half_ * 0.45 * dome + (0.0018 * tip + 0.001 * lip) * smoothstep(0.0, 0.4, dome);
        float value = frac(g.x * 9.0);
        float3 colour = _Cone.rgb * (0.65 + 0.85 * lip * (0.4 + 0.6 * tip)) * (0.9 + 0.25 * value);
        FloorLay(top, 0.02 + body, cover, ground + 0.001 + body, colour, 0.14);
    }
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel.
    float reach = max(length(dmx), length(dmy));
    // Needles thinner than a pixel give way to their mean; leaves, twigs and cones last further.
    float shown = 1.0 - smoothstep(0.0016, 0.0055, reach);
    float far = smoothstep(0.02, 0.08, reach);
    float2 whole = m;
    uv = frac(uv);

    float ground = 0.008 * DtFastNoise(uv, FloorCells(0.5), 20u) + 0.0012 * abs(DtFastNoise(uv, FloorCells(0.03), 24u))
        + 0.0003 * DtFastNoise(uv, FloorCells(0.006), 28u) * (1.0 - smoothstep(0.002, 0.005, reach));
    float grit = DtFastNoise(uv, FloorCells(0.006), 45u) * (1.0 - smoothstep(0.002, 0.005, reach));
    float2 broad = DtFastNoise2(uv, FloorCells(0.08), 50u);

    FloorTop top;
    top.order = ground;
    top.height = ground;
    top.smoothness = 0.05;
    top.colour = _Soil.rgb * (1.0 + 0.3 * broad.x + 0.25 * grit);
    float3 mean = lerp(top.colour, 0.55 * (_Needle.rgb + _OldNeedle.rgb), 0.45 * _Look.x);

    // How far the needles are displaced, so that no layer's lie dead straight or in one direction far.
    float2 bend = DtFastNoise2(uv, FloorCells(0.16), 11u) * 0.016 + DtFastNoise2(uv, FloorCells(0.05), 12u) * 0.004;
    [branch] if (shown > 0.0 && _Look.x > 0.0) {
        float2 bent = whole + bend;
        FloorNeedles(bent, 0.3, _Look.x, ground, -0.0004, 100u, reach, top);
        FloorNeedles(bent, 1.9, _Look.x, ground, 0.0004, 110u, reach, top);
        FloorNeedles(bent, 4.1, _Look.x, ground, 0.0012, 120u, reach, top);
        FloorNeedles(bent, 5.4, _Look.x * 0.45, ground, 0.0042, 130u, reach, top);
    }
    // Needles a pixel or two wide stand less apart from the soil and one another.
    top.colour = lerp(top.colour, mean, 0.45 * smoothstep(0.0005, 0.0015, reach));
    top.colour = lerp(mean, top.colour, shown);

    // Moss grows low, in ragged clumps of tufts, with a few needles lying on it.
    [branch] if (_Mosses > 0.0) {
        float grown = smoothstep(0.0, 0.16, 0.6 * DtFastNoise(uv, FloorCells(0.35), 30u)
            + 0.3 * DtFastNoise(uv, FloorCells(0.16), 31u) + 0.25 * DtFastNoise(uv, FloorCells(0.05), 32u) - 0.34 + 0.5 * _Mosses);
        [branch] if (grown > 0.0) {
            float tuft = abs(DtFastNoise(uv + bend / _Tile.xy, FloorCells(0.011), 34u)) * (1.0 - smoothstep(0.004, 0.01, reach));
            float fine = DtFastNoise(uv, FloorCells(0.004), 35u) * (1.0 - smoothstep(0.0015, 0.004, reach));
            float height = ground + grown * (0.0026 + 0.0026 * tuft + 0.0005 * fine) - 0.0004;
            // Young tips are yellower, hollows darker.
            float young = saturate(1.2 * broad.y + 0.35);
            float3 colour = lerp(_Moss.rgb, _Moss.rgb * float3(1.55, 1.3, 0.55), young) * (0.9 + 0.35 * fine)
                * (0.75 + 0.6 * tuft);
            FloorLay(top, height, grown * step(top.order, height), height, colour, 0.03);
        }
    }

    float spots = smoothstep(0.1, 0.45, DtFastNoise(uv, FloorCells(0.014), 55u));
    [branch] if (_Look.y > 0.0 && reach < 0.02) {
        FloorLeaves(uv + 0.3 * bend / _Tile.xy, _Look.y * 0.75, ground, reach, spots, top);
    }
    [branch] if (_Look.z > 0.0 && reach < 0.012) {
        FloorTwigs(uv, _Look.z * 0.8, ground, reach, grit, top);
    }
    [branch] if (_Look.w > 0.0 && reach < 0.02) {
        FloorCones(uv, _Look.w * 0.85, ground, reach, top);
    }

    // Damp hollows.
    float damp = smoothstep(0.02, 0.24, DtFastNoise(uv, FloorCells(0.7), 60u));
    float3 colour = top.colour * (1.0 - 0.28 * damp) * (1.0 + 0.12 * grit);
    float height = top.height;

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    slope = clamp(slope, -0.8, 0.8) * (1.0 - far) / (1.0 + 600.0 * max(reach - 0.0006, 0.0));

    surface = (SurfaceData)0;
    surface.albedo = lerp(colour, _BaseColor.rgb, far);
    surface.smoothness = top.smoothness + 0.1 * damp;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0;
    surface.alpha = 1.0;
}

#endif
