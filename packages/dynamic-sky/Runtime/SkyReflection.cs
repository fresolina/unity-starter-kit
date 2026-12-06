using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.DynamicSky {
    /// <summary>
    /// The sky as the scene's environment reflection: a small cubemap of the sky, without discs and stars, blurred into
    /// the mips a surface's roughness reads (URP's convention), for <see cref="RenderSettings.customReflectionTexture"/>.
    /// A step a frame: each of the six faces; the source's mips, with the sharpest mip copied across; then each blurred mip
    /// of the filtered cubemap, a face a frame while its faces are large. The back cubemap uses one snapshot for
    /// all steps and replaces the front only when complete. A jump in the sky redraws the front immediately.
    /// </summary>
    sealed class SkyReflection : IDisposable {
        static readonly int s_target = Shader.PropertyToID("_DSky_ReflectionTarget");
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

        readonly CommandBuffer _commands;
        SkySnapshot _front, _back;
        bool _hasFront;
        int _step = -1;
        float _lastStart = float.NegativeInfinity;

        readonly Material _material;
        int _frontIndex;

        public SkyReflection(Material material) {
            _material = material;
            _commands = new CommandBuffer { name = "Dynamic Sky Reflection" };
        }

        /// <summary>How many cubemaps have finished drawing.</summary>
        public int Builds { get; private set; }

        int Steps => 7 + _filtering.Count;

        /// <summary>The finished cubemap.</summary>
        public RenderTexture Current => _filtered[_frontIndex];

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
            _hasFront = false;
            _step = -1;
        }

        /// <summary>Draws the whole front at once unless it already shows this sky, or only on a jump if not forced.</summary>
        public void Sync(in SkySnapshot now, bool exact) {
            if (!_hasFront || (exact ? !_front.Same(now) : _front.JumpedTo(now))) {
                Rebuild(now);
            }
        }

        void Rebuild(in SkySnapshot now) {
            Draw(_frontIndex, 0, Steps, now);
            _front = now;
            _hasFront = true;
            _step = -1;
            _lastStart = Time.realtimeSinceStartup;
            Builds++;
        }

        /// <summary>
        /// One frame's work: the next step of the back, or, if the sky has changed and the interval has passed (or the sun
        /// is moving fast), the first step of a new one.
        /// </summary>
        public void Step(in SkySnapshot now, float interval) {
            if (!_hasFront || _front.JumpedTo(now)) {
                Rebuild(now);
                return;
            }
            if (_step < 0) {
                bool due = Time.realtimeSinceStartup - _lastStart >= interval || _front.SunMovedTo(now) > 0.25f;
                if (!due || _front.Same(now)) {
                    return;
                }
                _back = now;
                _step = 0;
                _lastStart = Time.realtimeSinceStartup;
            }
            Draw(1 - _frontIndex, _step, 1, _back);
            if (++_step >= Steps) {
                _frontIndex = 1 - _frontIndex;
                _front = _back;
                _step = -1;
                Builds++;
            }
        }

        void Draw(int index, int first, int count, in SkySnapshot snapshot) {
            snapshot.ApplyTo(_material);
            _commands.Clear();
            _commands.BeginSample(_commands.name);
            for (int s = first; s < first + count; s++) {
                Record(index, s);
            }
            _commands.EndSample(_commands.name);
            Graphics.ExecuteCommandBuffer(_commands);
        }

        static RenderTexture Create(string name, int resolution, int mips) {
            var descriptor = new RenderTextureDescriptor(resolution, resolution, RenderTextureFormat.ARGBHalf, 0, mips) {
                dimension = TextureDimension.Cube, useMipMap = true, autoGenerateMips = false, sRGB = false,
            };
            var texture = new RenderTexture(descriptor) { name = name, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave };
            texture.Create();
            return texture;
        }

        void Record(int index, int step) {
            if (step < 6) {
                DrawFace(_sourceCube, 0, step, 0);
            } else if (step == 6) {
                _commands.GenerateMips(_sourceCube);
                // The sharpest mip is the source as it is.
                for (int face = 0; face < 6; face++) {
                    _commands.CopyTexture(_sourceCube, face, 0, _filtered[index], face, 0);
                }
            } else {
                (int mip, int one) = _filtering[step - 7];
                // URP reads mip = roughness * (1.7 - 0.7 * roughness) * 6 for a perceptual roughness: the inverse.
                float roughness = (1.7f - Mathf.Sqrt(Mathf.Max(2.89f - 2.8f * mip / 6f, 0f))) / 1.4f;
                _commands.SetGlobalTexture(s_source, _sourceCube);
                _commands.SetGlobalFloat(s_roughness, Mathf.Clamp01(roughness));
                _commands.SetGlobalFloat(s_sourceSize, _resolution);
                for (int face = Mathf.Max(one, 0); face <= (one < 0 ? 5 : one); face++) {
                    DrawFace(_filtered[index], mip, face, 1);
                }
            }
        }

        void DrawFace(RenderTexture cube, int mip, int face, int pass) {
            int size = Mathf.Max(_resolution >> mip, 1);
            _commands.SetRenderTarget(cube, mip, (CubemapFace)face);
            _commands.SetGlobalFloat(s_face, face);
            _commands.SetGlobalVector(s_target, new Vector4(size, size, 0f, 0f));
            _commands.DrawProcedural(Matrix4x4.identity, _material, pass, MeshTopology.Triangles, 3);
        }

        void ReleaseTextures() {
            Release(_sourceCube);
            Release(_filtered[0]);
            Release(_filtered[1]);
            _sourceCube = _filtered[0] = _filtered[1] = null;
        }

        static void Release(RenderTexture texture) {
            if (texture == null) {
                return;
            }
            texture.Release();
            if (Application.isPlaying) {
                UnityEngine.Object.Destroy(texture);
            } else {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        public void Dispose() {
            ReleaseTextures();
            _commands.Release();
        }
    }
}
