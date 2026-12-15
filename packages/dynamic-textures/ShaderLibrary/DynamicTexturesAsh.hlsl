// The look of AshGenerator, worked out for one point of the tile: by the shader that bakes its textures (Ash.shader) and by
// the one that works it out in every pixel (Ash Lit.shader), so that the two agree. The including shader declares _Tile
// (metres in xy), _Look (pieces, mounds, embers) and the colours _Ash, _Deep, _Charcoal and _Ember first.
//
// reach is how many metres wide a pixel is: 0 when baking, where a texel is a millimetre. Detail finer than a pixel is
// faded out as it grows, or it would shimmer.
#ifndef DYNAMIC_TEXTURES_ASH_INCLUDED
#define DYNAMIC_TEXTURES_ASH_INCLUDED

#include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesShapes.hlsl"

float2 AshWarp(float2 uv, float metres, float by, uint salt) {
    return uv + float2(DtFbm(uv, DtCells(_Tile.xy, metres), salt, 3), DtFbm(uv, DtCells(_Tile.xy, metres), salt + 4u, 3))
        * by / _Tile.xy;
}

// Above 0 where a piece of charcoal lies: ragged lumps of a hand's size, more of them with more Pieces.
float AshLumps(float2 uv) {
    return DtFbm(AshWarp(uv, 0.05, 0.02, 24u), DtCells(_Tile.xy, 0.1), 28u, 4) - (0.72 - 0.9 * _Look.x);
}

// The ragged lumps: above 0 where a piece lies. The per pixel shader reads them from its field instead, where a point's
// block asks for them (a few times a pixel, where the fractal sum is dozens of hashes).
#ifndef ASH_LUMPS
#define ASH_LUMPS(uv) AshLumps(uv)
#endif

// The height of the mounds and drifts in the ash, in metres.
float AshMounds(float2 uv) {
    float2 w = AshWarp(uv, 0.09, 0.012, 3u);
    return _Look.y * (0.008 * DtFbm(w, DtCells(_Tile.xy, 0.16), 8u, 3) + 0.003 * DtFbm(uv, DtCells(_Tile.xy, 0.045), 12u, 4));
}

// 0 to 1: where the fire was hottest, which glows in patches.
float AshHot(float2 uv) {
    return smoothstep(0.0, 0.3,
        DtFbm(AshWarp(uv, 0.1, 0.03, 32u), DtCells(_Tile.xy, 0.21), 36u, 3) + 0.8 * (_Look.z - 0.5))
        * step(0.001, _Look.z);
}

// -1 to 1: the flecks of lighter and darker ash.
float AshFlecks(float2 uv) {
    return DtFbm(uv, DtCells(_Tile.xy, 0.05), 40u, 4);
}

// Charcoal cracks into blocks of a few centimetres, and a piece is the blocks that lie in a lump. A point's block
// has a point, and the block across the nearest border has one too: those say whether each belongs to a piece.
struct AshBlock {
    float inside;   // 1 if the point's block is part of a piece
    float beyond;   // 1 if the block across the nearest border is
    float edge;     // metres to that border
};

AshBlock AshBlocks(float2 uv) {
    DtCell block = DtVoronoi(uv, DtCells(_Tile.xy, 0.03), _Tile.xy, 0.9, 40u);
    // The metres from the point to the other block's point: across the border and as far again.
    float2 across = -block.local + 2.0 * (block.edge + dot(block.local, block.towards)) * block.towards;
    AshBlock o;
    o.inside = step(0.0, ASH_LUMPS(uv - block.local / _Tile.xy)) * step(0.001, _Look.x);
    o.beyond = step(0.0, ASH_LUMPS(uv + across / _Tile.xy)) * step(0.001, _Look.x);
    o.edge = block.edge;
    return o;
}

// 1 in the cracks between blocks of one piece. Some stop short.
float AshCracks(AshBlock b, float2 uv, float reach) {
    float wide = b.edge + 0.0014 * (0.4 - DtNoise(uv, DtCells(_Tile.xy, 0.05), 42u));
    return b.inside * b.beyond * (1.0 - smoothstep(0.0004, 0.0016 + reach, wide)) * (1.0 - smoothstep(0.002, 0.01, reach));
}

// Pass 0 of the baked shader: the height in metres, then three values for the next step: how much a piece stands here,
// the rim of ash round one, and where the fire was hottest.
float4 AshHeight(float2 uv, float reach) {
    float fine = 1.0 - smoothstep(0.003, 0.012, reach);
    // Ash drifts into mounds and soft clumps.
    float height = AshMounds(uv)
        + 0.0004 * fine * DtFbm(uv, DtCells(_Tile.xy, 0.007), 16u, 2);

    // A piece stands above the ash with a bevelled edge, and the ash dips round it.
    AshBlock b = AshBlocks(uv);
    float top = b.inside * lerp(smoothstep(0.0, 0.0035 + reach, b.edge), 1.0, b.beyond);
    float rim = (1.0 - b.inside) * b.beyond * (1.0 - smoothstep(0.0, 0.008 + reach, b.edge));
    height += top * (0.004 + 0.002 * DtFbm(uv, DtCells(_Tile.xy, 0.06), 46u, 2) - 0.0011 * AshCracks(b, uv, reach))
        - 0.0016 * rim;

    // It glows in patches, where the fire was hottest.
    return float4(height, top, rim, AshHot(uv));
}

// Pass 1 of the baked shader: colour, smoothness and the light of the embers (linear), from the height and the three
// values that AshHeight gave for the same point.
void AshShade(float2 uv, float4 v, float reach, out float3 colour, out float smoothness, out float3 glow) {
    float fine = 1.0 - smoothstep(0.003, 0.012, reach);

    // Ash is paler on the heights and greyer in the hollows, with flecks of charcoal in it.
    float low = smoothstep(-0.006, 0.008, v.x);
    colour = lerp(_Deep.rgb, _Ash.rgb, low);
    colour *= 0.78 + 0.5 * AshFlecks(uv) + 0.13 * fine * DtNoise(uv, DtCells(_Tile.xy, 0.004), 44u);
    colour *= 1.0 - 0.5 * fine * smoothstep(0.78, 0.92, DtNoise(uv, DtCells(_Tile.xy, 0.007), 60u));
    smoothness = 0.04;

    // Charcoal is black with a little shine, grey in its cracks, and dusted with ash.
    float crack = AshCracks(AshBlocks(uv), uv, reach);
    float3 coal = _Charcoal.rgb * (0.75 + 0.5 * DtFbm(uv, DtCells(_Tile.xy, 0.02), 48u, 3));
    float dust = smoothstep(0.1, 0.7, DtFbm(uv, DtCells(_Tile.xy, 0.03), 52u, 3) + 0.15);
    coal = lerp(coal, _Ash.rgb * 0.75, 0.3 * dust);
    coal = lerp(coal, _Deep.rgb * 0.9, 0.55 * crack);
    colour = lerp(colour, coal, smoothstep(0.0, 0.6, v.y));
    smoothness = lerp(smoothness, 0.3 * (1.0 - dust) * (1.0 - crack), smoothstep(0.0, 0.6, v.y));

    // Embers glow in the gaps under the pieces and through their cracks, hottest where the fire was.
    float flicker = saturate(0.65 + 1.6 * DtFbm(uv, DtCells(_Tile.xy, 0.018), 56u, 3));
    float heat = saturate((v.z + 0.8 * crack) * v.w * flicker * 1.3);
    glow = lerp(float3(0.2, 0.005, 0.0), _Ember.rgb, smoothstep(0.2, 0.8, heat));
    glow = lerp(glow, float3(1.0, 0.6, 0.15), smoothstep(0.8, 1.0, heat)) * smoothstep(0.02, 0.5, heat);
    // Ash over a bed of embers glows dull red.
    glow += float3(0.045, 0.004, 0.0) * v.w * flicker * (1.0 - v.y) * smoothstep(0.1, 0.9, 1.0 - low);
    colour *= 1.0 - 0.6 * saturate(heat * 1.5);
    glow = saturate(glow);
}

#endif
