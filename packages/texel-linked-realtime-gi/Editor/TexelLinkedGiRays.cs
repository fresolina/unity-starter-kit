using System;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// How the bake makes its rays (Docs/texel-linked-realtime-gi/design.md, Rays): directions by correlated multi-jittered
    /// sampling (Kensler, Pixar technical memo 13-01), cosine-weighted around a normal, a pattern per texel, and origins moved
    /// off their surface as Wächter and Binder do. Mirrors Editor/Resources/TexelLinkedGi/TexelLinkedGiTrace.compute: keep
    /// them identical, or the GPU's rays are not the CPU's.
    /// </summary>
    static class TexelLinkedGiRays {
        /// <summary>An opening's rectangle as a ray crosses it, relative to the bake's origin.</summary>
        public struct Opening {
            public Vector3 Centre;
            public Vector3 Right;
            public Vector3 Up;
            public Vector3 Outward;
            public float HalfWidth;
            public float HalfHeight;

            public Opening(TexelLinkedGiOpening opening, Vector3 origin) {
                (_, Vector3 up, Vector3 right, Vector3 outward) = opening.Frame();
                Centre = opening.Centre - origin;
                Right = right;
                Up = up;
                Outward = outward;
                HalfWidth = opening.Size.x * 0.5f;
                HalfHeight = opening.Size.y * 0.5f;
            }
        }

        /// <summary>
        /// The openings a ray crosses before <paramref name="end"/>, nearest first, as a path: the first's index, and the
        /// second's above it, 0xFF for none (TexelLinkedGiTracer.NoOpening). The trace kernel's TraceAndWrite does the same.
        /// </summary>
        public static int Path(Vector3 origin, Vector3 direction, float end, Opening[] openings) {
            int first = 0xFF, second = 0xFF;
            float firstT = 1e30f, secondT = 1e30f;
            for (int o = 0; o < openings.Length; o++) {
                Opening opening = openings[o];
                float facing = Vector3.Dot(direction, opening.Outward);
                if (Mathf.Abs(facing) < 1e-6f) {
                    continue;
                }
                float t = Vector3.Dot(opening.Centre - origin, opening.Outward) / facing;
                if (t <= 0f || t >= end) {
                    continue;
                }
                Vector3 at = origin + direction * t - opening.Centre;
                if (Mathf.Abs(Vector3.Dot(at, opening.Right)) > opening.HalfWidth || Mathf.Abs(Vector3.Dot(at, opening.Up)) > opening.HalfHeight) {
                    continue;
                }
                if (t < firstT) {
                    second = first;
                    secondT = firstT;
                    first = o;
                    firstT = t;
                } else if (t < secondT) {
                    second = o;
                    secondT = t;
                }
            }
            return first | (second << 8);
        }

        /// <summary>
        /// Columns of the pattern for <paramref name="n"/> samples: the square root, rounded down, so that its strata are
        /// about square. A pattern of n samples has rows enough for all of them; the last strata of a count that is not a
        /// product of the two stay empty.
        /// </summary>
        public static int Columns(int n) => Mathf.Max(1, (int)Math.Sqrt(n));

        /// <summary>
        /// Sample <paramref name="s"/> of <paramref name="n"/> of pattern <paramref name="pattern"/>, in [0, 1) on each axis:
        /// one in each column and each row, jittered within its cell, and the samples' order shuffled.
        /// </summary>
        public static Vector2 Sample(int s, int n, uint pattern) {
            uint m = (uint)Columns(n);
            uint rows = ((uint)n + m - 1u) / m;
            uint index = Permute((uint)s, m * rows, pattern * 0x51633E2Du);
            uint column = index % m, row = index / m;
            uint sx = Permute(column, m, pattern * 0xA511E9B3u);
            uint sy = Permute(row, rows, pattern * 0x63D83595u);
            float jx = Jitter(index, pattern * 0xA399D265u);
            float jy = Jitter(index, pattern * 0x711AD6A5u);
            return new Vector2((column + (sy + jx) / rows) / m, (row + (sx + jy) / m) / rows);
        }

        /// <summary>A cosine-weighted direction around a normal: sample s of n of a pattern, mapped onto the hemisphere.</summary>
        public static Vector3 CosineDirection(int s, int n, uint pattern, Vector3 normal) {
            Vector2 u = Sample(s, n, pattern);
            float radius = Mathf.Sqrt(u.x);
            float angle = 2f * Mathf.PI * u.y;
            HemiOct.Basis(normal, out Vector3 tangent, out Vector3 bitangent);
            return (tangent * (radius * Mathf.Cos(angle)) + bitangent * (radius * Mathf.Sin(angle)) + normal * Mathf.Sqrt(Mathf.Max(0f, 1f - u.x))).normalized;
        }

        /// <summary>
        /// A ray's origin moved off its surface along the normal by a few units in the last place of its coordinates, not
        /// by a fixed distance: a fixed one either hits its own surface or, large enough not to, starts beyond a thin wall
        /// (Wächter and Binder, "A Fast and Robust Method for Avoiding Self-Intersection", Ray Tracing Gems, chapter 6).
        /// </summary>
        public static Vector3 Offset(Vector3 p, Vector3 n) {
            return new Vector3(OffsetAxis(p.x, n.x), OffsetAxis(p.y, n.y), OffsetAxis(p.z, n.z));
        }

        static float OffsetAxis(float p, float n) {
            const float origin = 1f / 32f;
            const float floatScale = 1f / 65536f;
            const float intScale = 256f;
            int ofi = (int)(intScale * n);
            float moved = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(p) + (p < 0f ? -ofi : ofi));
            return Mathf.Abs(p) < origin ? p + floatScale * n : moved;
        }

        /// <summary>
        /// A texel's pattern, from a hash of the plane it lies in: which way it faces and how far its plane lies from the volume's
        /// centre, to the millimetre. Every texel of a wall shoots the same directions, so neighbours make the same errors and
        /// their light differs smoothly; a pattern of its own per texel made blotches between neighbours. Not of its index,
        /// which a renderer added elsewhere would shift.
        /// </summary>
        public static uint Pattern(Vector3 position, Vector3 normal) {
            uint h = Hash((uint)Mathf.RoundToInt(Vector3.Dot(position, normal) * 1000f));
            return Hash(h ^ (uint)(Mathf.RoundToInt(normal.x * 8f) + 17 * Mathf.RoundToInt(normal.y * 8f) + 289 * Mathf.RoundToInt(normal.z * 8f)));
        }

        public static uint Hash(uint x) {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return x;
        }

        // Kensler's permutation of 0 .. l - 1 by pattern p: a hash within the next power of two, repeated until it lands
        // below l.
        static uint Permute(uint i, uint l, uint p) {
            if (l <= 1u) {
                return 0u;
            }
            uint w = l - 1u;
            w |= w >> 1;
            w |= w >> 2;
            w |= w >> 4;
            w |= w >> 8;
            w |= w >> 16;
            do {
                i ^= p;
                i *= 0xE170893Du;
                i ^= p >> 16;
                i ^= (i & w) >> 4;
                i ^= p >> 8;
                i *= 0x0929EB3Fu;
                i ^= p >> 23;
                i ^= (i & w) >> 1;
                i *= 1u | (p >> 27);
                i *= 0x6935FA69u;
                i ^= (i & w) >> 11;
                i *= 0x74DCB303u;
                i ^= (i & w) >> 2;
                i *= 0x9E501CC3u;
                i ^= (i & w) >> 2;
                i *= 0xC860A3DFu;
                i &= w;
                i ^= i >> 5;
            } while (i >= l);
            return (i + p) % l;
        }

        // Kensler's jitter: a hash of the sample and pattern, in [0, 1).
        static float Jitter(uint i, uint p) {
            i ^= p;
            i ^= i >> 17;
            i ^= i >> 10;
            i *= 0xB36534E5u;
            i ^= i >> 12;
            i ^= i >> 21;
            i *= 0x93FC4795u;
            i ^= 0xDF6E307Fu;
            i ^= i >> 17;
            i *= 1u | (p >> 18);
            return i * (1f / 4294967808f);
        }
    }
}
