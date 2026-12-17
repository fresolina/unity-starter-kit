// The same surface as Bricks Lit.shader, lit by Precomputed Radiosity (com.acurati.precomputed-radiosity) when that package is
// installed, and by the fallback without it. A Procedural Surface with Precomputed Radiosity ticked uses it.
// Docs/procedural-materials/design.md, Per pixel.
Shader "Procedural Materials/Bricks Lit Radiosity" {
    Properties {
        // Not read here: the surface's mean colour, for what reads a material's base colour.
        [MainColor] _BaseColor("Mean Colour", Color) = (0.6, 0.45, 0.4, 1)
        [HideInInspector] [MainTexture] _BaseMap("Unused", 2D) = "white" {}
        _Detail("Detail", 2D) = "gray" {}
        _Tile("Tile", Vector) = (1.8, 1.8, 1, 1)
        _Cells("Cells", Vector) = (8, 24, 0.5, 0)
        _Brick("Brick", Vector) = (0.215, 0.065, 0.01, 0.006)
        _Wear("Wear", Vector) = (0.4, 0.1, 0, 0)
        _LightBrick("Light Brick", Color) = (0.69, 0.36, 0.26, 1)
        _DarkBrick("Dark Brick", Color) = (0.54, 0.25, 0.18, 1)
        _BurntBrick("Burnt Brick", Color) = (0.33, 0.21, 0.2, 1)
        _Mortar("Mortar", Color) = (0.68, 0.66, 0.62, 1)
        _Seed("Seed", Float) = 1
    }

    HLSLINCLUDE
    #define DT_MATERIAL_VALUES float4 _Tile; float4 _Cells; float4 _Brick; float4 _Wear; \
        float4 _LightBrick; float4 _DarkBrick; float4 _BurntBrick; float4 _Mortar;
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
            #pragma vertex LitPassVertex
            #pragma fragment LitPassFragment

            #include_with_pragmas "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLitKeywords.hlsl"
            #pragma multi_compile _ _PRECOMPUTED_RADIOSITY

            #define DT_RADIOSITY
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLitSetup.hlsl"
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsBricks.hlsl"
            #include "Packages/com.acurati.precomputed-radiosity/ShaderLibrary/RadiosityLit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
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

    Fallback "Procedural Materials/Bricks Lit"
}
