// The surface of "Dynamic Textures/Wood Lit": boards cut from a trunk, as Wood.shader bakes them, with the same colours
// and boards of the same kind, but none repeated. Fibres, pores and the grain's small wanderings come from the shared
// detail texture, drawn out along the board.
#ifndef DYNAMIC_TEXTURES_WOOD_INCLUDED
#define DYNAMIC_TEXTURES_WOOD_INCLUDED

#include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesSurface.hlsl"

#define DT_LATE_MEAN 0.23   // the mean of the late wood's share over a ring
#define DT_END_TILES 32     // UVs this many tiles up are an end face's: SurfaceFitter.EndTiles is twice it

// The end of a piece: the same trunk cut across, which shows its rings as arcs round the pith, and its pores. It soaks
// up more of its finish than the long grain, so it is darker and duller.
void DtEndGrain(float2 m, float2 dx, float2 dy, out SurfaceData surface) {
    float width = _Board.x;
    int column = (int)floor(m.x / width);
    float3 h = DtHash(int2(column, 0), 6);
    float3 h2 = DtSpread(h.z);
    // The pith lies just beside the face, so that the rings bend round it.
    float2 c = float2((frac(m.x / width) - 0.5) * width + (h.x - 0.5) * 0.06, m.y + 0.008 + 0.035 * h.y);
    float open = 0.0;
    if (_Cells.z > 0.5) {
        float edge = abs((frac(m.x / width) - 0.5) * width) - (width - _Board.z) * 0.5;
        open = saturate(0.5 + edge / max(abs(dx.x) + abs(dy.x), 1e-6));
    }
    float2 scale = 0.25 * DT_DETAIL_METRES;
    float4 pores = SAMPLE_TEXTURE2D_GRAD(_Detail, sampler_Detail, m / scale, dx / scale, dy / scale);
    float phase = length(c) / _Board.w + 0.5 * (pores.b - 0.5);
    float perPixel = max(length(dx), length(dy)) / _Board.w;
    float late = DtLateWood(frac(phase), min(perPixel, 0.5));
    late = lerp(late, DT_LATE_MEAN, saturate(perPixel * 2.6 - 0.4));
    float pore = saturate((pores.a - 0.6) * 4.0);
    float3 colour = lerp(_EarlyWood.rgb, _LateWood.rgb * 0.8, saturate(late + 0.25 * pore))
        * (0.8 + 0.4 * h2.y) * _Finish.y * 0.72 * (1.0 + 0.4 * (pores.a - 0.5));
    if (_Finish.z > 0.5) {
        colour = _Paint.rgb * (1.0 + 0.06 * (pores.b - 0.5));
    }
    surface = (SurfaceData)0;
    surface.albedo = colour * (1.0 - 0.85 * open);
    surface.smoothness = _Finish.z > 0.5 ? _Finish.x : 0.12;
    surface.normalTS = normalize(float3((pores.rg * 2.0 - 1.0) * -0.35, 1.0));
    surface.occlusion = 1.0;
    surface.alpha = 1.0;
}

// Noise along a line, -1 to 1, with a cell per unit of x.
float DtNoise1(float x, int lane, uint salt) {
    int i = (int)floor(x);
    float f = x - i;
    f = f * f * (3.0 - 2.0 * f);
    return lerp(DtHash1(int2(lane, i), salt), DtHash1(int2(lane, i + 1), salt), f) * 2.0 - 1.0;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;               // x across the grain, y along it
    float2 dx = ddx(m), dy = ddy(m);
    float2 footprint = max(abs(dx) + abs(dy), 1e-6);
    if (uv.y > DT_END_TILES) {
        m.y -= 2 * DT_END_TILES * _Tile.y;
        DtEndGrain(m, dx, dy, surface);
        return;
    }
    bool boards = _Cells.z > 0.5, joints = _Cells.w > 0.5;
    float width = _Board.x, boardLength = _Board.y;

    float x = m.x / width;
    int column = (int)floor(x);
    float along = m.y / boardLength + (joints ? DtHash1(int2(column, 0), 5) : 0.0);
    int piece = (int)floor(along);
    // Without end joints a column is one long board; its knots are still placed a length at a time.
    int2 id = int2(column, joints ? piece : 0);
    float3 h = DtHash(id, 6);
    float3 h2 = DtSpread(h.z);
    float2 local = float2((frac(x) - 0.5) * width, (frac(along) - 0.5) * boardLength);

    // The detail's noise drawn out along the grain: fibres, and wider changes of tone.
    float2 scale = float2(0.35, 12.0) * DT_DETAIL_METRES;
    float4 fibre = SAMPLE_TEXTURE2D_GRAD(_Detail, sampler_Detail, m / scale + h.xy, dx / scale, dy / scale);
    scale = float2(3.0, 30.0) * DT_DETAIL_METRES;
    float4 tone = SAMPLE_TEXTURE2D_GRAD(_Detail, sampler_Detail, m / scale + h2.xz, dx / scale, dy / scale);

    // A board is a flat cut through a trunk: c is a point's place from the pith, which wanders a little.
    float ringScale;
    float2 c = DtSawnCut(local.x, joints ? local.y : m.y, boardLength, joints, h, ringScale);
    c.x += 0.006 * DtNoise1(m.y / 0.75, column, 80) + 0.0022 * DtNoise1(m.y / 0.32, column, 90);
    c.y += 0.003 * DtNoise1(m.y / 0.9, column, 100);
    // Three places a knot may be, a third of the piece each, from one hash each. Only a pixel near one works it out.
    float knot = 0.0;
    int third = min((int)((local.y / boardLength + 0.5) * 3.0), 2);
    float3 hk = DtHash(int2(column * 7 + third, piece), 8);
    float present = frac(hk.z * 61.0);
    if (present < _Finish.w) {
        float2 place = float2((hk.x - 0.5) * width * 0.8, ((third + 0.2 + 0.6 * hk.y) / 3.0 - 0.5) * boardLength);
        float2 q = local - place;
        q.y *= 0.55;
        float radius = 0.005 + 0.010 * hk.z;
        c.y += exp(-dot(q, q) / (radius * radius * 4.0)) * 0.03;
        float soft = max(radius * 0.15, max(footprint.x, footprint.y));
        knot = smoothstep(radius + soft, radius * 0.7 - soft, length(q));
    }

    // Rings: late wood builds up through each and ends sharply. Where rings are narrower than pixels, their mean.
    float phase = length(c) / (_Board.w * ringScale) + 0.2 * (fibre.b - 0.5);
    float perPixel = fwidth(phase);
    float late = DtLateWood(frac(phase), min(perPixel, 0.5));
    late = lerp(late, DT_LATE_MEAN, saturate(perPixel * 2.6 - 0.4));
    float pore = saturate((fibre.a - 0.62) * 4.0);
    float grain = saturate(late + 0.18 * pore + 0.18 * (fibre.a - 0.5));

    // The gaps between boards.
    float open = 0.0;
    float2 edge = 0.0;
    if (boards) {
        float gap = _Board.z;
        float2 halfSize = float2(width - gap, joints ? boardLength - gap : 1e4) * 0.5;
        float2 d = abs(float2(local.x, joints ? local.y : 0.0)) - halfSize;
        float2 sharp = saturate(0.5 - d / footprint);
        float far = saturate(footprint.x / (4.0 * gap) - 0.5);
        float shown = sharp.x * sharp.y;
        [branch] if (far > 0.0) {
            float covered = DtCovered(x, 1.0 - gap / width, footprint.x / width)
                * (joints ? DtCovered(along, 1.0 - gap / boardLength, footprint.y / boardLength) : 1.0);
            shown = lerp(shown, covered, far);
        }
        open = 1.0 - shown;
        // The boards' rounded edges, as slopes down into the gap.
        edge = saturate(1.0 + d / 0.002) * (d < 0.0) * (1.0 - far) * sign(local);
        edge.y *= joints;
    }

    // Where a pixel holds more than a board, the boards' mean.
    float many = saturate(footprint.x / width - 0.4);
    float3 colour = lerp(_EarlyWood.rgb, _LateWood.rgb, 0.9 * lerp(grain, DT_LATE_MEAN, many)) * lerp(0.84 + 0.32 * h2.y, 1.0, many);
    colour = lerp(colour, _Knot.rgb * 0.5, knot);
    colour *= (1.0 + 0.3 * (tone.b - 0.5)) * _Finish.y;
    float smoothness = _Finish.x * (1.0 - 0.35 * grain);
    if (_Finish.z > 0.5) {
        colour = _Paint.rgb * (1.0 + 0.08 * (tone.b - 0.5));
        smoothness = _Finish.x;
    }

    float2 slope = (fibre.rg * 2.0 - 1.0) * float2(0.22, 0.03) - edge * 0.9;

    surface = (SurfaceData)0;
    surface.albedo = colour * (1.0 - 0.85 * open);
    surface.smoothness = lerp(smoothness, 0.05, open);
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0 - 0.5 * max(open, 0.5 * max(abs(edge.x), abs(edge.y)));
    surface.alpha = 1.0;
}

#endif
