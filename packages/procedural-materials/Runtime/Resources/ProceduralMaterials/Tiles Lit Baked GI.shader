// The same surface as Tiles Lit.shader, lit by the light of Baked GI (com.acurati.baked-gi) when that package is installed. A Procedural Surface
// with Baked GI ticked uses it: the per pixel path that Traced Surface GI's SubShader of Tiles Lit.shader takes, for Baked GI.
// TileGenerator's surface worked out in every pixel, lit as URP's Lit. UVs are in tiles of the texture, as for the baked
// textures. Docs/procedural-materials/design.md, Per pixel.
Shader "Procedural Materials/Tiles Lit Baked GI" {
    Properties {
        // Not read here: the surface's mean colour, for what reads a material's base colour.
        [MainColor] _BaseColor("Mean Colour", Color) = (0.85, 0.86, 0.84, 1)
        [HideInInspector] [MainTexture] _BaseMap("Unused", 2D) = "white" {}
        _Detail("Detail", 2D) = "gray" {}
        _Tile("Tile", Vector) = (1.224, 1.224, 1, 1)
        _Cells("Cells", Vector) = (8, 8, 0, 0)
        _Size("Size", Vector) = (0.15, 0.15, 0.003, 0)
        _Look("Look", Vector) = (0.88, 0.3, 0, 0)
        _Colour("Colour", Color) = (0.88, 0.89, 0.87, 1)
        _OtherColour("Other Colour", Color) = (0.84, 0.86, 0.84, 1)
        _GroutColour("Grout Colour", Color) = (0.62, 0.61, 0.58, 1)
        _Seed("Seed", Float) = 1
    }

    HLSLINCLUDE
    #define DT_MATERIAL_VALUES float4 _Tile; float4 _Cells; float4 _Size; float4 _Look; \
        float4 _Colour; float4 _OtherColour; float4 _GroutColour;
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
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsTiles.hlsl"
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
            #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsTiles.hlsl"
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
