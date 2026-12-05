// URP's forward pass with one thing more: each vertex's place in a solid material (TEXCOORD3), handed to the surface
// function, which takes only a UV, through s_dtSolid. Include after LitForwardPass.hlsl, or with DT_TRACED_GI after Traced Surface GI's forward pass.
#ifndef DYNAMIC_TEXTURES_SOLID_PASS_INCLUDED
#define DYNAMIC_TEXTURES_SOLID_PASS_INCLUDED

#ifdef DT_TRACED_GI
#define DT_LIT_FRAGMENT TracedGiLitPassFragment
#else
#define DT_LIT_FRAGMENT LitPassFragment
#endif

void DtSolidVertex(Attributes input, float3 solid : TEXCOORD3, out Varyings output, out float3 place : TEXCOORD9) {
    output = LitPassVertex(input);
    place = solid;
}

void DtSolidFragment(Varyings input, float3 place : TEXCOORD9, out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
) {
    s_dtSolid = place;
    DT_LIT_FRAGMENT(input, outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}

#endif
