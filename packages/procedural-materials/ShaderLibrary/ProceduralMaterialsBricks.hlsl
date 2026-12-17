// The surface of "Procedural Materials/Bricks Lit": the same layout, per brick values and colours as Bricks.shader bakes,
// but with a brick of its own in every place, not a tile that repeats. Its grain and chipped edges come from the shared
// detail texture.
#ifndef PROCEDURAL_MATERIALS_BRICKS_INCLUDED
#define PROCEDURAL_MATERIALS_BRICKS_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsSurface.hlsl"

#define DT_BEVEL 0.004          // metres over which a brick's edge rounds off into the joint

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dx = ddx(m), dy = ddy(m);
    float2 footprint = max(abs(dx) + abs(dy), 1e-6);
    // 0 where a pixel is small against a joint, 1 where it is too wide to draw one.
    float far = saturate(max(footprint.x, footprint.y) / 0.008 - 0.6);
    float wear = _Wear.x;

    float2 cell = _Brick.xy + _Brick.z;
    float row = floor(m.y / cell.y);
    float x = m.x / cell.x + _Cells.z * ((int)row & 1);
    // Not wrapped to the tile, as the baked texture has to be: no two stretches of a wall are alike.
    int2 id = int2((int)floor(x), (int)row);
    float3 h = DtHash(id, 1), h3 = DtHash(id, 3);
    float3 h2 = DtSpread(h.z);
    float2 local = (float2(frac(x), m.y / cell.y - row) - 0.5) * cell - (h2.xy - 0.5) * float2(0.003, 0.002) * wear;

    // The mortar's grain runs on through the joints; each brick reads its own place, so no two look alike.
    float4 sand = SAMPLE_TEXTURE2D(_Detail, sampler_Detail, m / DT_DETAIL_METRES);
    float4 clay = SAMPLE_TEXTURE2D_GRAD(_Detail, sampler_Detail, m / DT_DETAIL_METRES + h.xy,
        dx / DT_DETAIL_METRES, dy / DT_DETAIL_METRES);

    // Distance to the brick's edge, negative inside, and which way it grows.
    float radius = 0.002 + 0.004 * wear;
    float2 q = abs(local) - (_Brick.xy * 0.5 - h2.z * 0.0015 * wear) + radius;
    float2 outside = max(q, 0.0);
    float corner = length(outside);
    float d = corner + min(max(q.x, q.y), 0.0) - radius;
    float2 away = corner > 0.0 ? outside / corner : (q.x > q.y ? float2(1, 0) : float2(0, 1));
    away *= sign(local);
    // From the coarse noise, with only a little of the fine: that one alone broke edges into loose crumbs.
    d += (clay.b - 0.5) * 0.006 * wear + saturate((clay.b - 0.66) * 4.0) * 0.007 * wear + (clay.a - 0.5) * 0.0012 * wear;

    float width = max(dot(abs(away), footprint), 1e-6);
    float face = saturate(0.5 - d / width);
    [branch] if (far > 0.0) {
        float covered = DtCovered(x, _Brick.x / cell.x, footprint.x / cell.x)
            * DtCovered(m.y / cell.y, _Brick.y / cell.y, footprint.y / cell.y);
        face = lerp(face, covered, far);
    }

    // Each brick its own shade, and those that were burnt, burnt by more or less.
    float3 brick = lerp(_DarkBrick.rgb, _LightBrick.rgb, h3.x) * (0.86 + 0.28 * h2.x);
    brick *= lerp(1.0, float3(0.94, 1.07, 1.03), h2.y);
    if (h3.y < _Wear.y) {
        brick = lerp(brick, _BurntBrick.rgb, 0.35 + 0.65 * h2.z);
    }
    // Where a pixel holds more than a brick, the bricks' mean.
    float many = saturate(max(footprint.x, footprint.y) / _Brick.y - 0.4);
    brick = lerp(brick, lerp(lerp(_DarkBrick.rgb, _LightBrick.rgb, 0.5), _BurntBrick.rgb, _Wear.y * 0.67), many);
    float pit = saturate((clay.a - 0.7) * 6.0) * wear;
    brick *= (1.0 + 0.7 * (clay.b - 0.5) + 0.25 * (clay.a - 0.5)) * (1.0 - 0.4 * pit);
    float3 mortar = _Mortar.rgb * (1.0 + 0.45 * (sand.b - 0.5) + 0.5 * (sand.a - 0.5));
    // Weather, in patches a few tens of centimetres across, over bricks and mortar alike.
    float4 age = SAMPLE_TEXTURE2D(_Detail, sampler_Detail, m / 3.1);
    float stain = saturate((age.b - 0.5) * 2.2) * wear;
    brick *= 1.0 + 0.3 * wear * (age.b - 0.5);
    mortar *= 1.0 - 0.45 * stain;
    brick = lerp(brick, dot(brick, 0.33) * float3(1.05, 1.0, 0.92), 0.35 * stain);

    // The joint lies in the shadow of the brick beside it.
    float shade = lerp(saturate(1.0 - d / 0.006), 0.4, far) * (1.0 - face);

    // The normal, from slopes: the brick's tilt and rounded edge, and each material's grain.
    float2 slope = (clay.rg * 2.0 - 1.0) * (0.35 + 0.8 * wear) + (h.xy - 0.5) * 0.03 * wear;
    slope = lerp((sand.rg * 2.0 - 1.0) * 0.8, slope, face);
    float edge = saturate(1.0 - abs(d + 0.5 * DT_BEVEL) / (0.5 * DT_BEVEL + width)) * (1.0 - far);
    slope -= away * edge * min(_Brick.w / DT_BEVEL, 1.2);

    surface = (SurfaceData)0;
    surface.albedo = lerp(mortar, brick, face) * (1.0 - 0.2 * shade);
    surface.smoothness = lerp(0.06, 0.18, face);
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0 - 0.4 * shade;
    surface.alpha = 1.0;
}

#endif
