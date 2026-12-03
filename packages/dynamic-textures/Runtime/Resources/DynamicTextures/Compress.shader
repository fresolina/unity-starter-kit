// Block compression on the GPU: each pixel of the target is one 4 x 4 block of the source, as 128 bits, which are then
// copied into a compressed texture (TextureCompressor.cs).
Shader "Hidden/Dynamic Textures/Compress" {
    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 4.5
        #pragma editor_sync_compilation
        #pragma vertex Vertex

        Texture2D<float4> _Source;
        float _Mip;
        float _Srgb;    // 1 when the source is read as linear colour and the blocks hold it sRGB encoded

        float4 Vertex(uint id : SV_VertexID) : SV_Position {
            return float4(float2((id << 1) & 2, id & 2) * 2.0 - 1.0, 0.0, 1.0);
        }

        float3 ToSrgb(float3 c) {
            return c <= 0.0031308 ? c * 12.92 : 1.055 * pow(abs(c), 1.0 / 2.4) - 0.055;
        }

        // The block's texels as they are to be stored, 0 to 255.
        void ReadBlock(float4 position, out float4 texels[16]) {
            int2 origin = (int2)position.xy * 4;
            [unroll] for (int i = 0; i < 16; i++) {
                float4 t = _Source.Load(int3(origin + int2(i & 3, i >> 2), (int)_Mip));
                if (_Srgb > 0.5) {
                    t.rgb = ToSrgb(t.rgb);
                }
                texels[i] = saturate(t) * 255.0;
            }
        }

        // Writes the lowest count bits of value at a bit position of the block, and moves past them.
        void Put(inout uint4 block, inout uint at, uint value, uint count) {
            uint word = at >> 5, shift = at & 31;
            block[word] |= value << shift;
            if (shift + count > 32) {
                block[word + 1] |= value >> (32 - shift);
            }
            at += count;
        }
        ENDHLSL

        // BC7, mode 6 only: one line through the block's colours and alpha, sixteen steps along it.
        Pass {
            Name "BC7"
            HLSLPROGRAM
            #pragma fragment Fragment

            // An endpoint as seven bits a channel and one low bit shared by all four, whichever low bit comes closer.
            void Quantize(float4 value, out uint4 bits, out uint low) {
                float best = 1e30;
                bits = 0;
                low = 0;
                for (uint p = 0; p < 2; p++) {
                    uint4 q = (uint4)clamp(round((value - p) * 0.5), 0.0, 127.0);
                    float4 off = q * 2.0 + p - value;
                    float error = dot(off, off);
                    if (error < best) {
                        best = error;
                        bits = q;
                        low = p;
                    }
                }
            }

            float Step(float4 texel, float4 a, float4 d, float dd) {
                return round(saturate(dot(texel - a, d) / dd) * 15.0);
            }

            uint4 Fragment(float4 position : SV_Position) : SV_Target {
                float4 texels[16];
                ReadBlock(position, texels);
                float4 mean = 0.0, low = 255.0, high = 0.0;
                int i;
                [unroll] for (i = 0; i < 16; i++) {
                    mean += texels[i] / 16.0;
                    low = min(low, texels[i]);
                    high = max(high, texels[i]);
                }
                // The line's direction: the principal axis, by repeated multiplication with the covariance.
                float4x4 covariance = (float4x4)0;
                [unroll] for (i = 0; i < 16; i++) {
                    float4 d = texels[i] - mean;
                    covariance += float4x4(d * d.x, d * d.y, d * d.z, d * d.w);
                }
                float4 axis = high - low + 0.001;
                [unroll] for (i = 0; i < 8; i++) {
                    axis = mul(covariance, axis);
                    axis /= max(max(abs(axis.x), abs(axis.y)), max(max(abs(axis.z), abs(axis.w)), 1e-10));
                }
                // A flat block has no axis.
                axis = dot(axis, axis) > 0.0 ? normalize(axis) : (float4)0.5;
                float from = 0.0, to = 0.0;
                [unroll] for (i = 0; i < 16; i++) {
                    float t = dot(texels[i] - mean, axis);
                    from = min(from, t);
                    to = max(to, t);
                }
                float4 a = mean + axis * from, b = mean + axis * to;

                // Once more: the endpoints that fit the steps the texels chose best, by least squares.
                float aa = 0.0, ab = 0.0, bb = 0.0;
                float4 ax = 0.0, bx = 0.0;
                float4 line_ = b - a;
                float length2 = max(dot(line_, line_), 1e-6);
                [unroll] for (i = 0; i < 16; i++) {
                    float w = Step(texels[i], a, line_, length2) / 15.0;
                    aa += (1.0 - w) * (1.0 - w);
                    ab += w * (1.0 - w);
                    bb += w * w;
                    ax += (1.0 - w) * texels[i];
                    bx += w * texels[i];
                }
                float determinant = aa * bb - ab * ab;
                if (determinant > 1e-4) {
                    a = clamp((ax * bb - bx * ab) / determinant, 0.0, 255.0);
                    b = clamp((bx * aa - ax * ab) / determinant, 0.0, 255.0);
                }

                uint4 qa, qb;
                uint pa, pb;
                Quantize(a, qa, pa);
                Quantize(b, qb, pb);
                float4 e0 = qa * 2.0 + pa, d = qb * 2.0 + pb - e0;
                float dd = max(dot(d, d), 1e-6);
                uint steps[16];
                [unroll] for (i = 0; i < 16; i++) {
                    steps[i] = (uint)Step(texels[i], e0, d, dd);
                }
                // The first texel's step is stored without its top bit: turn the line round where that bit is set.
                if (steps[0] > 7) {
                    uint4 q = qa;
                    qa = qb;
                    qb = q;
                    uint p = pa;
                    pa = pb;
                    pb = p;
                    [unroll] for (i = 0; i < 16; i++) {
                        steps[i] = 15 - steps[i];
                    }
                }
                uint4 block = 0;
                uint at = 0;
                Put(block, at, 64, 7);  // mode 6
                [unroll] for (i = 0; i < 4; i++) {
                    Put(block, at, qa[i], 7);
                    Put(block, at, qb[i], 7);
                }
                Put(block, at, pa, 1);
                Put(block, at, pb, 1);
                Put(block, at, steps[0], 3);
                [unroll] for (i = 1; i < 16; i++) {
                    Put(block, at, steps[i], 4);
                }
                return block;
            }
            ENDHLSL
        }

        // BC5: the red and green channels, each with its own two ends and eight steps between them.
        Pass {
            Name "BC5"
            HLSLPROGRAM
            #pragma fragment Fragment

            uint2 Channel(float values[16]) {
                float low = 255.0, high = 0.0;
                int i;
                [unroll] for (i = 0; i < 16; i++) {
                    low = min(low, values[i]);
                    high = max(high, values[i]);
                }
                low = round(low);
                high = round(high);
                uint4 block = 0;
                uint at = 0;
                Put(block, at, (uint)high, 8);
                Put(block, at, (uint)low, 8);
                [unroll] for (i = 0; i < 16; i++) {
                    uint step = high > low ? (uint)round(saturate((values[i] - low) / (high - low)) * 7.0) : 7;
                    // Stored as: 0 the high end, 1 the low end, 2 to 7 from high to low between them.
                    uint index = step == 7 ? 0 : step == 0 ? 1 : 8 - step;
                    Put(block, at, index, 3);
                }
                return block.xy;
            }

            uint4 Fragment(float4 position : SV_Position) : SV_Target {
                float4 texels[16];
                ReadBlock(position, texels);
                float red[16], green[16];
                [unroll] for (int i = 0; i < 16; i++) {
                    red[i] = texels[i].r;
                    green[i] = texels[i].g;
                }
                return uint4(Channel(red), Channel(green));
            }
            ENDHLSL
        }

        // A mip of a texture as it samples, compressed or not: how the tests read one.
        Pass {
            Name "Read"
            HLSLPROGRAM
            #pragma fragment Fragment

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float4 t = _Source.Load(int3((int2)position.xy, (int)_Mip));
                if (_Srgb > 0.5) {
                    t.rgb = ToSrgb(t.rgb);
                }
                return t;
            }
            ENDHLSL
        }
    }
}
