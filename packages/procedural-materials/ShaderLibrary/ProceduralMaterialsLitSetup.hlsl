// What a per pixel surface shader includes before anything else of URP's, in every pass. Define DT_MATERIAL_VALUES
// first, as the declarations of the shader's own material values (a seed is declared here), and DT_BAKED_GI in a
// SubShader that reads Baked GI.
#ifndef PROCEDURAL_MATERIALS_LIT_SETUP_INCLUDED
#define PROCEDURAL_MATERIALS_LIT_SETUP_INCLUDED

#define _NORMALMAP 1
#define PROCEDURAL_MATERIALS_SEED_DECLARED

// Baked GI's light texture is read through URP's lightmap path (BakedGiLit.hlsl), which reads LIGHTMAP_ON
// as a value, here and in LitInput.hlsl.
#if defined(DT_BAKED_GI) && defined(_BAKED_GI)
    #undef LIGHTMAP_ON
    #define LIGHTMAP_ON 1
#endif

// The shader's values have to be in URP's material buffer, or the SRP Batcher leaves it out. LitInput.hlsl has one
// macro inside that buffer, which only debug views fill: this takes its place. A URP that drops the macro fails to
// compile here.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/DebugMipmapStreamingMacros.hlsl"
#undef UNITY_TEXTURE_STREAMING_DEBUG_VARS
#define UNITY_TEXTURE_STREAMING_DEBUG_VARS DT_MATERIAL_VALUES float _Seed

// URP's surface function gets another name, and the shader's own takes its place.
#define InitializeStandardLitSurfaceData DtUrpSurfaceData
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
#undef InitializeStandardLitSurfaceData

#if LIGHTMAP_ON && !defined(DT_BAKED_GI)
    #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLightmapReflections.hlsl"
#endif

#endif
