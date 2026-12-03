// BrickGenerator's surface worked out in every pixel, lit as URP's Lit: the layout of the bricks is computed, so joints
// and edges are sharp at any distance, and the grain comes from the shared detail texture. UVs are in tiles, as for the
// baked textures. Docs/dynamic-textures/design.md, Per pixel.
Shader "Dynamic Textures/Bricks Lit" {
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

    SubShader {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }

        HLSLINCLUDE
        #define DT_MATERIAL_VALUES float4 _Tile; float4 _Cells; float4 _Brick; float4 _Wear; \
            float4 _LightBrick; float4 _DarkBrick; float4 _BurntBrick; float4 _Mortar;
        #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesLitSetup.hlsl"
        ENDHLSL

        Pass {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex LitPassVertex
            #pragma fragment LitPassFragment

            #include_with_pragmas "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesLitKeywords.hlsl"

            #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesBricks.hlsl"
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
