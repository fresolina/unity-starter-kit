// Draws the textures of WoodGenerator: U across the grain, V along it. See DynamicTexturesDerive.hlsl for what the two
// passes write.
Shader "Hidden/Dynamic Textures/Wood" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _EarlyWood("EarlyWood", Color) = (1, 1, 1, 1)
        [HideInInspector] _LateWood("LateWood", Color) = (1, 1, 1, 1)
        [HideInInspector] _Knot("Knot", Color) = (1, 1, 1, 1)
        [HideInInspector] _Paint("Paint", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesDerive.hlsl"

        float4 _Cells;      // boards across, boards along, 1 with gaps between boards, 1 with staggered end joints
        float4 _Board;      // width, length, gap, ring width
        float4 _Finish;     // smoothness, darkening, 1 when painted, share of knots
        float4 _EarlyWood, _LateWood, _Knot, _Paint;
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Height; then the grain (late wood and pores), the knot (-1 in a gap), and a value per board.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 p = uv * _Tile.xy;
                int boards = (int)_Cells.x;
                bool joints = _Cells.w > 0.5;
                int along = joints ? (int)_Cells.y : 1;
                float width = _Board.x, length_ = _Tile.y / along;
                float x = p.x / width;
                int column = DtWrap(int2((int)floor(x), 0), int2(boards, 1)).x;
                float y = p.y / length_ + (joints ? DtHash(int2(column, 0), 5).x : 0.0);
                int row = (int)floor(y);
                int2 id = int2(column, DtWrap(int2(0, row), int2(1, along)).y);
                float3 h = DtHash(id, 6), h2 = DtHash(id, 7);
                float2 local = float2((frac(x) - 0.5) * width, (y - row - 0.5) * length_);

                float gap = _Cells.z > 0.5 ? _Board.z * 0.5 : 0.0;
                float d = -1.0;
                if (gap > 0.0) {
                    d = DtRoundedBox(local, float2(width * 0.5 - gap, joints ? length_ * 0.5 - gap : length_), 0.002);
                }

                // A board is a flat cut through a trunk: c is a point's place from the pith, which wanders a little.
                float ringScale;
                float2 c = DtSawnCut(local.x, joints ? local.y : p.y, joints ? length_ : _Tile.y, joints, h, ringScale);
                c.x += 0.007 * DtNoise(uv, int2(boards, 6), 80 + id.x * 2 + id.y)
                    + 0.0025 * DtNoise(uv, int2(boards * 2, 14), 90);
                c.y += 0.003 * DtNoise(uv, int2(boards, 4), 100 + id.x * 2 + id.y);
                float knot = 0.0;
                for (int k = 0; k < 3; k++) {
                    float3 hk = DtHash(id * 7 + k, 8), hk2 = DtHash(id * 7 + k, 9);
                    if (hk2.x > _Finish.w) {
                        continue;
                    }
                    float2 q = local - float2((hk.x - 0.5) * width * 0.8, (hk.y - 0.5) * length_);
                    q.y -= length_ * round(q.y / length_);
                    q.y *= 0.55;
                    float radius = 0.005 + 0.010 * hk.z;
                    c.y += exp(-dot(q, q) / (radius * radius * 4.0)) * 0.03;
                    knot = max(knot, smoothstep(radius, radius * 0.7, length(q)));
                }
                float phase = length(c) / (_Board.w * ringScale) + 0.12 * DtNoise(uv, int2(boards * 24, 60), 120);
                float late = DtLateWood(phase, column, 0.0);

                float fibre = DtNoise(uv, int2(DtCells(_Tile.xy, 0.0022).x, 96), 130) * 0.6
                    + DtNoise(uv, int2(DtCells(_Tile.xy, 0.0012).x, 180), 131) * 0.4;
                float pore = saturate(DtNoise(uv, int2(DtCells(_Tile.xy, 0.0016).x, 140), 140) - 0.5) * 2.0;
                float height = 0.00025 * late + 0.00015 * fibre - 0.0003 * pore;
                if (gap > 0.0) {
                    height += 0.003 * smoothstep(0.0, -0.002, d) + (h2.x - 0.5) * 0.0008;
                }
                return float4(height, saturate(late + pore * 0.4), gap > 0.0 && d > 0.0 ? -1.0 : knot, h2.y);
            }
            ENDHLSL
        }

        Pass {
            Name "Surface"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            DtSurface Fragment(float4 position : SV_Position) {
                int2 texel = (int2)position.xy;
                float2 uv = DtUv(position);
                float4 s = _Height.Load(int3(texel, 0));
                float knot = saturate(s.z), grain = s.y;

                float3 colour = lerp(_EarlyWood.rgb, _LateWood.rgb, grain * 0.9) * (0.84 + 0.32 * s.w);
                colour = lerp(colour, _Knot.rgb * 0.5, knot);
                colour *= (1.0 + 0.25 * DtFbm(uv, DtCells(_Tile.xy, float2(0.07, 0.7)), 220, 3)) * _Finish.y;
                float smoothness = _Finish.x * (1.0 - 0.35 * grain);
                if (_Finish.z > 0.5) {
                    colour = _Paint.rgb * (1.0 + 0.05 * DtFbm(uv, DtCells(_Tile.xy, 0.15), 230, 3));
                    smoothness = _Finish.x;
                }
                if (s.z < -0.5) {
                    colour *= 0.15;
                    smoothness = 0.05;
                }
                return DtWrite(texel, s.x, colour, smoothness);
            }
            ENDHLSL
        }
    }
}
