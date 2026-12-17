// The surface of "Procedural Materials/Char Lit": CharGenerator's charred wood worked out in every pixel, with no texture read. It
// is cracked into blocks longer along the grain, with hairline splits, pale flakes of ash on the faces and embers in the cracks.
// The layout is the baked one in kind, not in detail. The normal is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_CHAR_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_CHAR_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of x by y metres, the grain running up the texture.
#define CharCells(x, y) max((int2)round(_Tile.xy / float2(x, y)), 1)

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel. Blocks of a few centimetres fade out as it grows.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.015, 0.05, reach);
    uv = frac(uv);

    // The blocks' borders are not straight: the point is moved by noise before the scatter is looked up, broadly and finely.
    float2 warp = 0.005 * DtFastNoise2(uv, CharCells(0.07, 0.07), 3u) + 0.0018 * DtFastNoise2(uv, CharCells(0.02, 0.02), 5u)
        + 0.0008 * DtFastNoise2(uv, CharCells(0.008, 0.008), 7u);
    float2 w = uv + warp / _Tile.xy;
    DtFastCell block = DtFastVoronoi(w, CharCells(0.03, 0.064), 0.8, 10u);

    // Cracks between the blocks widen and close along their way. They are seen as a line only where one is near.
    DtFastLine crackLine = (DtFastLine)0;
    [branch] if (_Look.x > 0.001 && block.edge < 0.006 + 2.0 * reach) {
        float vary = 0.5 * DtFastNoise(uv, CharCells(0.045, 0.045), 16u) + 0.25 * DtFastNoise(uv, CharCells(0.022, 0.022), 17u);
        float wide = _Look.x * (0.0006 + 0.0028 * saturate(0.45 + 2.2 * vary));
        crackLine = DtFastStripe(block.edge, wide + 0.0003, 0.5 * wide + 0.0003, reach);
    }
    // Hairline splits run a short way along the grain, only where a pixel is fine enough to show them: one to a cell, in a few
    // of the cells, so that one hash draws it. It leans a little, narrows to nothing at its ends and stays inside its cell.
    DtFastLine splitLine = (DtFastLine)0;
    float splitDistance = 1.0;
    [branch] if (_Look.x > 0.001 && reach < 0.002) {
        int2 count = CharCells(0.012, 0.045);
        float2 x = w * count;
        float2 f = x - floor(x) - 0.5;
        float3 h = DtFast3(DtWrapOnce((int2)floor(x), count), 14u);
        float across = abs(f.x - 0.3 * (h.x - 0.5) - 0.35 * (h.y - 0.5) * f.y) * (_Tile.x / count.x);
        float taper = step(h.z, 0.3) * saturate(5.0 * (0.48 - abs(f.y)));
        splitLine = DtFastStripe(across, 0.0006 * taper, 0.0005, reach);
        splitLine.cover *= taper * _Look.x * (1.0 - smoothstep(0.001, 0.002, reach));
        splitDistance = across;
    }
    float cut = crackLine.shape * crackLine.cover;
    float hairline = splitLine.shape * splitLine.cover;
    float crack = max(cut, 0.55 * hairline);

    // Fine grain along the wood, down to the size of a pixel, and the slow fields: shine and relief.
    float grain = DtFastFbmReach(uv, CharCells(0.004, 0.035), 44u, 6, reach, 0.6);
    float2 slow = DtFastNoise2(uv, CharCells(0.07, 0.07), 42u);

    // Faces swell between the cracks, and keep the wood's grain. Every term is continuous across a border: a step in the height is a
    // spike in its slope, which shows as dashes along the border. The crack's walls are wider than its colour, for the same reason.
    float inward = 1.0 - saturate(block.edge / 0.008);
    float face = 1.0 - inward * inward;
    float wall = crackLine.cover * (1.0 - smoothstep(0.0, 0.003 + reach, block.edge));
    float splitWall = splitLine.cover * (1.0 - smoothstep(0.0, 0.002 + reach, splitDistance));
    float height = _Look.x * (0.0038 * face - 0.0045 * wall - 0.0008 * splitWall) + 0.0007 * grain + 0.0007 * slow.y
        + 0.0009 * (block.value - 0.5) * face;

    float mottle = 0.5 * DtFastNoise(uv, CharCells(0.025, 0.025), 40u) + 0.25 * DtFastNoise(uv, CharCells(0.012, 0.012), 41u);
    float3 colour = _Colour.rgb * (0.85 + 0.9 * mottle + 0.5 * grain);
    // Some faces have the shine of graphite.
    float sheen = smoothstep(0.3, 0.7, 0.4 * block.value + 0.55 * slow.x);
    colour = lerp(colour, _Sheen.rgb * (0.9 + 0.8 * grain), 0.45 * sheen * (1.0 - crack));
    float smoothness = 0.16 + 0.3 * sheen;

    // Ash lies in pale flakes on the faces.
    float ash = 0.0;
    [branch] if (_Look.y > 0.001) {
        float flakes = DtFastFbm(w, CharCells(0.07, 0.07), 50u, 3) + 0.3 * mottle + 0.3 * grain + 0.6 * (_Look.y - 0.6);
        ash = smoothstep(-0.05, 0.45, flakes) * (1.0 - crack);
    }
    colour = lerp(colour, _Ash.rgb * (0.9 + 0.2 * grain), 0.8 * ash);
    smoothness = lerp(smoothness, 0.04, ash);
    colour *= 1.0 - 0.6 * crack;

    // Embers glow in the cracks, in patches where the fire was hottest: white gold at the hottest, through orange to a dull red
    // where they cool.
    float3 glow = 0.0;
    float hot = 0.0;
    [branch] if (_Look.z > 0.001) {
        float patches = 0.5 * DtFastNoise(w, CharCells(0.19, 0.19), 34u) + 0.25 * DtFastNoise(w, CharCells(0.095, 0.095), 35u);
        hot = smoothstep(0.0, 0.3, patches + 0.75 * (_Look.z - 0.48));
    }
    [branch] if (hot > 0.0) {
        float flicker = saturate(0.7 + 0.8 * DtFastNoise(uv, CharCells(0.016, 0.016), 60u)
            + 0.4 * DtFastNoise(uv, CharCells(0.008, 0.008), 61u));
        // A line's own profile gives its colour, and what the pixel sees of it its strength: a thin crack glows dimmer, not redder.
        float shape = max(crackLine.shape, 0.45 * splitLine.shape * step(0.001, splitLine.cover));
        float cover = crackLine.shape >= 0.45 * splitLine.shape ? crackLine.cover : splitLine.cover;
        // Those ramps are steep, and would squeeze a widened line back under a pixel. A line the pixel resolves keeps them; a thin one
        // takes the colour of its profile's average, and its own profile evenly.
        float resolved = cover * cover;
        float heat = saturate(smoothstep(0.1, 0.9, lerp(0.65, shape, resolved)) * hot * flicker * 1.25);
        glow = lerp(float3(0.22, 0.006, 0.0), _Ember.rgb, smoothstep(0.2, 0.8, heat));
        glow = lerp(glow, float3(1.0, 0.62, 0.16), smoothstep(0.8, 1.0, heat)) * smoothstep(0.02, 0.5, heat) * cover
            * lerp(shape, 1.0, resolved);
        // The sides of the blocks beside a hot crack smoulder.
        glow += float3(0.05, 0.004, 0.0) * hot * flicker * smoothstep(0.02, 0.3, crack) * (1.0 - ash);
        colour *= 1.0 - 0.7 * saturate(heat * 1.5) * cover * shape;
        glow = saturate(glow);
    }

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps: without it the walls of the cracks sparkle.
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far) / (1.0 + 250.0 * max(reach - 0.0012, 0.0));

    // Where one pixel holds many blocks, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);
    smoothness = lerp(smoothness, 0.18, far);
    glow = lerp(glow, float3(0.03, 0.006, 0.0) * _Look.z, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = smoothness;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0 - 0.3 * crack;
    surface.emission = glow * _Glow;
    surface.alpha = 1.0;
}

#endif
