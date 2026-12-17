// A per pixel surface shader's ShadowCaster pass, but for its render state. Include with its pragmas.
#pragma target 3.5
#pragma multi_compile_instancing
#pragma multi_compile _ LOD_FADE_CROSSFADE
#include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsLitSetup.hlsl"
#include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
