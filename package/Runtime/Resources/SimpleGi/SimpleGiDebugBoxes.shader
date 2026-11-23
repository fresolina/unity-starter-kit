// Draws every Simple GI box with each face coloured by its cached light, over the scene.
// Used by SimpleGiSystem's debug view: Graphics.RenderPrimitives, 36 vertices per box, one instance per box.
Shader "Hidden/SimpleGi/DebugBoxes" {
    SubShader {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass {
            Name "SimpleGiDebugBoxes"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Off
            ZWrite On
            ZTest LEqual
            // Wins the depth test against the mesh the box was fitted to, which usually lies on the same surface.
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 4.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.acurati.simple-gi/ShaderLibrary/SimpleGiBoxes.hlsl"

            StructuredBuffer<SgBox> _SgBoxes;
            StructuredBuffer<uint2> _SgBoxSurfaces;
            StructuredBuffer<uint2> _SgFaceCache;
            int _SgDebugView; // SimpleGiSystem.DebugView: 1 indirect, 2 indirect x albedo, 3 albedo
            float _SgDebugExposure;

            struct Varyings {
                float4 positionCS : SV_POSITION;
                nointerpolation float3 color : COLOR0;
            };

            // Two triangles per face, as corners of the face square in its two tangent axes.
            static const float2 s_Corners[6] = {
                float2(-1.0, -1.0), float2(1.0, -1.0), float2(1.0, 1.0),
                float2(-1.0, -1.0), float2(1.0, 1.0), float2(-1.0, 1.0),
            };

            Varyings Vert(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID) {
                SgBox b = _SgBoxes[instanceId];
                uint face = vertexId / 6u;
                float2 corner = s_Corners[vertexId % 6u];
                uint axis = face >> 1;
                uint axisA = (axis + 1u) % 3u;
                uint axisB = (axis + 2u) % 3u;
                float3 position = SgBoxCenter(b)
                    + SgFaceNormal(b, face) * SgComponent(b.halfSize.xyz, axis)
                    + SgBoxAxis(b, axisA) * (corner.x * SgComponent(b.halfSize.xyz, axisA))
                    + SgBoxAxis(b, axisB) * (corner.y * SgComponent(b.halfSize.xyz, axisB));

                float3 indirect = SgFaceIrradiance(_SgFaceCache[instanceId * SG_FACES_PER_BOX + face]);
                float3 albedo = SgUnpackHalf4(_SgBoxSurfaces[instanceId]).rgb;

                Varyings output;
                // A switched-off box is moved outside the clip volume, so nothing of it is drawn.
                output.positionCS = SgBoxEnabled(b) ? TransformWorldToHClip(position) : float4(2.0, 2.0, 2.0, 1.0);
                output.color = _SgDebugView == 3 ? albedo
                    : (_SgDebugView == 2 ? indirect * albedo : indirect) * _SgDebugExposure;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target {
                return half4(input.color, 1.0);
            }
            ENDHLSL
        }
    }
}
