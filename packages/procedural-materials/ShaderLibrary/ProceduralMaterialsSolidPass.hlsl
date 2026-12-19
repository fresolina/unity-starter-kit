// URP's forward pass with one thing more: each vertex's place in a solid material (TEXCOORD3), handed to the surface
// function, which takes only a UV, through s_dtSolid. Include after LitForwardPass.hlsl, or with DT_TRACED_GI after Traced
// Surface GI's forward pass, or with DT_BAKED_GI after Baked GI's.
#ifndef PROCEDURAL_MATERIALS_SOLID_PASS_INCLUDED
#define PROCEDURAL_MATERIALS_SOLID_PASS_INCLUDED

#if defined(DT_TRACED_GI)
#define DT_LIT_FRAGMENT TracedGiLitPassFragment
#elif defined(DT_BAKED_GI)
#define DT_LIT_FRAGMENT BakedGiLitPassFragment
#else
#define DT_LIT_FRAGMENT LitPassFragment
#endif

// Baked GI's forward pass also takes what keeps an edge's pixel inside its triangle.
void DtSolidVertex(Attributes input, float3 solid : TEXCOORD3, out Varyings output, out float3 place : TEXCOORD9
#ifdef DT_BAKED_GI
    BAKED_GI_INSIDE_OUT(inside)
#endif
) {
#ifdef DT_BAKED_GI
    BakedGiLitPassVertex(input, output BAKED_GI_PASS_INSIDE(inside));
#else
    output = LitPassVertex(input);
#endif
    place = solid;
}

void DtSolidFragment(Varyings input, float3 place : TEXCOORD9
#ifdef DT_BAKED_GI
    , BakedGiInside inside
#endif
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
) {
    s_dtSolid = place;
    DT_LIT_FRAGMENT(input,
#ifdef DT_BAKED_GI
        inside,
#endif
        outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}

#endif
