// BrickGenerator's surface worked out in every pixel, lit as URP's Lit: the layout of the bricks is computed, so joints
// and edges are sharp at any distance, and the grain comes from the shared detail texture. UVs are in tiles, as for the
// baked textures. Docs/procedural-materials/design.md, Per pixel.
Shader "Procedural Materials/Bricks Lit" {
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

    // With Traced Surface GI installed: the surface lit by its light, and shadows cast as its own shader casts them.
    // No HLSLINCLUDE here: Unity would give it to the next SubShader too when this one is left out.
    SubShader {
        PackageRequirements { "com.acurati.traced-surface-gi" }
        // The last tag has the package light moving objects with such a material from its probes.
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit"
            "TracedSurfaceGi" = "Lit" }

        Pass {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex LitPassVertex
            #pragma fragment TracedGiLitPassFragment

            #include_with_pragmas "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLitKeywords.hlsl"
            #pragma multi_compile _ _TRACED_SURFACE_GI
            #pragma multi_compile_fragment _ _TRACED_GI_FLICKER

            #define DT_TRACED_GI
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLitSetup.hlsl"
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsBricks.hlsl"
            #include "Packages/com.acurati.traced-surface-gi/ShaderLibrary/TracedGiLit.hlsl"
            #include "Packages/com.acurati.traced-surface-gi/ShaderLibrary/TracedGiLitForwardPass.hlsl"
            ENDHLSL
        }

        Pass {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            // Set by Traced Surface GI: both sides while a volume lights the scene.
            Cull [_TracedGiShadowCull]
            Offset [_TracedGiShadowSlope], [_TracedGiShadowUnits]

            HLSLPROGRAM
            #pragma vertex TracedGiShadowPassVertex
            #pragma fragment TracedGiShadowPassFragment
            #pragma multi_compile _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include_with_pragmas "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsShadowPass.hlsl"
            #include "Packages/com.acurati.traced-surface-gi/ShaderLibrary/TracedGiShadowPass.hlsl"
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
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsBricks.hlsl"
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
