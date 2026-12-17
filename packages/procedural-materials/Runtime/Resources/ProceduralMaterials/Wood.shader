// Draws the textures of WoodGenerator: U across the grain, V along it. See ProceduralMaterialsDerive.hlsl for what the two
// passes write.
Shader "Hidden/Procedural Materials/Wood" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _EarlyWood("EarlyWood", Color) = (1, 1, 1, 1)
        [HideInInspector] _LateWood("LateWood", Color) = (1, 1, 1, 1)
        [HideInInspector] _Knot("Knot", Color) = (1, 1, 1, 1)
        [HideInInspector] _Paint("Paint", Color) = (1, 1, 1, 1)
        [HideInInspector] _Rotten("Rotten", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"

        float4 _Cells;      // boards across, boards along, 1 with gaps between boards, 1 with staggered end joints
        float4 _Board;      // width, length, gap, ring width
        float4 _Finish;     // smoothness, darkening, 1 when painted, share of knots
        float4 _EarlyWood, _LateWood, _Knot, _Paint;
        float4 _Rot;        // rot, mould
        float4 _Rotten;

        // Decay, from noise alone so that both passes work out the same: how far gone the wood is (0 to 1), the cracks that
        // break it into small blocks and each block's value, beetle holes, and mould.
        void DtDecay(float2 uv, out float decay, out float crack, out float block, out float hole, out float mould) {
            float2 ragged = float2(DtFbm(uv, DtCells(_Tile.xy, 0.045), 300, 3), DtFbm(uv, DtCells(_Tile.xy, 0.045), 304, 3));
            float2 bent = uv + ragged * 0.018 / _Tile.xy;
            float low = 0.45 - 0.85 * _Rot.x;
            decay = smoothstep(low, low + 0.22, DtFbm(bent, DtCells(_Tile.xy, float2(0.25, 0.6)), 308, 4))
                * saturate(_Rot.x * 4.0);

            // Cubical rot: cracks across the grain and along it, a few centimetres apart.
            int2 count = DtCells(_Tile.xy, float2(0.028, 0.042));
            float2 jagged = float2(DtFbm(uv, DtCells(_Tile.xy, 0.02), 312, 3), DtFbm(uv, DtCells(_Tile.xy, 0.02), 316, 3));
            float2 at = (uv + (ragged * 0.02 + jagged * 0.009) / _Tile.xy) * count;
            int column = DtWrap(int2((int)floor(at.x), 0), count).x;
            at.y += DtHash1(int2(column, 0), 320);
            block = DtHash1(DtWrap((int2)floor(at), count), 321);
            float2 size = _Tile.xy / count;
            float2 in_ = frac(at) * size;
            // Not every block is broken off from the one next to it along the grain.
            int2 across = (int2)floor(at) + int2(0, in_.y * 2.0 > size.y ? 1 : 0);
            float crossing = DtHash1(DtWrap(across, count), 327) < 0.6 ? min(in_.y, size.y - in_.y) : 1.0;
            float edge = min(min(in_.x, size.x - in_.x), crossing);
            float width = 0.0004 + 0.0022 * saturate(2.0 * DtFbm(uv, DtCells(_Tile.xy, 0.07), 322, 3) + 0.5);
            crack = (1.0 - smoothstep(width * 0.4, width * 1.7, edge)) * smoothstep(0.35, 0.8, decay);

            // Beetle holes, at most one in each cell.
            int2 holes = DtCells(_Tile.xy, 0.028);
            float2 cell = uv * holes;
            int2 id = DtWrap((int2)floor(cell), holes);
            float3 h = DtHash(id, 324);
            float radius = 0.0008 + 0.0012 * h.z;
            float away = length((frac(cell) - 0.2 - 0.6 * h.xy) * _Tile.xy / holes);
            hole = DtHash1(id, 325) < 0.35 * _Rot.x ? smoothstep(radius * 1.3, radius * 0.7, away) : 0.0;

            float grown = DtFbm(bent, DtCells(_Tile.xy, 0.16), 340, 3) + 0.45 * DtFbm(uv, DtCells(_Tile.xy, 0.016), 344, 3);
            float from = 0.62 - 0.7 * _Rot.y;
            mould = smoothstep(from, from + 0.2, grown) * step(0.001, _Rot.y);
        }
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
                if (_Rot.x > 0.0 || _Rot.y > 0.0) {
                    float decay, crack, block, hole, mould;
                    DtDecay(uv, decay, crack, block, hole, mould);
                    // Rot eats the soft early wood first, so that the late wood stands proud.
                    height += -decay * (0.0008 + 0.0018 * (1.0 - late)) + (block - 0.5) * 0.0018 * decay - 0.0026 * crack
                        - 0.002 * hole + 0.0007 * mould;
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
                if (_Rot.x > 0.0 || _Rot.y > 0.0) {
                    float decay, crack, block, hole, mould;
                    DtDecay(uv, decay, crack, block, hole, mould);
                    float3 rotten = _Rotten.rgb * (1.0 + 0.6 * DtFbm(uv, DtCells(_Tile.xy, 0.03), 330, 3) + 0.4 * (block - 0.5)
                        + 0.2 * DtNoise(uv, DtCells(_Tile.xy, float2(0.003, 0.012)), 333)) * (0.8 + 0.5 * grain);
                    colour = lerp(colour, rotten, decay * 0.92);
                    colour *= 1.0 - 0.75 * max(crack, hole);
                    float3 pale = float3(0.30, 0.33, 0.26) * (1.0 + 0.5 * DtNoise(uv, DtCells(_Tile.xy, 0.007), 350));
                    colour = lerp(colour, pale, mould * 0.8);
                    // Soft wet wood shines a little; mould and cracks do not.
                    smoothness = lerp(lerp(smoothness, 0.24, decay), 0.03, max(mould, crack));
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
