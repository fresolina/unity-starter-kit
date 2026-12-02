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
            #include "Packages/com.acurati.simple-gi/ShaderLibrary/SimpleGiSurfaces.hlsl"

            StructuredBuffer<SgBox> _SgBoxes;
            StructuredBuffer<uint2> _SgBoxTexels;
            StructuredBuffer<uint2> _SgBoxSurfaces;
            StructuredBuffer<uint2> _SgFaceCache;
            StructuredBuffer<uint> _SgBoxCoverage;
            int _SgDebugView; // SimpleGiSystem.DebugView: 1 indirect, 2 indirect x albedo, 3 albedo
            float _SgDebugExposure;

            struct Varyings {
                float4 positionCS : SV_POSITION;
                float3 boxPoint : TEXCOORD0; // the point in the box's own space, to find its texel
                nointerpolation uint box : TEXCOORD1;
                nointerpolation uint face : TEXCOORD2;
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

                Varyings output;
                // A switched-off box is moved outside the clip volume, so nothing of it is drawn.
                output.positionCS = SgBoxEnabled(b) ? TransformWorldToHClip(position) : float4(2.0, 2.0, 2.0, 1.0);
                output.boxPoint = SgToBox(b, position);
                output.box = instanceId;
                output.face = face;
                return output;
            }

            // Each texel in one flat colour, so the texels show: the texel of the surface the face sees at each cell.
            half4 Frag(Varyings input) : SV_Target {
                SgBox b = _SgBoxes[input.box];
                uint2 boxTexels = _SgBoxTexels[input.box];
                uint2 cell = SgCellAt(input.face, input.boxPoint, b.halfSize.xyz);
                if (SgBoxOpen(boxTexels)) {
                    // An open box is drawn only where its face sees a surface of its mesh: the shape rays are traced against.
                    uint i = cell.y * SG_COVERAGE_CELLS + cell.x;
                    uint word = input.box * SG_COVERAGE_WORDS_PER_BOX + input.face * SG_COVERAGE_WORDS_PER_FACE + (i >> 2);
                    if (((_SgBoxCoverage[word] >> (8u * (i & 3u))) & 0xFFu) == SG_COVERAGE_EMPTY) {
                        discard;
                    }
                }
                uint texel = SgOutsideTexel(input.box, boxTexels, input.face, cell);
                float3 indirect = SgFaceIrradiance(_SgFaceCache[texel]);
                float3 albedo = SgUnpackHalf4(_SgBoxSurfaces[input.box]).rgb;
                float3 color = _SgDebugView == 3 ? albedo
                    : (_SgDebugView == 2 ? indirect * albedo : indirect) * _SgDebugExposure;
                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }
}
