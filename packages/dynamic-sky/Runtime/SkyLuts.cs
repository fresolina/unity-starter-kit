using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.DynamicSky {
    /// <summary>
    /// Where each look-up table sits in the atlas, in texels: mirrored by SkyCommon.hlsl, change them together. One
    /// texture holds all of them, so the sky binds one texture and one sampler for the whole atmosphere, and the
    /// tables' cost is whichever of them changed.
    /// </summary>
    public static class SkyAtlasLayout {
        public const int Width = 512;
        public const int Height = 256;
        public static readonly RectInt Transmittance = new RectInt(0, 0, 256, 64);
        public static readonly RectInt MultiScatter = new RectInt(256, 0, 32, 32);
        public static readonly RectInt SkyViewSun = new RectInt(0, 64, 192, 96);
        public static readonly RectInt SkyViewMoon = new RectInt(192, 64, 192, 96);
    }

    /// <summary>
    /// The atmosphere's look-up tables in their atlas, and the cache that decides when each is drawn again
    /// (Docs/dynamic-sky/design.md, Caching). The transmittance and multiple-scattering tables depend on the air alone, so they are
    /// drawn once and again only when its <see cref="SkyAtmosphere.Signature"/> changes; a light's sky-view depends on the
    /// air and the light's elevation, so it is drawn again when the elevation has moved by a step (a tenth of a degree
    /// by default), not every frame, and not at all while the light is too far below the horizon to light the sky.
    /// Each table is drawn into a scratch target and copied into the atlas, because a pass reads the atlas.
    /// </summary>
    sealed class SkyLuts : IDisposable {
        static readonly int s_atlas = Shader.PropertyToID("_DSky_Atlas");
        static readonly int s_passSize = Shader.PropertyToID("_DSky_PassSize");
        static readonly int s_lightElevation = Shader.PropertyToID("_DSky_LightElevation");
        static readonly int s_skyViewSteps = Shader.PropertyToID("_DSky_SkyViewSteps");

        RenderTexture _atlas;
        RenderTexture _scratch;
        Material _material;
        readonly CommandBuffer _commands = new CommandBuffer { name = "Dynamic Sky LUTs" };
        int _signature;
        bool _hasAtmosphere;
        float _sunElevation = float.NaN;
        float _moonElevation = float.NaN;

        /// <summary>How many times each table was drawn: what a test reads to see that the cache holds.</summary>
        public int AtmosphereBuilds { get; private set; }
        public int SunViewBuilds { get; private set; }
        public int MoonViewBuilds { get; private set; }

        public RenderTexture Atlas => _atlas;

        public void Ensure() {
            if (_atlas != null && _atlas.IsCreated() && _scratch != null && _scratch.IsCreated() && _material != null) {
                return;
            }
            DisposeTextures();
            _atlas = Create("Dynamic Sky Atlas", SkyAtlasLayout.Width, SkyAtlasLayout.Height);
            _scratch = Create("Dynamic Sky Scratch", 256, 96);
            if (_material == null) {
                Shader shader = Shader.Find("Hidden/Acurati/DynamicSkyLut");
                if (shader == null) {
                    shader = Resources.Load<Shader>("DynamicSky/DynamicSkyLut");
                }
                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            _hasAtmosphere = false;
            _sunElevation = float.NaN;
            _moonElevation = float.NaN;
            Shader.SetGlobalTexture(s_atlas, _atlas);
        }

        static RenderTexture Create(string name, int width, int height) {
            var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) {
                name = name, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, useMipMap = false,
                hideFlags = HideFlags.HideAndDontSave,
            };
            rt.Create();
            return rt;
        }

        /// <summary>Draws the transmittance and multiple-scattering tables if the air changed; returns whether it did.</summary>
        public bool UpdateAtmosphere(SkyAtmosphere atmosphere, float hazeMultiplier) {
            Ensure();
            int signature = atmosphere.Signature(hazeMultiplier);
            if (_hasAtmosphere && signature == _signature) {
                return false;
            }
            // The haze is rounded as the signature does, so that the tables are the same whichever way it was reached.
            atmosphere.Apply(Mathf.Round(atmosphere.Haze * hazeMultiplier * 50f) / 50f / Mathf.Max(atmosphere.Haze, 1e-6f));
            _commands.Clear();
            Draw(0, SkyAtlasLayout.Transmittance);
            Draw(1, SkyAtlasLayout.MultiScatter);
            Graphics.ExecuteCommandBuffer(_commands);
            _signature = signature;
            _hasAtmosphere = true;
            _sunElevation = float.NaN;
            _moonElevation = float.NaN;
            AtmosphereBuilds++;
            return true;
        }

        /// <summary>
        /// Makes the sky-view of the sun (or the moon) match its elevation, drawing it only if the elevation is a
        /// step or more from the one it was drawn for. Returns whether it drew.
        /// </summary>
        public bool UpdateSkyView(bool moon, float elevationRadians, float stepRadians, int steps) {
            Ensure();
            ref float last = ref (moon ? ref _moonElevation : ref _sunElevation);
            if (!float.IsNaN(last) && Mathf.Abs(elevationRadians - last) < stepRadians) {
                return false;
            }
            Shader.SetGlobalFloat(s_lightElevation, elevationRadians);
            Shader.SetGlobalFloat(s_skyViewSteps, steps);
            _commands.Clear();
            Draw(2, moon ? SkyAtlasLayout.SkyViewMoon : SkyAtlasLayout.SkyViewSun);
            Graphics.ExecuteCommandBuffer(_commands);
            last = elevationRadians;
            if (moon) {
                MoonViewBuilds++;
            } else {
                SunViewBuilds++;
            }
            return true;
        }

        void Draw(int pass, RectInt rect) {
            _commands.SetGlobalVector(s_passSize, new Vector4(rect.width, rect.height, 0f, 0f));
            _commands.SetRenderTarget(_scratch);
            _commands.SetViewport(new Rect(0f, 0f, rect.width, rect.height));
            _commands.DrawProcedural(Matrix4x4.identity, _material, pass, MeshTopology.Triangles, 3);
            _commands.CopyTexture(_scratch, 0, 0, 0, 0, rect.width, rect.height, _atlas, 0, 0, rect.x, rect.y);
        }

        /// <summary>Forgets what was drawn, so the next update draws everything again.</summary>
        public void Invalidate() {
            _hasAtmosphere = false;
            _sunElevation = float.NaN;
            _moonElevation = float.NaN;
        }

        void DisposeTextures() {
            Destroy(_atlas);
            Destroy(_scratch);
            _atlas = null;
            _scratch = null;
        }

        static void Destroy(UnityEngine.Object o) {
            if (o == null) {
                return;
            }
            if (o is RenderTexture rt) {
                rt.Release();
            }
            if (Application.isPlaying) {
                UnityEngine.Object.Destroy(o);
            } else {
                UnityEngine.Object.DestroyImmediate(o);
            }
        }

        public void Dispose() {
            DisposeTextures();
            Destroy(_material);
            _material = null;
            _commands.Release();
        }
    }
}
