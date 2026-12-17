// The surface of "Procedural Materials/Tiles Lit": the layout is worked out per pixel, so joints are sharp at any distance;
// grout and specks come from the shared detail texture.
#ifndef PROCEDURAL_MATERIALS_TILES_INCLUDED
#define PROCEDURAL_MATERIALS_TILES_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsSurface.hlsl"

#define DT_EDGE 0.004           // metres over which a tile's edge rounds off into the grout

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dx = ddx(m), dy = ddy(m);
    float2 footprint = max(abs(dx) + abs(dy), 1e-6);
    // 0 where a pixel is small against a joint, 1 where it is too wide to draw one.
    float far = saturate(max(footprint.x, footprint.y) / (2.0 * _Size.z) - 0.6);
    float uneven = _Look.y;

    float2 cell = _Size.xy + _Size.z;
    float row = floor(m.y / cell.y);
    float x = m.x / cell.x + _Cells.z * ((int)row & 1);
    // Not wrapped to the texture's tile: no two stretches of a wall are alike.
    int2 id = int2((int)floor(x), (int)row);
    float3 h = DtHash(id, 1);
    float2 more = frac(h.z * float2(17.0, 263.0));
    float2 local = (float2(frac(x), m.y / cell.y - row) - 0.5) * cell;

    float4 sand = SAMPLE_TEXTURE2D(_Detail, sampler_Detail, m / DT_DETAIL_METRES);
    float4 body = SAMPLE_TEXTURE2D_GRAD(_Detail, sampler_Detail, m / DT_DETAIL_METRES + h.xy,
        dx / DT_DETAIL_METRES, dy / DT_DETAIL_METRES);

    float radius = 0.0025;
    float2 q = abs(local) - _Size.xy * 0.5 + radius;
    float2 outside = max(q, 0.0);
    float corner = length(outside);
    float d = corner + min(max(q.x, q.y), 0.0) - radius;
    float2 away = corner > 0.0 ? outside / corner : (q.x > q.y ? float2(1, 0) : float2(0, 1));
    away *= sign(local);
    d += uneven * ((body.b - 0.5) * 0.0012 + saturate((body.b - 0.76) * 5.0) * 0.003);

    float width = max(dot(abs(away), footprint), 1e-6);
    float face = saturate(0.5 - d / width);
    [branch] if (far > 0.0) {
        float covered = DtCovered(x, _Size.x / cell.x, footprint.x / cell.x)
            * DtCovered(m.y / cell.y, _Size.y / cell.y, footprint.y / cell.y);
        face = lerp(face, covered, far);
    }

    // Where a pixel holds more than a tile, the tiles' mean.
    float many = saturate(max(footprint.x / _Size.x, footprint.y / _Size.y) - 0.4);
    float3 tile = lerp(_Colour.rgb, _OtherColour.rgb, lerp(more.x, 0.5, many)) * lerp(0.96 + 0.08 * more.y, 1.0, many);
    // Shade within a tile, and specks.
    tile *= 1.0 + 0.1 * (body.b - 0.5) * (0.3 + uneven);
    tile *= 1.0 + _Look.z * (saturate((body.a - 0.68) * 8.0) * -0.55 + saturate((0.3 - body.a) * 8.0) * 0.5
        + 0.35 * (body.b - 0.5));
    float3 grout = _GroutColour.rgb * (1.0 + 0.5 * (sand.a - 0.5));

    // Slopes: the tile's tilt and rounded edge, the glaze's slow waves, and the grain of clay and grout.
    float2 grain = body.rg * 2.0 - 1.0;
    float2 slope = (h.xy - 0.5) * 0.012 * uneven + grain * (0.01 * uneven + 0.2 * _Look.z);
    slope = lerp((sand.rg * 2.0 - 1.0) * 0.5, slope, face);
    float edge = saturate(1.0 - abs(d + 0.5 * DT_EDGE) / (0.5 * DT_EDGE + width)) * (1.0 - far);
    slope -= away * edge * 0.45;

    surface = (SurfaceData)0;
    surface.albedo = lerp(grout, tile, face);
    surface.smoothness = lerp(0.08, _Look.x * (1.0 - 0.15 * (body.a - 0.5) * (uneven + _Look.z)), face);
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0 - 0.25 * (1.0 - face);
    surface.alpha = 1.0;
}

#endif
