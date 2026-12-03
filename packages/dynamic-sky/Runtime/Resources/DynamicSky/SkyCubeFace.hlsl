#ifndef ACURATI_DYNAMIC_SKY_CUBE_FACE
#define ACURATI_DYNAMIC_SKY_CUBE_FACE

float _DSky_Face;

// The direction of a point of a cubemap's face, uv from the face's first texel, in the layout cubemaps are sampled with.
float3 DSkyCubeDirection(float2 uv) {
    float2 c = uv * 2.0 - 1.0;
    int face = (int)_DSky_Face;
    if (face == 0) {
        return float3(1.0, -c.y, -c.x);
    }
    if (face == 1) {
        return float3(-1.0, -c.y, c.x);
    }
    if (face == 2) {
        return float3(c.x, 1.0, c.y);
    }
    if (face == 3) {
        return float3(c.x, -1.0, -c.y);
    }
    if (face == 4) {
        return float3(c.x, -c.y, 1.0);
    }
    return float3(-c.x, -c.y, -1.0);
}

#endif
