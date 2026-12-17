// The same surface as Wood Lit.shader, lit by Precomputed Radiosity (com.acurati.precomputed-radiosity) when that package is
// installed, and by the fallback without it. A Procedural Surface with Precomputed Radiosity ticked uses it.
// Docs/procedural-materials/design.md, Per pixel.
Shader "Procedural Materials/Wood Lit Radiosity" {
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

    HLSLINCLUDE
    #define DT_MATERIAL_VALUES float4 _Tile; float4 _Cells; float4 _Board; float4 _Finish; \
        float4 _EarlyWood; float4 _LateWood; float4 _Knot; float4 _Paint;
    ENDHLSL

    // With Precomputed Radiosity installed. No HLSLINCLUDE here, so that the fallback gets none of it.
    SubShader {
        PackageRequirements { "com.acurati.precomputed-radiosity" }
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }

        Pass {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DtSolidVertex
            #pragma fragment DtSolidFragment

            #include_with_pragmas "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLitKeywords.hlsl"
            #pragma multi_compile _ _PRECOMPUTED_RADIOSITY

            #define DT_RADIOSITY
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLitSetup.hlsl"
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsWood.hlsl"
            #include "Packages/com.acurati.precomputed-radiosity/ShaderLibrary/RadiosityLit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsSolidPass.hlsl"
            ENDHLSL
        }

        Pass {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include_with_pragmas "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShadowPass.hlsl"
            ENDHLSL
        }

        Pass {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #include_with_pragmas "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDepthOnlyPass.hlsl"
            ENDHLSL
        }

        // The faces' own normals: the bevels and grain are left out of effects that read this pass.
        Pass {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormalsOnly" }
            ZWrite On

            HLSLPROGRAM
            #include_with_pragmas "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDepthNormalsPass.hlsl"
            ENDHLSL
        }
    }

    Fallback "Procedural Materials/Wood Lit"
}
