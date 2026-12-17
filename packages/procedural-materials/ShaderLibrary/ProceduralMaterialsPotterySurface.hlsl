// The surface of "Procedural Materials/Pottery Lit": PotteryGenerator's wheel-thrown pottery worked out in every pixel, with no
// texture read. Rings run along U, glaze covers the clay in a layer that is thick in their grooves and thin on their crests,
// runs down in drips and crazes into a net of hairline cracks, and specks of iron dot it. The layout is the baked one in kind,
// not in detail. The normal is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_POTTERY_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_POTTERY_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of x by y metres.
#define PotCells(x, y) max((int2)round(_Tile.xy / float2(x, y)), 1)

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel. The rings of a centimetre fade out as it grows.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.01, 0.03, reach);
    uv = frac(uv);

    float2 slow = DtFastNoise2(uv, PotCells(0.12, 0.12), 3u);
    float2 small = DtFastNoise2(uv, PotCells(0.03, 0.03), 52u);
    float2 w = uv + 0.01 * slow / _Tile.xy;

    // The ring a point is on: a smooth wave along V, 1 on a crest and 0 in a groove, its pitch and its place drifting round
    // the pot. Where a pixel cannot show the wave, its mean.
    float drift = 0.012 * DtFastNoise(w, PotCells(0.5, 0.09), 12u) + 0.003 * DtFastNoise(w, PotCells(0.3, 0.03), 14u);
    float pitch = 0.0105;
    float turns = round(_Tile.y / pitch);
    float shown = 1.0 - smoothstep(0.1 * pitch, 0.32 * pitch, reach);
    float ring = 0.5 + 0.5 * cos(6.2831853 * (w.y * turns + drift / pitch)) * shown;

    // Rings of uneven strength, and a slow unevenness.
    float strength = _Look.y * smoothstep(-0.35, 0.35, DtFastNoise(uv, PotCells(0.5, 0.2), 20u)) * 1.4;
    float grain = DtFastFbmReach(uv, PotCells(0.008, 0.008), 28u, 3, reach, 0.6);

    // Glaze: thick or thin, from big uneven patches, with the way it ran down the pot in long streaks. It pools in the grooves
    // and thins on the crests.
    float2 run = uv + float2(0.012, 0.0) * small / _Tile.xy;
    float streak = 0.5 * DtFastNoise(run, PotCells(0.028, 0.22), 36u) + 0.25 * DtFastNoise(run, PotCells(0.014, 0.11), 37u);
    float blot = 0.5 * DtFastNoise(w, PotCells(0.2, 0.2), 40u) + 0.25 * DtFastNoise(w, PotCells(0.1, 0.1), 41u);
    float thick = saturate(0.68 + 0.75 * blot + _Look.z * 0.7 * streak + 1.6 * (_Look.x - 0.5) + (0.5 - ring) * 0.3
        - 2.0 * (1.0 - smoothstep(0.0, 0.2, _Look.x)));
    // A film of glaze fills the clay's grain.
    float cover = smoothstep(0.03, 0.16, thick);
    float height = 0.0005 * strength * ring + 0.00045 * slow.y + 0.0001 * grain * (1.0 - 0.8 * cover)
        + 0.00025 * thick * (1.0 + _Look.z * streak);

    // Fired clay, with the colour of the kiln in patches.
    float2 kiln = DtFastNoise2(uv, PotCells(0.08, 0.08), 44u);
    float3 clay = _Clay.rgb * (0.82 + 0.28 * kiln.x + 0.14 * kiln.y + 0.1 * small.x + 0.12 * grain);
    clay *= lerp(1.0, 0.88, (1.0 - ring) * 0.6);

    // Glaze: deep where it is thick, and where it is thin the clay warms it to olive and brown.
    float thin = 1.0 - smoothstep(0.2, 0.85, thick);
    float3 glaze = _Glaze.rgb * lerp(1.3, 0.7, smoothstep(0.2, 1.0, thick));
    glaze = lerp(glaze, clay * 0.55 + _Glaze.rgb * 0.8, 0.6 * thin);
    float3 colour = lerp(clay, glaze, cover);
    float smoothness = lerp(0.1, 0.78, cover);

    // Hairline cracks in the glaze, some of them: a net, only where the pixel can show it.
    float crack = 0.0;
    [branch] if (_Look.w > 0.001 && cover > 0.0 && reach < 0.004) {
        float open = smoothstep(0.15, 0.55, DtFastNoise(uv, PotCells(0.05, 0.05), 60u) + 0.7 * _Look.w - 0.2) * cover;
        [branch] if (open > 0.0) {
            DtFastCell net = DtFastVoronoi(uv + 0.003 * small / _Tile.xy, PotCells(0.017, 0.017), 0.9, 56u);
            DtFastLine hair = DtFastStripe(net.edge, 0.0005, 0.0003, reach);
            crack = hair.shape * hair.cover * open * (1.0 - smoothstep(0.002, 0.004, reach));
        }
    }
    colour *= 1.0 - 0.4 * crack;
    smoothness -= 0.3 * crack;

    // Specks of iron, dark in the clay and the glaze.
    float speck = DtFastDots(uv + 0.004 * small / _Tile.xy, PotCells(0.009, 0.009), 64u, 0.16 * _Weather.x * 2.0, 0.22, reach);
    colour = lerp(colour, float3(0.03, 0.02, 0.015), 0.85 * speck);

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far);

    // Where one pixel holds many rings and patches, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    // Rings too small to see are roughness.
    surface.smoothness = saturate(smoothness - 0.12 * (1.0 - shown) * cover);
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0;
    surface.alpha = 1.0;
}

#endif
