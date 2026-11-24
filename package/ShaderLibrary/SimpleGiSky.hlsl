#ifndef SIMPLE_GI_SKY_INCLUDED
#define SIMPLE_GI_SKY_INCLUDED

// The sky: Unity's ambient probe, laid out as unity_SHAr, SHAg, SHAb, SHBr, SHBg, SHBb, SHC
// (SHCoefficients in SRP Core).
float4 _SgSky[7];

// The sky's light from direction n, in Unity's units. Unity stores the ambient probe convolved for
// diffuse light, so this equals what URP's SampleSH gives a surface facing n, and it is a blurred
// version of the sky's radiance: good enough for light that is averaged again over a hemisphere.
float3 SgSky(float3 n) {
    float4 v = float4(n, 1.0);
    float3 l01 = float3(dot(_SgSky[0], v), dot(_SgSky[1], v), dot(_SgSky[2], v));
    float4 vb = n.xyzz * n.yzzx;
    float3 l2 = float3(dot(_SgSky[3], vb), dot(_SgSky[4], vb), dot(_SgSky[5], vb))
        + _SgSky[6].rgb * (n.x * n.x - n.y * n.y);
    return max(0.0, l01 + l2);
}

#endif
