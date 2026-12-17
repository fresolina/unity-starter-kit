// Block compression on the GPU: each pixel of the target is one 4 x 4 block of the source, as 128 bits, which are then
// copied into a compressed texture (TextureCompressor.cs).
Shader "Hidden/Procedural Materials/Compress" {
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

        // The ends of a line through the block's texels: along their principal axis, as far as the texels reach.
        void FitLine(float4 texels[16], out float4 a, out float4 b) {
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
            a = mean + axis * from;
            b = mean + axis * to;
        }

        // Moves the ends of a line to those that fit best the weights (0 to 1) the texels took on it, by least squares.
        void Refit(float4 texels[16], float weights[16], inout float4 a, inout float4 b) {
            float aa = 0.0, ab = 0.0, bb = 0.0;
            float4 ax = 0.0, bx = 0.0;
            [unroll] for (int i = 0; i < 16; i++) {
                float w = weights[i];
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
        }

        // ASTC 4 x 4, one partition, a weight a texel. The layout is that of the Khronos Data Format Specification.
        // A block's weights are read from its top bit downwards: written upwards as any other bits, then reversed.
        uint4 Reversed(uint4 bits) {
            return uint4(reversebits(bits.w), reversebits(bits.z), reversebits(bits.y), reversebits(bits.x));
        }

        // For each wanted value: the closest of the 192 that the colour block's endpoints can be (low byte), and above
        // it that one's code, six bits and then its trit.
        float _AstcEndpoints[256];
        // For five trits, as a number to base 3 with the first lowest: the eight bits that hold them.
        float _AstcTrits[243];

        // Weights of three bits, as the decoder reads them, in 64ths.
        static const float AstcEighths[8] = { 0.0, 9.0, 18.0, 27.0, 37.0, 46.0, 55.0, 64.0 };

        // Colour with alpha (endpoint mode 12): one line, eight steps along it, endpoints of 192 levels.
        uint4 AstcColourBlock(float4 position) {
            float4 texels[16];
            ReadBlock(position, texels);
            float4 a, b;
            FitLine(texels, a, b);
            float weights[16];
            int i;
            [unroll] for (int round_ = 0; round_ < 2; round_++) {
                float4 d = b - a;
                float dd = max(dot(d, d), 1e-6);
                [unroll] for (i = 0; i < 16; i++) {
                    weights[i] = AstcEighths[(uint)round(saturate(dot(texels[i] - a, d) / dd) * 7.0)] / 64.0;
                }
                Refit(texels, weights, a, b);
            }
            float4 e0, e1;
            uint4 code0, code1;
            [unroll] for (i = 0; i < 4; i++) {
                uint to0 = (uint)_AstcEndpoints[(uint)round(a[i])], to1 = (uint)_AstcEndpoints[(uint)round(b[i])];
                e0[i] = to0 & 255;
                code0[i] = to0 >> 8;
                e1[i] = to1 & 255;
                code1[i] = to1 >> 8;
            }
            // A second end darker than the first would be read as another encoding: such a line is turned round.
            if (dot(e1.rgb, 1.0) < dot(e0.rgb, 1.0)) {
                float4 e = e0;
                e0 = e1;
                e1 = e;
                uint4 c = code0;
                code0 = code1;
                code1 = c;
            }
            uint4 weightBits = 0;
            uint weightAt = 0;
            float4 d = e1 - e0;
            float dd = max(dot(d, d), 1e-6);
            [unroll] for (i = 0; i < 16; i++) {
                Put(weightBits, weightAt, (uint)round(saturate(dot(texels[i] - e0, d) / dd) * 7.0), 3);
            }
            // In the block's order: red of both ends, green, blue, alpha.
            uint values[8] = { code0.r, code1.r, code0.g, code1.g, code0.b, code1.b, code0.a, code1.a };
            uint bits[8], trits[8];
            [unroll] for (i = 0; i < 8; i++) {
                bits[i] = values[i] & 63;
                trits[i] = values[i] >> 6;
            }
            uint first = (uint)_AstcTrits[trits[0] + 3 * trits[1] + 9 * trits[2] + 27 * trits[3] + 81 * trits[4]];
            uint second = (uint)_AstcTrits[trits[5] + 3 * trits[6] + 9 * trits[7]];
            uint4 block = 0;
            uint at = 0;
            Put(block, at, 0x53, 11);   // 4 x 4 weights of three bits
            Put(block, at, 0, 2);       // one partition
            Put(block, at, 12, 4);      // RGBA, both ends in full
            Put(block, at, bits[0], 6);
            Put(block, at, first & 3, 2);
            Put(block, at, bits[1], 6);
            Put(block, at, (first >> 2) & 3, 2);
            Put(block, at, bits[2], 6);
            Put(block, at, (first >> 4) & 1, 1);
            Put(block, at, bits[3], 6);
            Put(block, at, (first >> 5) & 3, 2);
            Put(block, at, bits[4], 6);
            Put(block, at, first >> 7, 1);
            Put(block, at, bits[5], 6);
            Put(block, at, second & 3, 2);
            Put(block, at, bits[6], 6);
            Put(block, at, (second >> 2) & 3, 2);
            Put(block, at, bits[7], 6);
            Put(block, at, (second >> 4) & 1, 1);
            return block | Reversed(weightBits);
        }

        // Weights of two bits, as the decoder reads them, in 64ths.
        static const float AstcQuarters[4] = { 0.0, 21.0, 43.0, 64.0 };

        // One channel's two ends, in full bytes, and its four steps between them.
        void AstcChannel(float values[16], out uint low, out uint high, out uint steps[16]) {
            float a = 255.0, b = 0.0;
            int i;
            [unroll] for (i = 0; i < 16; i++) {
                a = min(a, values[i]);
                b = max(b, values[i]);
            }
            [unroll] for (int round_ = 0; round_ < 3; round_++) {
                float aa = 0.0, ab = 0.0, bb = 0.0, ax = 0.0, bx = 0.0;
                [unroll] for (i = 0; i < 16; i++) {
                    float w = AstcQuarters[(uint)round(saturate((values[i] - a) / max(b - a, 1e-3)) * 3.0)] / 64.0;
                    aa += (1.0 - w) * (1.0 - w);
                    ab += w * (1.0 - w);
                    bb += w * w;
                    ax += (1.0 - w) * values[i];
                    bx += w * values[i];
                }
                float determinant = aa * bb - ab * ab;
                if (determinant > 1e-4) {
                    a = clamp((ax * bb - bx * ab) / determinant, 0.0, 255.0);
                    b = clamp((bx * aa - ax * ab) / determinant, 0.0, 255.0);
                }
            }
            low = (uint)round(a);
            high = (uint)round(b);
            [unroll] for (i = 0; i < 16; i++) {
                float t = high == low ? 0.0 : (values[i] - (float)low) / ((float)high - (float)low);
                steps[i] = (uint)round(saturate(t) * 3.0);
            }
        }

        // The green and alpha channels, each with its own ends and weights (endpoint mode 4, two weight planes). Green is
        // stored as the block's luminance, so red and blue read the same.
        uint4 AstcTwoBlock(float4 position) {
            float4 texels[16];
            ReadBlock(position, texels);
            float green[16], alpha[16];
            int i;
            [unroll] for (i = 0; i < 16; i++) {
                green[i] = texels[i].g;
                alpha[i] = texels[i].a;
            }
            uint green0, green1, alpha0, alpha1;
            uint greenSteps[16], alphaSteps[16];
            AstcChannel(green, green0, green1, greenSteps);
            AstcChannel(alpha, alpha0, alpha1, alphaSteps);
            uint4 weightBits = 0;
            uint weightAt = 0;
            [unroll] for (i = 0; i < 16; i++) {
                Put(weightBits, weightAt, greenSteps[i], 2);
                Put(weightBits, weightAt, alphaSteps[i], 2);
            }
            uint4 block = 0;
            uint at = 0;
            Put(block, at, 0x442, 11);  // 4 x 4 weights of two bits, two planes
            Put(block, at, 0, 2);       // one partition
            Put(block, at, 4, 4);       // luminance and alpha, both ends in full
            Put(block, at, green0, 8);
            Put(block, at, green1, 8);
            Put(block, at, alpha0, 8);
            Put(block, at, alpha1, 8);
            at = 62;
            Put(block, at, 3, 2);       // the second plane is alpha's
            return block | Reversed(weightBits);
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
                float4 a, b;
                int i;
                FitLine(texels, a, b);

                // Once more: the endpoints that fit the steps the texels chose best.
                float weights[16];
                float4 line_ = b - a;
                float length2 = max(dot(line_, line_), 1e-6);
                [unroll] for (i = 0; i < 16; i++) {
                    weights[i] = Step(texels[i], a, line_, length2) / 15.0;
                }
                Refit(texels, weights, a, b);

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

        Pass {
            Name "ASTC Colour"
            HLSLPROGRAM
            #pragma fragment Fragment
            uint4 Fragment(float4 position : SV_Position) : SV_Target {
                return AstcColourBlock(position);
            }
            ENDHLSL
        }

        Pass {
            Name "ASTC Two Channels"
            HLSLPROGRAM
            #pragma fragment Fragment
            uint4 Fragment(float4 position : SV_Position) : SV_Target {
                return AstcTwoBlock(position);
            }
            ENDHLSL
        }

        // A normal map, in whichever channels this platform's UnpackNormalScale reads it from (DtNormal).
        Pass {
            Name "ASTC Normal"
            HLSLPROGRAM
            #pragma fragment Fragment
            uint4 Fragment(float4 position : SV_Position) : SV_Target {
            #if defined(UNITY_ASTC_NORMALMAP_ENCODING)
                return AstcTwoBlock(position);
            #else
                return AstcColourBlock(position);
            #endif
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

        // Whether this build's UnpackNormalScale (URP) reads a normal's x and y where BC5 keeps them, in red and green:
        // 1 if so. With the other encodings it reads alpha or blue, which BC5 does not have.
        Pass {
            Name "Normal Fits Two Channels"
            HLSLPROGRAM
            #pragma fragment Fragment
            float4 Fragment(float4 position : SV_Position) : SV_Target {
            #if defined(UNITY_ASTC_NORMALMAP_ENCODING) || defined(UNITY_NO_DXT5nm)
                return 0.0;
            #else
                return 1.0;
            #endif
            }
            ENDHLSL
        }

        // Blocks as bytes, four pixels of an ordinary target to a block: how they are read back, which the GPU does not
        // do with the integer target they are written to.
        Pass {
            Name "Bytes"
            HLSLPROGRAM
            #pragma fragment Fragment

            Texture2D<uint4> _Blocks;

            float4 Fragment(float4 position : SV_Position) : SV_Target {
                uint2 at = (uint2)position.xy;
                uint word = _Blocks.Load(int3(at.x / 4, at.y, 0))[at.x % 4];
                return float4((word >> uint4(0, 8, 16, 24)) & 255) / 255.0;
            }
            ENDHLSL
        }
    }
}
