using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.DynamicSky {
    /// <summary>
    /// The visible sky's cache: the air and the two cloud layers over the upper hemisphere, in two maps (the cumulus
    /// layer, and the air with the cirrus), so that the skybox reads each with its own layer's movement taken out
    /// (SkyCacheSample.hlsl). A tile of both is drawn a frame. The stars, the discs and the ground stay live in the skybox.
    /// </summary>
    sealed class SkyCache : SlicedSky {
        static readonly int s_target = Shader.PropertyToID("_DSky_CacheTarget");
        static readonly int s_cumulus = Shader.PropertyToID("_DSky_CacheCumulus");
        static readonly int s_back = Shader.PropertyToID("_DSky_CacheBack");
        static readonly int s_shift = Shader.PropertyToID("_DSky_CacheShift");
        static readonly int s_scale = Shader.PropertyToID("_DSky_CacheScale");

        readonly RenderTexture[] _cumulus = new RenderTexture[2];
        readonly RenderTexture[] _air = new RenderTexture[2];
        readonly RenderTargetIdentifier[] _targets = new RenderTargetIdentifier[2];
        int _resolution;
        int _tiles = 1;

        public SkyCache(Material material) : base(material, "Dynamic Sky Cache") { }

        public override int Steps => _tiles * _tiles;

        public RenderTexture Cumulus => _cumulus[FrontIndex];
        public RenderTexture Back => _air[FrontIndex];

        /// <summary>Makes the maps match the settings: a change of either draws them again.</summary>
        public void Configure(int resolution, int tiles) {
            bool lost = _cumulus[0] == null || !_cumulus[0].IsCreated() || !_cumulus[1].IsCreated();
            if (!lost && resolution == _resolution && tiles == _tiles) {
                return;
            }
            if (lost || resolution != _resolution) {
                ReleaseTextures();
                for (int i = 0; i < 2; i++) {
                    _cumulus[i] = Create("Dynamic Sky Cache Cumulus", resolution);
                    _air[i] = Create("Dynamic Sky Cache Back", resolution);
                }
            }
            _resolution = resolution;
            _tiles = tiles;
            Forget();
        }

        static RenderTexture Create(string name, int resolution) {
            var texture = new RenderTexture(resolution, resolution, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) {
                name = name, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, useMipMap = false,
                hideFlags = HideFlags.HideAndDontSave,
            };
            texture.Create();
            return texture;
        }

        protected override void Record(CommandBuffer commands, int index, int step, in SkySnapshot snapshot) {
            int x = step % _tiles, y = step / _tiles;
            int left = x * _resolution / _tiles, right = (x + 1) * _resolution / _tiles;
            int bottom = y * _resolution / _tiles, top = (y + 1) * _resolution / _tiles;
            var tile = new Rect(left, bottom, right - left, top - bottom);
            _targets[0] = _cumulus[index];
            _targets[1] = _air[index];
            // The maps have no depth: the first stands in for the depth target the call wants. With none, Unity drew only part.
            commands.SetRenderTarget(_targets, _targets[0]);
            commands.SetViewport(tile);
            // So that a tiled GPU leaves the rest of the maps alone.
            commands.EnableScissorRect(tile);
            commands.SetGlobalVector(s_target, new Vector4(_resolution, _resolution, snapshot.StorageScale, 0f));
            commands.DrawProcedural(Matrix4x4.identity, Material, 0, MeshTopology.Triangles, 3);
            commands.DisableScissorRect();
        }

        /// <summary>Gives the skybox the front maps and how far the sky has moved since they were drawn.</summary>
        public void Publish(in SkySnapshot now) {
            Shader.SetGlobalTexture(s_cumulus, Cumulus);
            Shader.SetGlobalTexture(s_back, Back);
            Shader.SetGlobalVector(s_shift, Front.ShiftTo(now));
            Shader.SetGlobalVector(s_scale, new Vector4(1f / Front.StorageScale, 0f, 0f, 0f));
        }

        void ReleaseTextures() {
            for (int i = 0; i < 2; i++) {
                Release(_cumulus[i]);
                Release(_air[i]);
                _cumulus[i] = null;
                _air[i] = null;
            }
        }

        public override void Dispose() {
            ReleaseTextures();
            base.Dispose();
        }
    }
}
