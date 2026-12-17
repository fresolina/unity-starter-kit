// The surface of "Procedural Materials/Wood Lit": boards cut from a trunk, as Wood.shader bakes them, with the same colours
// and boards of the same kind, but none repeated. Fibres, pores and the grain's small wanderings come from the shared
// detail texture, drawn out along the board.
#ifndef PROCEDURAL_MATERIALS_WOOD_INCLUDED
#define PROCEDURAL_MATERIALS_WOOD_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsSurface.hlsl"

#define DT_LATE_MEAN 0.2    // the mean of the late wood's share over a ring

// The point's place in the wood, in metres: across the boards, deeper into them, and along them (SurfaceFitter.Piece.
// Solid). All faces of a plank or a beam cut through the same boards, so what reaches an edge goes on round it.
static float3 s_dtSolid;

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float3 p = s_dtSolid;
    float3 dx = ddx(p), dy = ddy(p);
    float3 footprint = max(abs(dx) + abs(dy), 1e-6);
    // The face's normal in the wood. It tells which way the face cuts the boards from any angle of view, which the size of a
    // pixel along each axis does not: seen at a shallow angle across the boards, the floor would pass for an end.
    float3 n = cross(dx, dy);
    // A face that lies across the grain, within 11 degrees, is an end: the boards cut across.
    float end = n.z * n.z > 0.96 * dot(n, n) ? 1.0 : 0.0;
    float2 m = p.xz;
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

    // The detail's noise: drawn out along the grain on a long face, even on an end, where it shows the pores.
    float2 scale = (end > 0.5 ? float2(0.25, 0.25) : float2(0.35, 12.0)) * DT_DETAIL_METRES;
    float2 side = float2(p.x + 0.8 * p.y, p.z), cross_ = p.xy;
    float2 grainAt = end > 0.5 ? cross_ : side;
    float2 grainDx = end > 0.5 ? dx.xy : float2(dx.x + 0.8 * dx.y, dx.z);
    float2 grainDy = end > 0.5 ? dy.xy : float2(dy.x + 0.8 * dy.y, dy.z);
    float4 fibre = SAMPLE_TEXTURE2D_GRAD(_Detail, sampler_Detail, grainAt / scale + h.xy, grainDx / scale, grainDy / scale);
    scale = float2(3.0, 30.0) * DT_DETAIL_METRES;
    float4 tone = SAMPLE_TEXTURE2D_GRAD(_Detail, sampler_Detail, side / scale + h2.xz,
        float2(dx.x + 0.8 * dx.y, dx.z) / scale, float2(dy.x + 0.8 * dy.y, dy.z) / scale);

    // c is the point's place from the pith, which wanders a little; deeper into the board is deeper into the trunk.
    float ringScale;
    float2 c = DtSawnCut(local.x, joints ? local.y : m.y, boardLength, joints, h, ringScale);
    c.x += 0.006 * DtNoise1(m.y / 0.75, column, 80) + 0.0022 * DtNoise1(m.y / 0.32, column, 90);
    c.y += 0.003 * DtNoise1(m.y / 0.9, column, 100) + p.y;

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

    knot *= 1.0 - end;

    // Rings: late wood builds up through each and ends sharply. Where rings are narrower than pixels, their mean.
    float phase = length(c) / (_Board.w * ringScale) + lerp(0.2, 0.16, end) * (fibre.b - 0.5);
    float perPixel = fwidth(phase);
    float late = DtLateWood(phase, column, min(perPixel, 0.5));
    late = lerp(late, DT_LATE_MEAN, saturate(perPixel * 2.6 - 0.4));
    float pore = saturate((fibre.a - 0.62) * 4.0);
    float grain = saturate(late + 0.18 * pore + 0.18 * (fibre.a - 0.5));

    // The gaps between boards. A face along a board's very edge is wood, not gap: hence the 0.3 mm.
    float open = 0.0;
    float2 edge = 0.0;
    if (boards) {
        float gap = _Board.z;
        float2 halfSize = float2(width - gap, joints ? boardLength - gap : 1e4) * 0.5;
        float2 d = abs(float2(local.x, joints ? local.y : 0.0)) - halfSize - 0.0003;
        float2 spread = footprint.xz;
        float2 sharp = saturate(0.5 - d / spread);
        float far = saturate(spread.x / (4.0 * gap) - 0.5);
        float shown = sharp.x * sharp.y;
        [branch] if (far > 0.0) {
            float covered = DtCovered(x, 1.0 - gap / width, spread.x / width)
                * (joints ? DtCovered(along, 1.0 - gap / boardLength, spread.y / boardLength) : 1.0);
            shown = lerp(shown, covered, far);
        }
        open = 1.0 - shown;
        // The boards' rounded edges, as slopes down into the gap: on the faces the boards are laid on.
        edge = saturate(1.0 + d / 0.002) * (d < 0.0) * (1.0 - far) * sign(local);
        edge.y *= joints;
        edge *= (1.0 - end) * (abs(n.y) > abs(n.x) ? 1.0 : 0.0);
    }

    // Where a pixel holds more than a board, the boards' mean.
    float many = saturate(footprint.x / width - 0.4);
    float3 colour = lerp(_EarlyWood.rgb, _LateWood.rgb, 0.9 * lerp(grain, DT_LATE_MEAN, many)) * lerp(0.84 + 0.32 * h2.y, 1.0, many);
    colour = lerp(colour, _Knot.rgb * 0.5, knot);
    colour *= (1.0 + 0.3 * (tone.b - 0.5)) * _Finish.y;
    float smoothness = _Finish.x * (1.0 - 0.35 * grain);
    // An end soaks up more of its finish than the long grain: darker and duller.
    colour *= lerp(1.0, 0.72, end);
    smoothness = lerp(smoothness, 0.12, end);
    if (_Finish.z > 0.5) {
        colour = _Paint.rgb * (1.0 + 0.08 * (tone.b - 0.5));
        smoothness = _Finish.x;
    }

    float2 slope = (fibre.rg * 2.0 - 1.0) * lerp(float2(0.22, 0.03), float2(0.35, 0.35), end) - edge * 0.9;

    surface = (SurfaceData)0;
    surface.albedo = colour * (1.0 - 0.85 * open);
    surface.smoothness = lerp(smoothness, 0.05, open);
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0 - 0.5 * max(open, 0.5 * max(abs(edge.x), abs(edge.y)));
    surface.alpha = 1.0;
}
#endif
