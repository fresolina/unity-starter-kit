using System;
using UnityEngine;

namespace Acurati.DynamicSky {
    /// <summary>
    /// The sun's and the moon's discs: a small quad each, drawn after the skybox and added to it (DynamicSkyDiscs.shader),
    /// which places them from the sky's shader values.
    /// </summary>
    sealed class SkyDiscQuads : IDisposable {
        readonly Material _material;
        Mesh _mesh;

        public SkyDiscQuads(Material material) {
            _material = material;
            var corners = new Vector3[8];
            var indices = new int[12];
            for (int body = 0; body < 2; body++) {
                int v = body * 4, k = body * 6;
                for (int corner = 0; corner < 4; corner++) {
                    corners[v + corner] = new Vector3((corner & 1) * 2 - 1, (corner >> 1) * 2 - 1, body);
                }
                indices[k] = v;
                indices[k + 1] = v + 2;
                indices[k + 2] = v + 1;
                indices[k + 3] = v + 1;
                indices[k + 4] = v + 2;
                indices[k + 5] = v + 3;
            }
            _mesh = new Mesh { name = "Dynamic Sky Discs", hideFlags = HideFlags.HideAndDontSave, vertices = corners };
            _mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
        }

        /// <summary>Draws the discs for one camera, this frame.</summary>
        public void Draw(Camera camera, int layer) => SkyQuads.Draw(_mesh, _material, camera, layer);

        public void Dispose() {
            SkyQuads.Destroy(_mesh);
            _mesh = null;
        }
    }

    /// <summary>What the quads drawn after the skybox share.</summary>
    static class SkyQuads {
        public static void Draw(Mesh mesh, Material material, Camera camera, int layer) {
            var parameters = new RenderParams(material) {
                camera = camera,
                layer = layer,
                // The vertices are not where the quads show: they are placed round the camera, so these bounds are too.
                worldBounds = new Bounds(camera.transform.position, Vector3.one * 10f),
                shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off,
                reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off,
            };
            Graphics.RenderMesh(parameters, mesh, 0, Matrix4x4.identity);
        }

        public static void Destroy(Mesh mesh) {
            if (mesh == null) {
                return;
            }
            if (Application.isPlaying) {
                UnityEngine.Object.Destroy(mesh);
            } else {
                UnityEngine.Object.DestroyImmediate(mesh);
            }
        }
    }
}
