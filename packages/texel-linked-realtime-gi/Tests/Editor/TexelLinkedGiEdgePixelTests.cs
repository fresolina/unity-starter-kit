using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi.Tests.Editor {
    public sealed class TexelLinkedGiEdgePixelTests {
        const int Side = 128;
        const string ShaderPath = "Packages/com.acurati.texel-linked-realtime-gi/Tests/Editor/SamplePlaces.shader";

        [Test]
        public void APixelIsNotMovedWithoutMultisampling() {
            var places = new[] { Vector4.one, Vector4.one, Vector4.one, Vector4.one };
            TexelLinkedGiEdgePixels.Places(1, places);
            Assert.That(places, Is.All.EqualTo(Vector4.zero));
        }

        // The GPU's centroid is the place of a sample that the triangle covers: each must be where the shaders are told it is.
        [TestCase(2)]
        [TestCase(4)]
        [TestCase(8)]
        public void TheSamplesAreWhereTheGpuHasThem(int samples) {
            var material = new Material(AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath));
            var target = new RenderTexture(Side, Side, 0, RenderTextureFormat.ARGBFloat) { antiAliasing = samples };
            Assume.That(SystemInfo.GetRenderTextureSupportedMSAASampleCount(target.descriptor), Is.EqualTo(samples), "not supported by this GPU");
            var read = new Texture2D(Side, Side, TextureFormat.RGBAFloat, false, true);
            var places = new Vector4[4];
            TexelLinkedGiEdgePixels.Places(samples, places);
            int alone = 0, edges = 0;
            try {
                for (int turn = 0; turn < 30; turn++) {
                    var commands = new CommandBuffer();
                    commands.SetRenderTarget(target);
                    commands.ClearRenderTarget(false, true, Color.clear);
                    material.SetFloat("_Angle", turn * 0.2136f);
                    commands.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3);
                    Graphics.ExecuteCommandBuffer(commands);
                    commands.Release();
                    RenderTexture.active = target;
                    read.ReadPixels(new Rect(0, 0, Side, Side), 0, 0);
                    RenderTexture.active = null;
                    foreach (Color pixel in read.GetPixels()) {
                        int covered = Mathf.RoundToInt(pixel.a * samples);
                        if (covered == 0 || covered == samples) {
                            continue;
                        }
                        edges++;
                        int coverage = Mathf.RoundToInt(pixel.b / pixel.a), told = 0;
                        var centroid = new Vector2(pixel.r / pixel.a - 1f, pixel.g / pixel.a - 1f);
                        float nearest = float.MaxValue;
                        for (int i = 0; i < samples; i++) {
                            if ((coverage >> i & 1) != 0) {
                                told++;
                                nearest = Mathf.Min(nearest, Vector2.Distance(centroid, new Vector2(places[i / 4 * 2][i % 4], places[i / 4 * 2 + 1][i % 4])));
                            }
                        }
                        Assert.That(told, Is.EqualTo(covered), "samples told against samples drawn");
                        // With one sample covered there is only one place for it.
                        alone += covered == 1 ? 1 : 0;
                        Assert.That(nearest, Is.LessThan(0.01f), $"coverage {coverage:X}, centroid {centroid}");
                    }
                }
                Assert.That(alone, Is.GreaterThan(100));
                Assert.That(edges, Is.GreaterThan(1000));
            } finally {
                Object.DestroyImmediate(read);
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(material);
            }
        }
    }
}
