// The surface of "Procedural Materials/Moss Lit": MossGenerator's moss worked out in every pixel, with no texture read. Short curved
// shoots over one another in ragged tufts, green and dried, with pale old tips and shadow between them. Where a pixel cannot
// show the shoots it shows their mean. The normal is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_MOSS_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_MOSS_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of this many metres, both ways.
#define MossCells(metres) max((int2)round(_Tile.xy / (metres)), 1)

// Shoots: short curved strokes, one in each cell of a few millimetres, over one another. How high the topmost one of the four
// nearest cells is at a point, 0 where there is none, and its own random value.
float2 MossShoots(float2 uv, float cellSize, float lift, uint salt, float reach) {
    int2 count = MossCells(cellSize);
    float2 size = _Tile.xy / count;
    float2 at = uv * count;
    int2 first = (int2)floor(at - 0.5);
    float2 top = 0.0;
    [unroll] for (int y = 0; y <= 1; y++) {
        [unroll] for (int x = 0; x <= 1; x++) {
            int2 c = first + int2(x, y);
            int2 id = DtWrapOnce(c, count);
            float3 h = DtFast3(id, salt);
            float2 k = DtFast2(id, salt + 1u);
            float2 along;
            sincos(k.x * 6.2831853, along.y, along.x);
            float2 d = (at - c - 0.2 - 0.6 * h.xy) * size;
            float half_ = cellSize * (0.5 + 0.35 * k.y);
            float t = clamp(dot(d, along), -half_, half_);
            float2 aside = d - along * t;
            aside += float2(-along.y, along.x) * (h.z - 0.5) * t * t / half_;
            float tip = 1.0 - 0.6 * saturate(t / half_);
            float width = cellSize * 0.38 * tip;
            float cover = smoothstep(width + 1.1 * reach, -0.6 * reach, length(aside));
            float height = cover * (0.35 + 0.65 * h.z) * (0.7 + 0.3 * t / half_) * lift;
            [flatten] if (height > top.x) {
                top = float2(height, frac(h.z * 7.31));
            }
        }
    }
    return top;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel.
    float reach = max(length(dmx), length(dmy));
    float shown = 1.0 - smoothstep(0.0018, 0.004, reach);
    float far = smoothstep(0.012, 0.04, reach);
    uv = frac(uv);

    float2 shoot = float2(0.4, 0.5);
    [branch] if (shown > 0.0) {
        float2 wide = MossShoots(uv, 0.0075, 1.0, 11u, reach);
        float2 fine = MossShoots(uv, 0.0055, 0.85, 31u, reach);
        float2 small = MossShoots(uv, 0.004, 0.7, 51u, reach);
        float2 top = fine.x > wide.x ? fine : wide;
        top = small.x > top.x ? small : top;
        shoot = lerp(shoot, top, shown);
    }

    float clump = 0.65 * DtFastNoise(uv, MossCells(0.06), 41u) + 0.35 * DtFastNoise(uv, MossCells(0.03), 42u);
    float tuft = DtFastNoise(uv, MossCells(0.022), 47u);
    float height = 0.008 * clump + 0.0028 * tuft * (1.0 - smoothstep(0.006, 0.015, reach)) + 0.0014 * shoot.x * shown;
    float2 tone = DtFastNoise2(uv, MossCells(0.12), 53u);
    tone.x = 0.75 * tone.x + 0.45 * DtFastNoise(uv + 0.37, MossCells(0.055), 54u);
    float dry = saturate(_Dry + 0.9 * tone.x + 0.3 * clump);

    float3 colour = lerp(_Green.rgb, _Brown.rgb, smoothstep(0.3, 0.7, dry));
    // Pale old tips here and there, and every shoot its own shade.
    colour = lerp(colour, _Grey.rgb,
        smoothstep(0.72, 0.95, shoot.y) * smoothstep(0.35, 0.75, shoot.x) * (1.0 - 0.45 * smoothstep(0.0006, 0.0018, reach)));
    colour *= 0.65 + 0.7 * shoot.y;
    // Between the shoots, shadow.
    float open = smoothstep(0.0, 0.5, shoot.x);
    colour *= 0.35 + 0.65 * open;
    colour *= 1.0 + 0.2 * tone.y + 0.25 * tuft;

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps.
    slope = clamp(slope, -1.2, 1.2) * (1.0 - far) / (1.0 + 600.0 * max(reach - 0.0005, 0.0));

    surface = (SurfaceData)0;
    surface.albedo = lerp(colour, _BaseColor.rgb, far);
    surface.smoothness = 0.04;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = lerp(1.0, 0.6 + 0.4 * open, shown);
    surface.alpha = 1.0;
}

#endif
