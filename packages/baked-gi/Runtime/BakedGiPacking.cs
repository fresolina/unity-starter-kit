using System;
using UnityEngine;

namespace Acurati.BakedGi {
    /// <summary>
    /// The light texture's pixels as the GPU stores them, R11G11B10 float: 11 bits for red and green (5 of exponent, 6 of
    /// mantissa), 10 for blue (5 and 5), 4 bytes a pixel, no sign. Baked layers are kept in it, so a layer is uploaded as it
    /// is read, and its non-negative light loses nothing a half float would keep that the eye could see.
    /// </summary>
    static class BakedGiPacking {
        /// <summary>The largest value a channel holds, as the format's own: 65,024 for red and green, 64,512 for blue.</summary>
        const float MaxRg = 65024f, MaxB = 64512f;

        public static uint Pack(Vector3 rgb) =>
            Channel(rgb.x, 6, MaxRg) | (Channel(rgb.y, 6, MaxRg) << 11) | (Channel(rgb.z, 5, MaxB) << 22);

        public static Vector3 Unpack(uint word) => new Vector3(
            Channel(word & 0x7FFu, 6), Channel((word >> 11) & 0x7FFu, 6), Channel((word >> 22) & 0x3FFu, 5));

        // A float as an unsigned float of 5 exponent bits (bias 15) and `mantissa` bits, rounded to nearest. NaN and negative
        // values are 0, large ones the format's largest.
        static uint Channel(float value, int mantissa, float max) {
            if (!(value > 0f)) {
                return 0u;
            }
            value = Mathf.Min(value, max);
            int bits = BitConverter.SingleToInt32Bits(value);
            int exponent = ((bits >> 23) & 0xFF) - 127 + 15;
            if (exponent <= 0) {
                // Denormal in this format: a multiple of 2^-14 / 2^mantissa.
                float step = Mathf.Pow(2f, -14 - mantissa);
                return (uint)Mathf.RoundToInt(value / step); // the largest rounds up to the smallest normal value, which is right
            }
            uint fraction = (uint)(bits & 0x7FFFFF);
            uint rounded = (fraction + (1u << (22 - mantissa))) >> (23 - mantissa);
            uint packed = ((uint)exponent << mantissa) + rounded; // a carry out of the mantissa bumps the exponent
            return Math.Min(packed, (uint)((30 << mantissa) | ((1 << mantissa) - 1)));
        }

        // The value's bits are built, not raised to a power: the bake unpacks every pixel it keeps and compares.
        static float Channel(uint packed, int mantissa) {
            uint exponent = packed >> mantissa, fraction = packed & ((1u << mantissa) - 1u);
            return exponent == 0u
                ? fraction * (1f / (1 << (14 + mantissa)))
                : BitConverter.Int32BitsToSingle((int)(((exponent + 112u) << 23) | (fraction << (23 - mantissa))));
        }
    }
}
