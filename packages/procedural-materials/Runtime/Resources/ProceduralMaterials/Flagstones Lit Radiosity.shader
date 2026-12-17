// The same surface as Flagstones Lit.shader, lit by Precomputed Radiosity (com.acurati.precomputed-radiosity) when that package is
// installed, and by the fallback without it. A Procedural Surface with Precomputed Radiosity ticked uses it.
// Docs/procedural-materials/design.md, Per pixel.
Shader "Procedural Materials/Flagstones Lit Radiosity" {
    Properties {
        [MainColor] _BaseColor("Mean Colour", Color) = (0.39, 0.38, 0.35, 1)
        [HideInInspector] [MainTexture] _BaseMap("Unused", 2D) = "white" {}
        _Tile("Tile", Vector) = (2.4, 2.4, 1, 1)
        _Stone("Stone", Vector) = (0.48, 0.016, 0.012, 0.25)
        _Look("Look", Vector) = (0.55, 0.3, 0.3, 0.15)
        _LightStone("Light Stone", Color) = (0.52, 0.5, 0.46, 1)
        _DarkStone("Dark Stone", Color) = (0.31, 0.3, 0.29, 1)
        _WarmStone("Warm Stone", Color) = (0.47, 0.39, 0.31, 1)
        _Grit("Grit", Color) = (0.27, 0.22, 0.17, 1)
        _Seed("Seed", Float) = 1
    }

    HLSLINCLUDE
    #define DT_MATERIAL_VALUES float4 _Tile; float4 _Stone; float4 _Look; float4 _LightStone; float4 _DarkStone; float4 _WarmStone; float4 _Grit;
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
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFlagstonesSurface.hlsl"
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

    Fallback "Procedural Materials/Flagstones Lit"
}
