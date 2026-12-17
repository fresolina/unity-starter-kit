// The same surface as Char Lit.shader, lit by the light of Baked GI (com.acurati.baked-gi) when that package is installed. A Procedural Surface
// with Baked GI ticked uses it: the per pixel path that Traced Surface GI's SubShader of Char Lit.shader takes, for Baked GI.
// CharGenerator's surface worked out in every pixel, lit as URP's Lit. UVs are in tiles of the texture, as for the baked
// textures. Docs/procedural-materials/design.md, Per pixel.
Shader "Procedural Materials/Char Lit Baked GI" {
    Properties {
        [MainColor] _BaseColor("Mean Colour", Color) = (0.2, 0.19, 0.18, 1)
        [HideInInspector] [MainTexture] _BaseMap("Unused", 2D) = "white" {}
        _Tile("Tile", Vector) = (0.5, 0.5, 1, 1)
        _Look("Look", Vector) = (0.7, 0.35, 0.5, 0)
        _Colour("Colour", Color) = (0.12, 0.11, 0.10, 1)
        _Sheen("Sheen", Color) = (0.27, 0.27, 0.29, 1)
        _Ash("Ash", Color) = (0.62, 0.60, 0.57, 1)
        _Ember("Ember", Color) = (1, 0.45, 0.08, 1)
        _Glow("Glow", Float) = 3
        _Seed("Seed", Float) = 1
    }

    HLSLINCLUDE
    #define DT_MATERIAL_VALUES float4 _Tile; float4 _Look; float4 _Colour; float4 _Sheen; float4 _Ash; float4 _Ember; float _Glow;
    ENDHLSL

    // With Baked GI installed: the surface lit by its light, and shadows cast as its own shader casts them.
    // No HLSLINCLUDE here: Unity would give it to the next SubShader too when this one is left out.
    SubShader {
        PackageRequirements { "com.acurati.baked-gi" }
        // The last tag has the package light moving objects with such a material from its probes.
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit"
            "BakedGi" = "Lit" }

        Pass {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex BakedGiLitPassVertex
            #pragma fragment BakedGiLitPassFragment

            #include_with_pragmas "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLitKeywords.hlsl"
            #pragma multi_compile _ _BAKED_GI

            #define DT_BAKED_GI
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLitSetup.hlsl"
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsCharSurface.hlsl"
            #include "Packages/com.acurati.baked-gi/ShaderLibrary/BakedGiLit.hlsl"
            #include "Packages/com.acurati.baked-gi/ShaderLibrary/BakedGiLitForwardPass.hlsl"
            ENDHLSL
        }

        Pass {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            // Set by Baked GI: both sides while a volume lights the scene.
            Cull [_BakedGiShadowCull]
            Offset [_BakedGiShadowSlope], [_BakedGiShadowUnits]

            HLSLPROGRAM
            #pragma vertex BakedGiShadowPassVertex
            #pragma fragment BakedGiShadowPassFragment
            #pragma multi_compile _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include_with_pragmas "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShadowPass.hlsl"
            #include "Packages/com.acurati.baked-gi/ShaderLibrary/BakedGiShadowPass.hlsl"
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

    // Without it: lit as URP's Lit.
    SubShader {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }

        Pass {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex LitPassVertex
            #pragma fragment LitPassFragment

            #include_with_pragmas "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLitKeywords.hlsl"

            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLitSetup.hlsl"
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsCharSurface.hlsl"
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
}
