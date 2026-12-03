using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.DynamicSky {
    /// <summary>
    /// The sky's light as the scene's ambient light: the sky is drawn into a small octahedral map (N x N texels, each
    /// the radiance of a direction, in nits, without the sun and moon discs, which are lights), read back
    /// asynchronously, and projected into Unity's spherical harmonics. Unity's ambient probe is the
    /// radiance already convolved with the cosine, what a Lambert surface of albedo 1 shows (<c>Evaluate(n)</c> is the
    /// light on a surface facing n), so a uniform sky of radiance L has <c>Evaluate(n) = L</c> everywhere.
    /// Renderers that read the probe (URP's Lit, the traced and precomputed GI packages) pick it up from
    /// <see cref="RenderSettings.ambientProbe"/>.
    /// </summary>
    // Kept on entering play mode: the statics are constants of the process, worked out once, and scratch.
    [NoAutoStaticsCleanup]
    public static class SkyAmbient {
        static float s_calibration;
        static float[] s_basis;
        static readonly Color[] s_colors = new Color[1];
        static readonly Vector3[] s_normals = new Vector3[1];

        // Unity's directional-light projection is not normalised to a Lambert surface's response: a uniform field of
        // radiance 1 evaluates to 1.88, not 1. This measures that once, with the same sampling, so that a uniform sky of
        // radiance L has Evaluate(n) = L exactly, whatever the factor is.
        static float Calibration {
            get {
                if (s_calibration == 0f) {
                    int n = Resolution;
                    var probe = new SphericalHarmonicsL2();
                    float weight = 4f / (n * n);
                    for (int y = 0; y < n; y++) {
                        for (int x = 0; x < n; x++) {
                            Vector3 dir = OctDecode(new Vector2((x + 0.5f) / n, (y + 0.5f) / n));
                            probe.AddDirectionalLight(dir, Color.white, weight);
                        }
                    }
                    Color c = Evaluate(probe, Vector3.up);
                    s_calibration = c.r > 1e-3f ? 1f / c.r : 1f;
                }
                return s_calibration;
            }
        }

        /// <summary>The octahedral map's side, in texels.</summary>
        public const int Resolution = 32;

        /// <summary>The unit direction of a point of the octahedral map, uv in [0, 1]^2 (equal-area enough, no seams).</summary>
        public static Vector3 OctDecode(Vector2 uv) {
            float x = uv.x * 2f - 1f, y = uv.y * 2f - 1f;
            float z = 1f - Mathf.Abs(x) - Mathf.Abs(y);
            if (z < 0f) {
                float ox = (1f - Mathf.Abs(y)) * (x >= 0f ? 1f : -1f);
                float oy = (1f - Mathf.Abs(x)) * (y >= 0f ? 1f : -1f);
                x = ox;
                y = oy;
            }
            // The map's z is the world's up, so the sky (z > 0) fills the middle diamond.
            return new Vector3(x, z, y).normalized;
        }

        /// <summary>The octahedral map's uv of a direction: the inverse of <see cref="OctDecode"/>.</summary>
        public static Vector2 OctEncode(Vector3 d) {
            float x = d.x, y = d.z, z = d.y;
            float n = Mathf.Abs(x) + Mathf.Abs(y) + Mathf.Abs(z);
            x /= n;
            y /= n;
            z /= n;
            if (z < 0f) {
                float ox = (1f - Mathf.Abs(y)) * (x >= 0f ? 1f : -1f);
                float oy = (1f - Mathf.Abs(x)) * (y >= 0f ? 1f : -1f);
                x = ox;
                y = oy;
            }
            return new Vector2(x * 0.5f + 0.5f, y * 0.5f + 0.5f);
        }

        // What each texel adds to the nine coefficients per unit of its radiance, the same for each colour: Unity's
        // AddDirectionalLight, called once a texel here, where calling it for every probe cost five times the sum below.
        static float[] Basis {
            get {
                if (s_basis == null) {
                    int n = Resolution;
                    float weight = 4f * Mathf.PI / (n * n) / Mathf.PI;
                    var basis = new float[n * n * 9];
                    for (int y = 0; y < n; y++) {
                        for (int x = 0; x < n; x++) {
                            var texel = new SphericalHarmonicsL2();
                            texel.AddDirectionalLight(OctDecode(new Vector2((x + 0.5f) / n, (y + 0.5f) / n)), Color.white, weight * Calibration);
                            for (int k = 0; k < 9; k++) {
                                basis[(y * n + x) * 9 + k] = texel[0, k];
                            }
                        }
                    }
                    s_basis = basis;
                }
                return s_basis;
            }
        }

        /// <summary>
        /// Projects the map into a probe. <paramref name="rgba"/> is <c>Resolution</c>^2 texels of four floats, row by row.
        /// Each texel stands for a patch of the sphere of the solid angle 4 pi / N^2 (the octahedral map is close to equal-area).
        /// </summary>
        public static SphericalHarmonicsL2 Project(float[] rgba) {
            float[] basis = Basis;
            int texels = Resolution * Resolution;
            var probe = new SphericalHarmonicsL2();
            for (int k = 0; k < 9; k++) {
                float red = 0f, green = 0f, blue = 0f;
                for (int i = 0; i < texels; i++) {
                    float weight = basis[i * 9 + k];
                    red += rgba[i * 4] * weight;
                    green += rgba[i * 4 + 1] * weight;
                    blue += rgba[i * 4 + 2] * weight;
                }
                probe[0, k] = red;
                probe[1, k] = green;
                probe[2, k] = blue;
            }
            return probe;
        }

        /// <summary>A probe of one uniform radiance.</summary>
        public static SphericalHarmonicsL2 Uniform(Color radiance) {
            var probe = new SphericalHarmonicsL2();
            probe.AddAmbientLight(radiance);
            return probe;
        }

        /// <summary>The light a surface facing <paramref name="normal"/> shows.</summary>
        public static Color Evaluate(in SphericalHarmonicsL2 probe, Vector3 normal) {
            s_normals[0] = normal;
            ((SphericalHarmonicsL2)probe).Evaluate(s_normals, s_colors);
            return s_colors[0];
        }
    }
}
