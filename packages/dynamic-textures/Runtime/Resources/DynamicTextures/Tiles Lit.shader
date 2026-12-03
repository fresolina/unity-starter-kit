// TileGenerator's surface worked out in every pixel, lit as URP's Lit. UVs are in tiles of the texture, as for the baked
// textures. Docs/dynamic-textures/design.md, Per pixel.
Shader "Dynamic Textures/Tiles Lit" {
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

    SubShader {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }

        HLSLINCLUDE
        #define DT_MATERIAL_VALUES float4 _Tile; float4 _Cells; float4 _Size; float4 _Look; \
            float4 _Colour; float4 _OtherColour; float4 _GroutColour;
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

            #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesTiles.hlsl"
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
