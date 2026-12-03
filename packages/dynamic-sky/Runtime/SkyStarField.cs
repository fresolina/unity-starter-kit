using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.DynamicSky {
    /// <summary>
    /// The stars: a small quad each, drawn after the skybox and added to it (DynamicSkyStars.shader). The stars are hashed
    /// points, one at most per cell of a grid on the six faces of a cube, warped to even out the cells' sizes, standing
    /// still in the world; some of them twinkle. The vertex shader places them, and hides them behind the air's light and
    /// the clouds.
    /// </summary>
    sealed class SkyStarField : IDisposable {
        /// <summary>Cells along a side of a cube face: DSKY_STAR_CELLS in the shader.</summary>
        public const int Cells = 64;

        /// <summary>The share of the stars that twinkle.</summary>
        const float TwinklingShare = 0.3f;

        readonly Material _material;
        Mesh _mesh;
        uint _seed;
        float _density = -1f;

        public SkyStarField(Material material) {
            _material = material;
        }

        public int Count { get; private set; }

        /// <summary>Makes the mesh of a seed's stars, unless it is the one already made.</summary>
        public void Configure(int seed, float density) {
            uint s = unchecked((uint)seed);
            if (_mesh != null && s == _seed && density == _density) {
                return;
            }
            _seed = s;
            _density = density;

            var stars = new List<Vector3>();
            var corners = new List<Vector4>();
            var light = new List<Vector3>();
            for (uint id = 0; id < 6 * Cells * Cells; id++) {
                uint h = SkyRandom.Hash(s, id);
                if (SkyRandom.ToUnit(h) > density) {
                    continue;
                }
                uint h2 = SkyRandom.Hash(h);
                uint h3 = SkyRandom.Hash(h2);
                float x = id % Cells + 0.2f + 0.6f * SkyRandom.ToUnit(h2);
                float y = id / Cells % Cells + 0.2f + 0.6f * SkyRandom.ToUnit(SkyRandom.Hash(unchecked(h2 + 1u)));
                var star = new Vector3(x, y, id / (Cells * Cells));
                float magnitude = SkyRandom.ToUnit(h3);
                float brightness = 0.04f + Mathf.Pow(magnitude, 6f);
                Vector3 colour = Vector3.Lerp(new Vector3(0.65f, 0.78f, 1f), new Vector3(1f, 0.82f, 0.62f), SkyRandom.ToUnit(SkyRandom.Hash(h3)));
                float phase = 2f * Mathf.PI * SkyRandom.ToUnit(SkyRandom.Hash(unchecked(h3 + 7u)));
                bool twinkles = SkyRandom.ToUnit(SkyRandom.Hash(unchecked(h3 + 13u))) < TwinklingShare;
                float speed = twinkles ? 4f + 5f * SkyRandom.ToUnit(SkyRandom.Hash(unchecked(h3 + 17u))) : 0f;
                for (int corner = 0; corner < 4; corner++) {
                    stars.Add(star);
                    corners.Add(new Vector4((corner & 1) * 2 - 1, (corner >> 1) * 2 - 1, phase, speed));
                    light.Add(colour * brightness);
                }
            }

            Count = stars.Count / 4;
            var indices = new int[Count * 6];
            for (int i = 0; i < Count; i++) {
                int v = i * 4, k = i * 6;
                indices[k] = v;
                indices[k + 1] = v + 2;
                indices[k + 2] = v + 1;
                indices[k + 3] = v + 1;
                indices[k + 4] = v + 2;
                indices[k + 5] = v + 3;
            }
            if (_mesh == null) {
                _mesh = new Mesh { name = "Dynamic Sky Stars", hideFlags = HideFlags.HideAndDontSave };
            }
            _mesh.Clear();
            _mesh.indexFormat = IndexFormat.UInt32;
            _mesh.SetVertices(stars);
            _mesh.SetUVs(0, corners);
            _mesh.SetUVs(1, light);
            _mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
        }

        /// <summary>Draws the stars for one camera, this frame.</summary>
        public void Draw(Camera camera, int layer) {
            if (Count > 0) {
                SkyQuads.Draw(_mesh, _material, camera, layer);
            }
        }

        public void Dispose() {
            SkyQuads.Destroy(_mesh);
            _mesh = null;
        }
    }
}
