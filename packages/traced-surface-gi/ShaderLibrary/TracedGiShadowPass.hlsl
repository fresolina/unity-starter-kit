// The ShadowCaster pass's shaders of Traced Surface GI/Lit, and of the shaders of other packages that cast as it does.
// Include after URP's ShadowCasterPass.hlsl. Docs/traced-surface-gi/design.md, The backstop.
//
// While a volume lights the scene the pass draws both sides (Cull [_TracedGiShadowCull]), for the sun:
// - Back faces where they are, with no bias: they give shadows that start exactly at their casters. Only where the
//   shadow map is coarse are they nudged away from the sun.
// - Front faces moved away from the sun, as a backstop. Where two surfaces meet, a back face and the surface it shades
//   are equally far from the sun, and specks of sun came through; the front faces behind them close those.
// Lamps keep back faces only: their front faces are dropped per pixel.
//
// The pass's Offset moves every caster 3 texels of its slope towards the light, which closes a lamp's bright line along
// a wall's foot. For the sun that gave a sawtooth at the foot of a lit face and darkened thin floors far away, so the
// vertex shader takes it back; the backstop closes the sun's line instead.
#ifndef TRACED_GI_SHADOW_PASS_INCLUDED
#define TRACED_GI_SHADOW_PASS_INCLUDED

// The texels of slope the Offset moves towards the light: its -5.5 less the 2.5 of URP's slice bias.
#define TRACED_GI_SHADOW_OFFSET_TEXELS 3.0
// How far a front face is moved back: this many metres, and texels of its slope. A wall thinner than that has no
// backstop.
#define TRACED_GI_SHADOW_BACKSTOP 0.03
#define TRACED_GI_SHADOW_BACKSTOP_TEXELS 5.0
// A texel this large, in metres, is where back faces start to be moved away from the sun too: in a far cascade a floor's
// underside is less than a texel behind its top, and striped it.
#define TRACED_GI_SHADOW_FINE_TEXEL 0.0125

// The texels across one cascade of the main light's shadow map (TracedGiVolume), 0 while no volume lights the scene.
float _TracedGiShadowTexels;

Varyings TracedGiShadowPassVertex(Attributes input) {
    Varyings output = ShadowPassVertex(input);
#if !defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
    if (_TracedGiShadowTexels > 0.0) {
        // The light's view is orthographic: the rows of its matrix are its axes, 2 over its width long.
        float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
        float facing = dot(normalWS, _LightDirection);
        float3 right = UNITY_MATRIX_VP[0].xyz;
        float texel = 2.0 / (max(length(right), 1e-6) * _TracedGiShadowTexels);
        // The steeper of the two axes of the shadow map.
        float slope = max(abs(dot(normalWS, normalize(right))), abs(dot(normalWS, normalize(UNITY_MATRIX_VP[1].xyz))))
            / max(abs(facing), 0.1);
        float away = TRACED_GI_SHADOW_OFFSET_TEXELS * texel * slope + (facing > 0.0
            ? TRACED_GI_SHADOW_BACKSTOP + TRACED_GI_SHADOW_BACKSTOP_TEXELS * texel * slope
            : max(texel - TRACED_GI_SHADOW_FINE_TEXEL, 0.0) * slope);
        output.positionCS.z -= dot(UNITY_MATRIX_VP[2].xyz, _LightDirection) * away;
    }
#endif
    return output;
}

half4 TracedGiShadowPassFragment(Varyings input, bool frontFace : SV_IsFrontFace) : SV_TARGET {
#if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
    if (_TracedGiShadowTexels > 0.0 && frontFace) {
        discard;
    }
#endif
    return ShadowPassFragment(input);
}

#endif
