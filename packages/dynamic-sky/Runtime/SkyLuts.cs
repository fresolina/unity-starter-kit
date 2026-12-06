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
        public static readonly RectInt AirMap = new RectInt(384, 64, 128, 128);
    }

    /// <summary>
    /// The atmosphere's look-up tables in their atlas, and the cache that decides when each is drawn again
    /// (Docs/dynamic-sky/design.md, Caching). The transmittance and multiple-scattering tables depend on the air alone, so they are
    /// drawn once and again only when its <see cref="SkyAtmosphere.Signature"/> changes; a light's sky-view depends on the
    /// air and the light's elevation, so it is drawn again when the elevation has moved by a step (a tenth of a degree
    /// by default), not every frame, and not at all while the light is too far below the horizon to light the sky. The air
    /// map, which the sky is drawn from, holds the air towards every direction, in nits, and is drawn again when the sun or
    /// the moon has moved by the same step or their light or a sky view has changed.
    /// A small step of the haze, as a changing weather takes, is drawn over four frames: a table a frame instead of all
    /// of them in one. Each table is drawn into a scratch target and copied into the atlas, because a pass reads the atlas.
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
        // The largest step of the haze that is drawn over frames; a larger one, or other air, is drawn at once.
        const float SpreadHaze = 0.1f;

        // What is left to do of a step of the haze drawn over frames.
        enum Stage { Done, MultiScatter, SunView, MoonView }

        int _signature;
        int _air;
        float _haze, _hazeScale;
        Stage _next;
        bool _hasAtmosphere;
        float _sunElevation = float.NaN;
        float _moonElevation = float.NaN;
        AirMapState _airMap;
        bool _hasAirMap;

        /// <summary>How many times each table was drawn: what a test reads to see that the cache holds.</summary>
        public int AtmosphereBuilds { get; private set; }
        public int SunViewBuilds { get; private set; }
        public int MoonViewBuilds { get; private set; }
        public int AirMapBuilds { get; private set; }

        /// <summary>What the air map is drawn from, besides the sky views in the atlas.</summary>
        public struct AirMapState {
            public Vector3 Sun, Moon, NightSky;
            public bool SunLit, MoonLit;
            public float SunLux, MoonLux;
            // How often the tables had been drawn: any of them drawn again changes it.
            internal int Tables;
        }

        public RenderTexture Atlas => _atlas;

        /// <summary>Whether a step of the haze is part drawn, and wants the frames to come.</summary>
        public bool Pending => _next != Stage.Done;

        /// <summary>Whether this sky's lookup tables are bound for rendering.</summary>
        public bool IsBound => _atlas != null && Shader.GetGlobalTexture(s_atlas) == _atlas;

        public void Ensure() {
            if (_atlas != null && _atlas.IsCreated() && _scratch != null && _scratch.IsCreated() && _material != null) {
                return;
            }
            DisposeTextures();
            _atlas = Create("Dynamic Sky Atlas", SkyAtlasLayout.Width, SkyAtlasLayout.Height);
            _scratch = Create("Dynamic Sky Scratch", 256, 128);
            if (_material == null) {
                Shader shader = Shader.Find("Hidden/Acurati/DynamicSkyLut");
                if (shader == null) {
                    shader = Resources.Load<Shader>("DynamicSky/DynamicSkyLut");
                }
                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            Invalidate();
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

        /// <summary>
        /// Draws the transmittance and multiple-scattering tables if the air changed, and has the sky views drawn again;
        /// returns whether anything is new. Unless <paramref name="atOnce"/>, a small step of the haze does this over four
        /// calls: the transmittance, the multiple scattering, the sun's view, the moon's.
        /// </summary>
        public bool UpdateAtmosphere(SkyAtmosphere atmosphere, float hazeMultiplier, bool atOnce) {
            Ensure();
            if (!IsBound) {
                Shader.SetGlobalTexture(s_atlas, _atlas);
            }
            if (Pending && !atOnce) {
                Continue(atmosphere);
                return true;
            }
            int signature = atmosphere.Signature(hazeMultiplier);
            if (_hasAtmosphere && signature == _signature && !Pending) {
                return false;
            }
            // The haze is rounded as the signature does, so that the tables are the same whichever way it was reached.
            float haze = Mathf.Round(atmosphere.Haze * hazeMultiplier * 50f) / 50f;
            int air = atmosphere.Signature(0f);
            bool spread = !atOnce && _hasAtmosphere && air == _air && Mathf.Abs(haze - _haze) <= SpreadHaze;
            _hazeScale = haze / Mathf.Max(atmosphere.Haze, 1e-6f);
            atmosphere.Apply(_hazeScale);
            _commands.Clear();
            Draw(0, SkyAtlasLayout.Transmittance, "Dynamic Sky Transmittance");
            if (!spread) {
                Draw(1, SkyAtlasLayout.MultiScatter, "Dynamic Sky Multi Scatter");
            }
            Graphics.ExecuteCommandBuffer(_commands);
            _signature = signature;
            _air = air;
            _haze = haze;
            _hasAtmosphere = true;
            if (spread) {
                _next = Stage.MultiScatter;
            } else {
                _next = Stage.Done;
                _sunElevation = float.NaN;
                _moonElevation = float.NaN;
                AtmosphereBuilds++;
            }
            return true;
        }

        // The next frame's share of a step of the haze. A sky view is drawn again by being forgotten here: the update of
        // the views follows.
        void Continue(SkyAtmosphere atmosphere) {
            switch (_next) {
                case Stage.MultiScatter:
                    atmosphere.Apply(_hazeScale);
                    _commands.Clear();
                    Draw(1, SkyAtlasLayout.MultiScatter, "Dynamic Sky Multi Scatter");
                    Graphics.ExecuteCommandBuffer(_commands);
                    AtmosphereBuilds++;
                    _next = Stage.SunView;
                    break;
                case Stage.SunView:
                    _sunElevation = float.NaN;
                    _next = Stage.MoonView;
                    break;
                default:
                    _moonElevation = float.NaN;
                    _next = Stage.Done;
                    break;
            }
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
            Draw(2, moon ? SkyAtlasLayout.SkyViewMoon : SkyAtlasLayout.SkyViewSun,
                moon ? "Dynamic Sky Moon View" : "Dynamic Sky Sun View");
            Graphics.ExecuteCommandBuffer(_commands);
            last = elevationRadians;
            if (moon) {
                MoonViewBuilds++;
            } else {
                SunViewBuilds++;
            }
            return true;
        }

        /// <summary>
        /// Draws the air map if what it holds has changed: a sky view drawn again, a light moved a step or more, lit or no
        /// longer lit, or its light changed. The sky's shader values must be set first. Returns whether it drew.
        /// </summary>
        public bool UpdateAirMap(AirMapState now, float stepRadians) {
            Ensure();
            now.Tables = AtmosphereBuilds + SunViewBuilds + MoonViewBuilds;
            AirMapState drawn = _airMap;
            bool same = _hasAirMap && now.Tables == drawn.Tables && now.SunLit == drawn.SunLit && now.MoonLit == drawn.MoonLit
                && now.NightSky == drawn.NightSky && Mathf.Abs(now.SunLux - drawn.SunLux) <= 0.001f * drawn.SunLux
                // The moon's light follows its phase, which passing time changes all the time, by very little.
                && Mathf.Abs(now.MoonLux - drawn.MoonLux) <= 0.01f * drawn.MoonLux
                // The chord, which for a small angle is the angle.
                && (!now.SunLit || (now.Sun - drawn.Sun).sqrMagnitude < stepRadians * stepRadians)
                && (!now.MoonLit || (now.Moon - drawn.Moon).sqrMagnitude < stepRadians * stepRadians);
            if (same) {
                return false;
            }
            _commands.Clear();
            Draw(3, SkyAtlasLayout.AirMap, "Dynamic Sky Air Map");
            Graphics.ExecuteCommandBuffer(_commands);
            _airMap = now;
            _hasAirMap = true;
            AirMapBuilds++;
            return true;
        }

        void Draw(int pass, RectInt rect, string sample) {
            _commands.BeginSample(sample);
            _commands.SetGlobalVector(s_passSize, new Vector4(rect.width, rect.height, 0f, 0f));
            _commands.SetRenderTarget(_scratch);
            _commands.SetViewport(new Rect(0f, 0f, rect.width, rect.height));
            _commands.DrawProcedural(Matrix4x4.identity, _material, pass, MeshTopology.Triangles, 3);
            _commands.CopyTexture(_scratch, 0, 0, 0, 0, rect.width, rect.height, _atlas, 0, 0, rect.x, rect.y);
            _commands.EndSample(sample);
        }

        /// <summary>Forgets what was drawn, so the next update draws everything again.</summary>
        public void Invalidate() {
            _next = Stage.Done;
            _hasAtmosphere = false;
            _hasAirMap = false;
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
