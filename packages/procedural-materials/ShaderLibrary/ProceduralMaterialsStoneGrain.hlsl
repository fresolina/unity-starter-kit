// The grain of split rock, for StoneGenerator: grit at every size down to the texel, creases where it split, light and
// dark flecks. All of it from noise, so that no grain has a straight side. uv runs 0 to 1 over a
// tile that it repeats with. Include after ProceduralMaterialsNoise.hlsl.
#ifndef PROCEDURAL_MATERIALS_STONE_GRAIN_INCLUDED
#define PROCEDURAL_MATERIALS_STONE_GRAIN_INCLUDED

// The tone round 0.5, the height in metres, and 1 away from dark flecks. tile is metres.
void DtStoneGrain(float2 uv, float2 tile, out float tone, out float height, out float solid) {
    // Bent, or the noise's own grid would show.
    float2 bent = uv + float2(DtFbm(uv, DtCells(tile, 0.009), 401, 2), DtFbm(uv, DtCells(tile, 0.009), 405, 2))
        * 0.0014 / tile;
    float n0 = DtNoise(bent, DtCells(tile, 0.014), 410);
    float n1 = DtNoise(bent, DtCells(tile, 0.0068), 411);
    float n2 = DtNoise(bent.yx, DtCells(tile.yx, 0.0034), 412);
    float n3 = DtNoise(bent, DtCells(tile, 0.0018), 413);
    float n4 = DtNoise(bent.yx, DtCells(tile.yx, 0.00095), 414);
    tone = 0.5 + 0.12 * n0 + 0.13 * n1 + 0.16 * n2 + 0.2 * n3 + 0.2 * n4;
    // Flecks of a light mineral and of a dark one, a millimetre or two, of ragged shapes.
    float fleck = DtNoise(bent, DtCells(tile, 0.0028), 420) + 0.5 * n4;
    float light = saturate((fleck - 0.8) * 4.0);
    float dark = saturate((-fleck - 0.75) * 4.0);
    tone += 0.35 * light - 0.3 * dark;

    // Creases: the folds of a noise's size, sharp at the bottom.
    float creases = abs(DtFbm(bent, DtCells(tile, 0.045), 430, 4));
    height = 0.009 * creases + 0.0012 * n0 + 0.00075 * n1 + 0.00045 * n2 + 0.00028 * n3 + 0.00015 * n4
        - 0.0005 * dark;

    solid = 1.0 - 0.45 * dark;
}

#endif
