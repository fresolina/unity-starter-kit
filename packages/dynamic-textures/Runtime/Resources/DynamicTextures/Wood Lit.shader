// WoodGenerator's surface worked out in every pixel, lit as URP's Lit: boards, rings and knots are computed from the
// same trunk as the baked textures, so they stay sharp at any distance, and the fibres come from the shared detail
// texture. UVs are in tiles, as for the baked textures. Docs/dynamic-textures/design.md, Per pixel.
Shader "Dynamic Textures/Wood Lit" {
    Properties {
        // Not read here: the surface's mean colour, for what reads a material's base colour.
        [MainColor] _BaseColor("Mean Colour", Color) = (0.6, 0.47, 0.33, 1)
        [HideInInspector] [MainTexture] _BaseMap("Unused", 2D) = "white" {}
        _Detail("Detail", 2D) = "gray" {}
        _Tile("Tile", Vector) = (1.12, 4.48, 1, 1)
        _Cells("Cells", Vector) = (8, 2, 1, 1)
        _Board("Board", Vector) = (0.14, 2.24, 0.002, 0.0045)
        _Finish("Finish", Vector) = (0.38, 0.85, 0, 0.5)
        _EarlyWood("Early Wood", Color) = (0.76, 0.61, 0.44, 1)
        _LateWood("Late Wood", Color) = (0.56, 0.4, 0.26, 1)
        _Knot("Knot", Color) = (0.35, 0.23, 0.15, 1)
        _Paint("Paint", Color) = (0.85, 0.85, 0.82, 1)
        _Seed("Seed", Float) = 1
    }

    SubShader {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }

        HLSLINCLUDE
        #define DT_MATERIAL_VALUES float4 _Tile; float4 _Cells; float4 _Board; float4 _Finish; \
            float4 _EarlyWood; float4 _LateWood; float4 _Knot; float4 _Paint;
        #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesLitSetup.hlsl"
        ENDHLSL

        Pass {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DtSolidVertex
            #pragma fragment DtSolidFragment

            #include_with_pragmas "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesLitKeywords.hlsl"

            #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesWood.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
            #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesSolidPass.hlsl"
            ENDHLSL
        }

        Pass {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        Pass {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        // The faces' own normals: the bevels and grain are left out of effects that read this pass.
        Pass {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormalsOnly" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthNormalsPass.hlsl"
            ENDHLSL
        }
    }
}
