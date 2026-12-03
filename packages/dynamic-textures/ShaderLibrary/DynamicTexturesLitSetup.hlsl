// What a per pixel surface shader includes before anything else of URP's, in every pass. Define DT_MATERIAL_VALUES
// first, as the declarations of the shader's own material values (a seed is declared here).
#ifndef DYNAMIC_TEXTURES_LIT_SETUP_INCLUDED
#define DYNAMIC_TEXTURES_LIT_SETUP_INCLUDED

#define _NORMALMAP 1
#define DYNAMIC_TEXTURES_SEED_DECLARED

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

#endif
