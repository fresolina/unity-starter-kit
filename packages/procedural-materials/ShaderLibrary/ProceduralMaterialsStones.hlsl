// The surface of "Procedural Materials/Stones Lit": the layout is worked out per pixel, so joints are sharp at any distance;
// the outlines' unevenness, the humps and the grain come from the shared detail texture, read at three scales.
#ifndef PROCEDURAL_MATERIALS_STONES_INCLUDED
#define PROCEDURAL_MATERIALS_STONES_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsSurface.hlsl"
#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsStoneLayout.hlsl"

// The rock's own grain, over the same metres as the detail texture: StoneGenerator.GrainShaderResource.
TEXTURE2D(_Grain);
SAMPLER(sampler_Grain);

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 footprint = max(abs(ddx(m)) + abs(ddy(m)), 1e-6);
    // 0 where a pixel is small against a joint, 1 where it is too wide to draw one.
    float far = saturate(max(footprint.x, footprint.y) / (1.5 * _Stone.z) - 0.6);
    float rough = _Look.x;

    // The detail texture drawn large: its coarse noise (b) is then patches of some centimetres to decimetres. Turned and
    // shifted copies, so that no two show the same.
    float4 wide = SAMPLE_TEXTURE2D(_Detail, sampler_Detail, m / 1.7);
    float4 other = SAMPLE_TEXTURE2D(_Detail, sampler_Detail, m.yx / 2.3 + 0.37);
    float4 middle = SAMPLE_TEXTURE2D(_Detail, sampler_Detail, m / 0.9 + 0.61);
    float4 sand = SAMPLE_TEXTURE2D(_Grain, sampler_Grain, m.yx / (0.7 * DT_DETAIL_METRES));

    float2 wobble = float2(wide.b - 0.5, other.b - 0.5);
    DtStone s = DtStoneAt(m + wobble * (0.02 + 0.07 * rough), int2(0, 0));
    uint salt = 3 + s.part * 4;
    float3 h = DtHash(s.cell, salt), h2 = DtHash(s.cell, salt + 1);

    float radius = min(0.015 + 0.055 * h.z, 0.45 * min(s.size.x, s.size.y));
    float2 q = abs(s.local) - s.size * 0.5 + radius;
    float2 outside = max(q, 0.0);
    float corner = length(outside);
    float d = corner + min(max(q.x, q.y), 0.0) - radius;
    float2 away = corner > 0.0 ? outside / corner : (q.x > q.y ? float2(1, 0) : float2(0, 1));
    away *= sign(s.local);
    // Each stone reads its own place of the grain, or its pits would come round every time the texture does.
    float2 place = m / DT_DETAIL_METRES;
    float4 grain = SAMPLE_TEXTURE2D_GRAD(_Grain, sampler_Grain, place + h2.xz * 7.0, ddx(place), ddy(place));
    d += rough * 0.014 * (middle.b - 0.5) + rough * 0.008 * (sand.b - 0.5);

    float width = max(dot(abs(away), footprint), 1e-6);
    float face = saturate(0.5 - d / width);
    [branch] if (far > 0.0) {
        float covered = (1.0 - _Stone.z / (0.7 * _Stone.x)) * (1.0 - _Stone.z / _Stone.y);
        face = lerp(face, covered, far);
    }

    // Where a pixel holds more than a stone, the stones' mean.
    float many = saturate(max(footprint.x / _Stone.x, footprint.y / _Stone.y) - 0.3);
    float3 stone = lerp(_DarkStone.rgb, _LightStone.rgb, lerp(h2.x, 0.5, many));
    stone = lerp(stone, _WarmStone.rgb, 0.85 * lerp(step(h2.y, _Look.y), _Look.y, many));
    // Patches within a stone and grains.
    // Ochre where the rock has weathered, then the grit.
    stone = lerp(stone, stone * float3(1.35, 1.15, 0.85), saturate((wide.b - 0.5) * 2.2 + (middle.b - 0.5) * 1.5));
    stone *= (1.0 + 0.5 * (middle.b - 0.5) + 1.25 * (grain.b - 0.5)) * grain.a;
    float3 mortar = _Mortar.rgb * (1.0 + 1.3 * (sand.b - 0.5)) * sand.a;

    // Slopes: the stone's tilt, its humps and grain, and the rounded shoulder into the mortar.
    float2 humps = (middle.rg * 2.0 - 1.0) * 1.3 + (wide.rg * 2.0 - 1.0) * 0.7;
    float2 slope = (h.xy - 0.5) * 0.09 * rough + rough * (humps + (grain.rg * 2.0 - 1.0) * 1.3);
    slope = lerp((sand.rg * 2.0 - 1.0) * 1.2, slope, face);
    float shoulder = saturate(1.0 + d / 0.035);
    float steep = _Stone.w / 0.035;
    slope -= away * shoulder * shoulder * steep * 1.6 * face * (1.0 - far);

    float damp = _Look.z * smoothstep(0.4, 0.68, other.b * 0.6 + wide.b * 0.4 + 0.3 * _Look.z - 0.1);

    surface = (SurfaceData)0;
    surface.albedo = lerp(mortar, stone, face) * lerp(1.0, float3(0.45, 0.5, 0.4), damp);
    surface.smoothness = lerp(0.07, 0.08 + 0.35 * saturate(grain.b - 0.55), face) + 0.3 * damp;
    surface.normalTS = normalize(float3(-slope, 1.0));
    // The mortar lies in the shade of the stones, most where it meets them.
    // A dark crevice where the mortar has drawn away from a stone.
    float crevice = saturate(1.0 - abs(d - 0.0025) / (0.0025 + width)) * saturate(wide.a * 2.0 - 0.3) * (1.0 - far);
    surface.albedo *= 1.0 - 0.35 * crevice;
    surface.occlusion = 1.0 - (1.0 - face) * (0.15 + 0.25 * saturate(1.0 - d / 0.02) * (1.0 - far)) - 0.3 * crevice;
    surface.alpha = 1.0;
}

#endif
