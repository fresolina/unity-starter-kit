using System;
using System.Threading.Tasks;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.DynamicSky {
    /// <summary>
    /// The cloud noise: one tileable RGBA texture that every cloud layer, the clouds' shadows and the moon's seas read,
    /// four noises packed into its channels so a cloud costs a fetch, not four. Generated on the CPU from a seed with
    /// integer hashes, so the same seed always gives the same bytes, once per seed (it is cached): a tenth of a second
    /// at 256 x 256, in parallel rows, one after the other on the web.
    ///
    /// R is a smooth map of where the clouds are, Perlin noise at the largest scale (read at a scale of its own, several
    /// tiles to one); G the shape of the clouds, Perlin noise filled out with Worley noise (Schneider's Perlin-Worley); B
    /// the billows eroding their edges, Worley noise at 8, 16 and 32 cells; A streaks stretched along u for cirrus. Each
    /// channel is stretched to a mean of 0.5 (R to a standard deviation of 0.22, the others 0.16), so that a cloud
    /// coverage means the same share of sky for any seed.
    /// </summary>
    // Kept on entering play mode: a seed's noise is the same in every session, and its texture is made again if it is gone.
    [NoAutoStaticsCleanup]
    public sealed class SkyNoise {
        public const int DefaultSize = 256;

        public readonly int Seed;
        public readonly int Size;
        public readonly Color32[] Pixels;
        Texture2D _texture;

        /// <summary>How many noises were generated in this session: the cache's tell, for tests.</summary>
        public static int Generations { get; private set; }
        static SkyNoise s_cache;

        SkyNoise(int seed, int size) {
            Seed = seed;
            Size = size;
            Pixels = new Color32[size * size];
        }

        /// <summary>The noise of a seed, generated on first use and kept: the last one asked for.</summary>
        public static SkyNoise Get(int seed, int size = DefaultSize) {
            if (s_cache != null && s_cache.Seed == seed && s_cache.Size == size) {
                return s_cache;
            }
            s_cache?.Release();
            s_cache = Generate(seed, size);
            return s_cache;
        }

        /// <summary>The texture of the noise: repeating, trilinear, built on first use.</summary>
        public Texture2D Texture {
            get {
                if (_texture == null) {
                    _texture = new Texture2D(Size, Size, TextureFormat.RGBA32, true, true) {
                        name = "Dynamic Sky Noise", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear,
                        anisoLevel = 4, hideFlags = HideFlags.HideAndDontSave,
                    };
                    _texture.SetPixelData(Pixels, 0);
                    _texture.Apply(true, false);
                }
                return _texture;
            }
        }

        void Release() {
            if (_texture != null) {
                if (Application.isPlaying) {
                    UnityEngine.Object.Destroy(_texture);
                } else {
                    UnityEngine.Object.DestroyImmediate(_texture);
                }
                _texture = null;
            }
        }

        /// <summary>A hash of the pixels, to compare two noises.</summary>
        public int ContentHash() {
            unchecked {
                int h = 17;
                for (int i = 0; i < Pixels.Length; i++) {
                    Color32 c = Pixels[i];
                    h = h * 31 + (c.r | c.g << 8 | c.b << 16 | c.a << 24);
                }
                return h;
            }
        }

        /// <summary>The noise at a position in texture coordinates (repeating), sampled bilinearly, as the GPU does at mip 0.</summary>
        public Vector4 Sample(float u, float v) {
            float x = u * Size - 0.5f, y = v * Size - 0.5f;
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
            float fx = x - x0, fy = y - y0;
            Vector4 a = Texel(x0, y0), b = Texel(x0 + 1, y0), c = Texel(x0, y0 + 1), d = Texel(x0 + 1, y0 + 1);
            return Vector4.Lerp(Vector4.Lerp(a, b, fx), Vector4.Lerp(c, d, fx), fy);
        }

        Vector4 Texel(int x, int y) {
            Color32 c = Pixels[(((y % Size) + Size) % Size) * Size + (((x % Size) + Size) % Size)];
            return new Vector4(c.r, c.g, c.b, c.a) * (1f / 255f);
        }

        static SkyNoise Generate(int seed, int size) {
            Generations++;
            var noise = new SkyNoise(seed, size);
            uint s = unchecked((uint)seed);
            var r = new float[size * size];
            var g = new float[size * size];
            var b = new float[size * size];
            var a = new float[size * size];
            // What each noise's cells hold, hashed once instead of in every texel that looks at them.
            Lattice shapeNoise = Lattice.Gradients(4, 4, 4, s ^ 0x1111u);
            Lattice zoneNoise = Lattice.Gradients(3, 3, 3, s ^ 0x9999u);
            Lattice streakNoise = Lattice.Gradients(3, 2, 16, s ^ 0x8888u);
            Vector2[] w6 = Points(6, s ^ 0x2222u), w12 = Points(12, s ^ 0x3333u);
            Vector2[] w8 = Points(8, s ^ 0x4444u), w16 = Points(16, s ^ 0x5555u), w32 = Points(32, s ^ 0x6666u);
            void Row(int y) {
                for (int x = 0; x < size; x++) {
                    float u = (x + 0.5f) / size, v = (y + 0.5f) / size;
                    int i = y * size + x;
                    float perlin = 0.5f + 0.5f * shapeNoise.Fbm(u, v);
                    float worley = 1f - (0.625f * Worley(u, v, 6, w6) + 0.375f * Worley(u, v, 12, w12));
                    // R: where the clouds are, a smooth map at the largest scale; G: their shape; B: billows eroding their edges.
                    r[i] = 0.5f + 0.5f * zoneNoise.Fbm(u, v);
                    g[i] = perlin * 0.55f + worley * 0.45f;
                    b[i] = 1f - (0.6f * Worley(u, v, 8, w8) + 0.3f * Worley(u, v, 16, w16) + 0.1f * Worley(u, v, 32, w32));
                    a[i] = 0.5f + 0.5f * streakNoise.Fbm(u, v);
                }
            }
            // A web player has no threads to give the rows to, and waiting for them there never ends.
            if (Application.platform == RuntimePlatform.WebGLPlayer) {
                for (int y = 0; y < size; y++) {
                    Row(y);
                }
            } else {
                Parallel.For(0, size, Row);
            }
            Stretch(r, 0.22f);
            Stretch(g, 0.16f);
            Stretch(b, 0.16f);
            Stretch(a, 0.16f);
            for (int i = 0; i < r.Length; i++) {
                noise.Pixels[i] = new Color32(ToByte(r[i]), ToByte(g[i]), ToByte(b[i]), ToByte(a[i]));
            }
            return noise;
        }

        static byte ToByte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        // Maps a channel to a mean of 0.5 and the given standard deviation, so the thresholds that give a cloud coverage
        // mean the same for any seed.
        static void Stretch(float[] values, float wantedStd) {
            double mean = 0;
            for (int i = 0; i < values.Length; i++) mean += values[i];
            mean /= values.Length;
            double var = 0;
            for (int i = 0; i < values.Length; i++) var += (values[i] - mean) * (values[i] - mean);
            float std = (float)Math.Sqrt(var / values.Length);
            float scale = wantedStd / Mathf.Max(std, 1e-6f);
            for (int i = 0; i < values.Length; i++) values[i] = (values[i] - (float)mean) * scale + 0.5f;
        }

        // The gradients of fractal Perlin noise: octaves from px x py cells over the unit square, each twice as fine.
        sealed class Lattice {
            readonly Vector2[][] _gradients;
            readonly int _px, _py;

            Lattice(int octaves, int px, int py) {
                _gradients = new Vector2[octaves][];
                _px = px;
                _py = py;
            }

            public static Lattice Gradients(int octaves, int px, int py, uint seed) {
                var lattice = new Lattice(octaves, px, py);
                for (int o = 0; o < octaves; o++) {
                    int w = px << o, h = py << o;
                    var gradients = new Vector2[w * h];
                    for (int y = 0; y < h; y++) {
                        for (int x = 0; x < w; x++) {
                            float angle = SkyRandom.ToUnit(SkyRandom.Hash(seed + (uint)o * 977u, (uint)x, (uint)y)) * 2f * Mathf.PI;
                            gradients[y * w + x] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                        }
                    }
                    lattice._gradients[o] = gradients;
                }
                return lattice;
            }

            // The noise in about [-1, 1].
            public float Fbm(float u, float v) {
                float sum = 0f, amp = 0.5f, norm = 0f;
                for (int o = 0; o < _gradients.Length; o++) {
                    sum += amp * Perlin(u, v, _px << o, _py << o, _gradients[o]);
                    norm += amp;
                    amp *= 0.5f;
                }
                return sum / norm;
            }
        }

        // Tileable gradient noise in [-1, 1], with px x py cells over the unit square.
        static float Perlin(float u, float v, int px, int py, Vector2[] gradients) {
            float x = u * px, y = v * py;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float fx = x - ix, fy = y - iy;
            float n00 = GradDot(ix, iy, fx, fy, px, py, gradients);
            float n10 = GradDot(ix + 1, iy, fx - 1f, fy, px, py, gradients);
            float n01 = GradDot(ix, iy + 1, fx, fy - 1f, px, py, gradients);
            float n11 = GradDot(ix + 1, iy + 1, fx - 1f, fy - 1f, px, py, gradients);
            float sx = Fade(fx), sy = Fade(fy);
            return Mathf.Lerp(Mathf.Lerp(n00, n10, sx), Mathf.Lerp(n01, n11, sx), sy) * 1.41421356f;
        }

        static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

        static float GradDot(int ix, int iy, float dx, float dy, int px, int py, Vector2[] gradients) {
            Vector2 g = gradients[Wrap(iy, py) * px + Wrap(ix, px)];
            return g.x * dx + g.y * dy;
        }

        static int Wrap(int i, int n) => ((i % n) + n) % n;

        // Where the one hashed point of each of n x n cells sits in its cell.
        static Vector2[] Points(int n, uint seed) {
            var points = new Vector2[n * n];
            for (int y = 0; y < n; y++) {
                for (int x = 0; x < n; x++) {
                    points[y * n + x] = new Vector2(SkyRandom.Value(seed, (uint)x, (uint)y * 2u), SkyRandom.Value(seed, (uint)x, (uint)y * 2u + 1u));
                }
            }
            return points;
        }

        // Tileable Worley noise: the distance to the nearest of one point per cell, with n x n cells, in [0, 1].
        static float Worley(float u, float v, int n, Vector2[] points) {
            float x = u * n, y = v * n;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float best = 4f;
            for (int dy = -1; dy <= 1; dy++) {
                for (int dx = -1; dx <= 1; dx++) {
                    int cx = ix + dx, cy = iy + dy;
                    Vector2 point = points[Wrap(cy, n) * n + Wrap(cx, n)];
                    float px = cx + point.x;
                    float py = cy + point.y;
                    float d2 = (px - x) * (px - x) + (py - y) * (py - y);
                    if (d2 < best) best = d2;
                }
            }
            return Mathf.Clamp01(Mathf.Sqrt(best));
        }
    }
}
