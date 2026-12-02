// Outlines every Simple GI box: its twelve edges as lines, each box in its own colour so neighbouring boxes tell apart.
// Used by SimpleGiSystem's Box Outlines: Graphics.RenderPrimitives with lines, 24 vertices per box, one instance per box.
Shader "Hidden/SimpleGi/DebugBoxOutlines" {
    SubShader {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass {
            Name "SimpleGiDebugBoxOutlines"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 4.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.acurati.simple-gi/ShaderLibrary/SimpleGiBoxes.hlsl"

            StructuredBuffer<SgBox> _SgBoxes;

            struct Varyings {
                float4 positionCS : SV_POSITION;
                nointerpolation half3 color : COLOR;
            };

            // A bright colour per box, from a hash of its index.
            half3 BoxColor(uint box) {
                uint h = box * 747796405u + 2891336453u;
                h = ((h >> ((h >> 28u) + 4u)) ^ h) * 277803737u;
                float hue = (float)((h >> 22u) ^ h) / 4294967295.0;
                float3 rgb = saturate(abs(frac(hue + float3(0.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0) - 1.0);
                return (half3)lerp(rgb, 1.0, 0.25);
            }

            Varyings Vert(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID) {
                SgBox b = _SgBoxes[instanceId];
                // Edge e runs along axis e / 4; the two bits of e % 4 pick its side along the other two axes.
                uint edge = vertexId >> 1;
                uint axis = edge >> 2;
                uint axisA = (axis + 1u) % 3u;
                uint axisB = (axis + 2u) % 3u;
                float3 position = SgBoxCenter(b)
                    + SgBoxAxis(b, axis) * (((vertexId & 1u) != 0u ? 1.0 : -1.0) * SgComponent(b.halfSize.xyz, axis))
                    + SgBoxAxis(b, axisA) * (((edge & 1u) != 0u ? 1.0 : -1.0) * SgComponent(b.halfSize.xyz, axisA))
                    + SgBoxAxis(b, axisB) * (((edge & 2u) != 0u ? 1.0 : -1.0) * SgComponent(b.halfSize.xyz, axisB));
                // Pulled 0.3 % of the way towards the camera, so an edge lying on the box's own faces (debug view) or on
                // its mesh is not hidden by them.
                position += (GetCameraPositionWS() - position) * 0.003;

                Varyings output;
                // A switched-off box is moved outside the clip volume, so nothing of it is drawn.
                output.positionCS = SgBoxEnabled(b) ? TransformWorldToHClip(position) : float4(2.0, 2.0, 2.0, 1.0);
                output.color = BoxColor(instanceId);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target {
                return half4(input.color, 1.0);
            }
            ENDHLSL
        }
    }
}
