// The lit shader of the baked textures of a Dynamic Surface with Baked GI ticked: Baked GI/Lit's own passes
// (com.acurati.baked-gi) when that package is installed, URP Lit's without it. Used by the "Surface Template ... Baked GI"
// materials; their properties are URP Lit's. Docs/dynamic-textures/design.md, Per pixel.
Shader "Dynamic Textures/Cached Lit Baked GI" {
    // Those of URP's Lit that the passes' states read or whose default matters.
    Properties {
        [MainTexture] _BaseMap("Albedo", 2D) = "white" {}
        [MainColor] _BaseColor("Color", Color) = (1, 1, 1, 1)
        _Smoothness("Smoothness", Range(0.0, 1.0)) = 0.5
        _Metallic("Metallic", Range(0.0, 1.0)) = 0.0
        _BumpScale("Scale", Float) = 1.0
        _BumpMap("Normal Map", 2D) = "bump" {}
        _Parallax("Height", Range(0.005, 0.08)) = 0.005
        _ParallaxMap("Height Map", 2D) = "black" {}
        [HideInInspector] _Cull("__cull", Float) = 2.0
        [HideInInspector] _SrcBlend("__src", Float) = 1.0
        [HideInInspector] _DstBlend("__dst", Float) = 0.0
        [HideInInspector] _SrcBlendAlpha("__srcA", Float) = 1.0
        [HideInInspector] _DstBlendAlpha("__dstA", Float) = 0.0
        [HideInInspector] _ZWrite("__zw", Float) = 1.0
        [HideInInspector] _AlphaToMask("__alphaToMask", Float) = 0.0
    }

    SubShader {
        PackageRequirements { "com.acurati.baked-gi" }
        // The last tag has the package light moving objects with such a material from its probes.
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit"
            "BakedGi" = "Lit" }

        UsePass "Baked GI/Lit/FORWARDLIT"
        UsePass "Baked GI/Lit/SHADOWCASTER"
        UsePass "Baked GI/Lit/GBUFFER"
        UsePass "Baked GI/Lit/DEPTHONLY"
        UsePass "Baked GI/Lit/DEPTHNORMALS"
    }

    SubShader {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }

        UsePass "Universal Render Pipeline/Lit/FORWARDLIT"
        UsePass "Universal Render Pipeline/Lit/SHADOWCASTER"
        UsePass "Universal Render Pipeline/Lit/GBUFFER"
        UsePass "Universal Render Pipeline/Lit/DEPTHONLY"
        UsePass "Universal Render Pipeline/Lit/DEPTHNORMALS"
    }
}
