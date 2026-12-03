using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.DynamicSky {
    /// <summary>
    /// The sky as the scene's environment reflection: a small cubemap of the sky, without discs and stars, blurred into
    /// the mips a surface's roughness reads (URP's convention), for <see cref="RenderSettings.customReflectionTexture"/>.
    /// A step a frame: each of the six faces; the source's mips, with the sharpest mip copied across; then each blurred mip
    /// of the filtered cubemap, a face a frame while its faces are large.
    /// </summary>
    sealed class SkyReflection : SlicedSky {
        static readonly int s_target = Shader.PropertyToID("_DSky_CacheTarget");
        static readonly int s_face = Shader.PropertyToID("_DSky_Face");
        static readonly int s_source = Shader.PropertyToID("_DSky_Source");
        static readonly int s_roughness = Shader.PropertyToID("_DSky_Roughness");
        static readonly int s_sourceSize = Shader.PropertyToID("_DSky_SourceSize");

        // URP reads the roughness as mips 0 to 6; a cubemap's smaller ones are left out of the filtered cube.
        const int ReadMips = 7;
        // A mip with faces at least this large is filtered a face a step.
        const int LargeFace = 64;

        RenderTexture _sourceCube;
        readonly RenderTexture[] _filtered = new RenderTexture[2];
        // The filtering after the source: a mip, and one face of it or, with -1, all six.
        readonly List<(int mip, int face)> _filtering = new List<(int, int)>();
        int _resolution;

        public SkyReflection(Material material) : base(material, "Dynamic Sky Reflection") { }

        public override int Steps => 7 + _filtering.Count;

        /// <summary>The finished cubemap.</summary>
        public RenderTexture Current => _filtered[FrontIndex];

        public bool Owns(Texture texture) => texture != null && (texture == _filtered[0] || texture == _filtered[1]);

        public void Configure(int resolution) {
            if (_sourceCube != null && _sourceCube.IsCreated() && _filtered[0].IsCreated() && _filtered[1].IsCreated() && resolution == _resolution) {
                return;
            }
            ReleaseTextures();
            int all = Mathf.RoundToInt(Mathf.Log(resolution, 2f)) + 1;
            int read = Mathf.Min(all, ReadMips);
            _sourceCube = Create("Dynamic Sky Reflection Source", resolution, all);
            _filtered[0] = Create("Dynamic Sky Reflection", resolution, read);
            _filtered[1] = Create("Dynamic Sky Reflection", resolution, read);
            _resolution = resolution;
            _filtering.Clear();
            for (int mip = 1; mip < read; mip++) {
                if (resolution >> mip >= LargeFace) {
                    for (int face = 0; face < 6; face++) {
                        _filtering.Add((mip, face));
                    }
                } else {
                    _filtering.Add((mip, -1));
                }
            }
            Forget();
        }

        static RenderTexture Create(string name, int resolution, int mips) {
            var descriptor = new RenderTextureDescriptor(resolution, resolution, RenderTextureFormat.ARGBHalf, 0, mips) {
                dimension = TextureDimension.Cube, useMipMap = true, autoGenerateMips = false, sRGB = false,
            };
            var texture = new RenderTexture(descriptor) { name = name, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave };
            texture.Create();
            return texture;
        }

        protected override void Record(CommandBuffer commands, int index, int step, in SkySnapshot snapshot) {
            if (step < 6) {
                DrawFace(commands, _sourceCube, 0, step, 1);
            } else if (step == 6) {
                commands.GenerateMips(_sourceCube);
                // The sharpest mip is the source as it is.
                for (int face = 0; face < 6; face++) {
                    commands.CopyTexture(_sourceCube, face, 0, _filtered[index], face, 0);
                }
            } else {
                (int mip, int one) = _filtering[step - 7];
                // URP reads mip = roughness * (1.7 - 0.7 * roughness) * 6 for a perceptual roughness: the inverse.
                float roughness = (1.7f - Mathf.Sqrt(Mathf.Max(2.89f - 2.8f * mip / 6f, 0f))) / 1.4f;
                commands.SetGlobalTexture(s_source, _sourceCube);
                commands.SetGlobalFloat(s_roughness, Mathf.Clamp01(roughness));
                commands.SetGlobalFloat(s_sourceSize, _resolution);
                for (int face = Mathf.Max(one, 0); face <= (one < 0 ? 5 : one); face++) {
                    DrawFace(commands, _filtered[index], mip, face, 2);
                }
            }
        }

        void DrawFace(CommandBuffer commands, RenderTexture cube, int mip, int face, int pass) {
            int size = Mathf.Max(_resolution >> mip, 1);
            commands.SetRenderTarget(cube, mip, (CubemapFace)face);
            commands.SetGlobalFloat(s_face, face);
            commands.SetGlobalVector(s_target, new Vector4(size, size, 1f, 0f));
            commands.DrawProcedural(Matrix4x4.identity, Material, pass, MeshTopology.Triangles, 3);
        }

        void ReleaseTextures() {
            Release(_sourceCube);
            Release(_filtered[0]);
            Release(_filtered[1]);
            _sourceCube = _filtered[0] = _filtered[1] = null;
        }

        public override void Dispose() {
            ReleaseTextures();
            base.Dispose();
        }
    }
}
