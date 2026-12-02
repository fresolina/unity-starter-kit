using UnityEngine;

namespace Acurati.DynamicSky {
    /// <summary>
    /// Deterministic random numbers for the sky: every random choice it makes is a pure function of a seed (and of
    /// where it is asked, a cell, a time slot), never of <see cref="Random"/>'s global state, so a test that sets the seed
    /// and the clock gets the same sky every time, on any frame rate. The hash is PCG's output permutation, the same as
    /// <c>DSkyHash</c> in SkyCommon.hlsl: change them together.
    /// </summary>
    public static class SkyRandom {
        /// <summary>A well-mixed 32-bit hash of <paramref name="x"/>.</summary>
        public static uint Hash(uint x) {
            unchecked {
                x = x * 747796405u + 2891336453u;
                x = ((x >> (int)((x >> 28) + 4u)) ^ x) * 277803737u;
                return (x >> 22) ^ x;
            }
        }

        public static uint Hash(uint seed, uint a) => Hash(seed ^ Hash(a + 0x9E3779B9u));

        public static uint Hash(uint seed, uint a, uint b) => Hash(Hash(seed, a), b);

        /// <summary>The hash as a float in [0, 1): its top 24 bits, so every value is exact.</summary>
        public static float ToUnit(uint hash) => (hash >> 8) * (1f / 16777216f);

        public static float Value(uint seed, uint a) => ToUnit(Hash(seed, a));

        public static float Value(uint seed, uint a, uint b) => ToUnit(Hash(seed, a, b));
    }

    /// <summary>A small seeded generator (a sequence of <see cref="SkyRandom.Hash(uint, uint)"/> values).</summary>
    public struct SkyRng {
        readonly uint _seed;
        uint _counter;

        public SkyRng(int seed) {
            _seed = unchecked((uint)seed);
            _counter = 0;
        }

        public uint NextUInt() => SkyRandom.Hash(_seed, _counter++);

        /// <summary>A float in [0, 1).</summary>
        public float Next() => SkyRandom.ToUnit(NextUInt());

        public float Range(float min, float max) => min + (max - min) * Next();

        /// <summary>A direction uniformly distributed over the sphere.</summary>
        public Vector3 OnSphere() {
            float z = 1f - 2f * Next();
            float phi = 2f * Mathf.PI * Next();
            float r = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
            return new Vector3(r * Mathf.Cos(phi), r * Mathf.Sin(phi), z);
        }
    }
}
