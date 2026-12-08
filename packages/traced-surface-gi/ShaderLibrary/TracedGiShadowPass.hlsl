// The ShadowCaster pass's vertex shader of Traced Surface GI/Lit, and of the shaders of other packages that cast as it
// does. Include after URP's ShadowCasterPass.hlsl.
//
// The pass's Offset moves back faces toward the light by 3 texels of their own slope. In the far cascades a texel is
// large, and that is more than a floor or a wall is thick: its far side then shadows its lit side. This moves them back
// by what is over TRACED_GI_SHADOW_PUSH, and by a texel of slope more for the soft filter's reach. Nothing where the
// texels are small (Docs/traced-surface-gi/design.md, Thin walls in the far cascades).
#ifndef TRACED_GI_SHADOW_PASS_INCLUDED
#define TRACED_GI_SHADOW_PASS_INCLUDED

// Metres.
#define TRACED_GI_SHADOW_PUSH 0.05

// The texels across one cascade of the main light's shadow map (TracedGiVolume), 0 while no volume lights the scene.
float _TracedGiShadowTexels;

Varyings TracedGiShadowPassVertex(Attributes input) {
    Varyings output = ShadowPassVertex(input);
#if !defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
    if (_TracedGiShadowTexels > 0.0) {
        // The light's view is orthographic: the rows of its matrix are its axes, 2 over its width long.
        float3 right = UNITY_MATRIX_VP[0].xyz;
        float texel = 2.0 / (max(length(right), 1e-6) * _TracedGiShadowTexels);
        float excess = max(4.0 * texel - TRACED_GI_SHADOW_PUSH, 0.0);
        float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
        // The slope as the hardware takes it: the steeper of the two axes of the shadow map.
        float slope = max(abs(dot(normalWS, normalize(right))), abs(dot(normalWS, normalize(UNITY_MATRIX_VP[1].xyz))))
            / max(abs(dot(normalWS, _LightDirection)), 0.1);
        output.positionCS.z -= dot(UNITY_MATRIX_VP[2].xyz, _LightDirection) * excess * slope;
    }
#endif
    return output;
}

#endif
