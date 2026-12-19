// Where the GPU's own centroid lies in a pixel, and which samples it says are covered: for TexelLinkedGiEdgePixelTests.
Shader "Hidden/Texel Linked GI/Tests/Sample Places" {
    SubShader {
        Pass {
            Cull Off
            ZTest Always
            ZWrite Off
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            float _Angle;
            struct Varyings {
                float4 positionCS : SV_Position;
                noperspective float2 centre : CENTRE;
                noperspective centroid float2 inside : INSIDE;
            };

            Varyings Vert(uint id : SV_VertexID) {
                float angle = _Angle + id * 2.0943951;
                float2 at = float2(cos(angle), sin(angle)) * (id == 0u ? 0.93 : 0.71);
                Varyings o;
                o.positionCS = float4(at, 0.5, 1.0);
                o.centre = o.inside = at * 64.0;
                return o;
            }

            // In steps of the derivatives, as the shaders use the places. The alpha tells the resolved samples' share.
            float4 Frag(Varyings i, uint coverage : SV_Coverage) : SV_Target {
                float2 place = float2((i.inside.x - i.centre.x) / ddx(i.centre.x), (i.inside.y - i.centre.y) / ddy(i.centre.y));
                return float4(place + 1.0, (float)(coverage & 255u), 1.0);
            }
            ENDHLSL
        }
    }
}
