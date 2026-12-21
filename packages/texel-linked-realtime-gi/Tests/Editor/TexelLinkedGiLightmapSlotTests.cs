using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// The light texture given to Unity as a lightmap (Docs/texel-linked-realtime-gi/design.md, Unity's lightmap slot): after the scene's own
    /// lightmaps, which stay; read as the light texture itself; and taken back with the renderers' own lightmaps when the volume unloads.
    /// </summary>
    public class TexelLinkedGiLightmapSlotTests {
        readonly List<Object> _created = new List<Object>();
        LightmapData[] _before;
        LightmapsMode _modeBefore;

        [SetUp]
        public void SetUp() {
            _before = LightmapSettings.lightmaps;
            _modeBefore = LightmapSettings.lightmapsMode;
        }

        [TearDown]
        public void TearDown() {
            LightmapSettings.lightmaps = _before;
            LightmapSettings.lightmapsMode = _modeBefore;
            foreach (Object created in _created) {
                if (created != null) {
                    Object.DestroyImmediate(created);
                }
            }
            _created.Clear();
        }

        [Test]
        public void ALightTextureIsALightmapAfterTheScenesOwnUntilItIsTakenBack() {
            var own = new Texture2D(4, 4);
            _created.Add(own);
            LightmapSettings.lightmaps = new[] { new LightmapData { lightmapColor = own } };
            var light = new RenderTexture(8, 4, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            _created.Add(light);
            light.Create();
            var colour = new Color(3.5f, 0.25f, 0.125f, 1f);
            using (var clear = new CommandBuffer()) {
                clear.SetRenderTarget(light);
                clear.ClearRenderTarget(false, true, colour);
                Graphics.ExecuteCommandBuffer(clear);
            }
            MeshRenderer reader = Renderer(), baked = Renderer();
            baked.lightmapIndex = 0;
            baked.lightmapScaleOffset = new Vector4(0.5f, 0.5f, 0.25f, 0f);
            var rect = new Vector4(0.25f, 0.5f, 0.125f, 0.5f);

            TexelLinkedGiLightmaps.Entry entry = TexelLinkedGiLightmaps.Add(light, new[] { reader, baked }, new[] { rect, rect });
            LightmapData[] lightmaps = LightmapSettings.lightmaps;
            Assert.That(lightmaps.Length, Is.EqualTo(2));
            Assert.That(lightmaps[0].lightmapColor, Is.EqualTo(own), "the scene's own stays first");
            Assert.That(reader.lightmapIndex, Is.EqualTo(1));
            Assert.That(baked.lightmapIndex, Is.EqualTo(1));
            Assert.That(reader.lightmapScaleOffset, Is.EqualTo(rect));
            Color read = Read(lightmaps[1].lightmapColor);
            Assert.That(read.r, Is.EqualTo(colour.r).Within(0.01f), "the lightmap is the light texture, as it is");
            Assert.That(read.g, Is.EqualTo(colour.g).Within(0.001f));

            TexelLinkedGiLightmaps.Remove(entry);
            Assert.That(LightmapSettings.lightmaps.Length, Is.EqualTo(1));
            Assert.That(LightmapSettings.lightmaps[0].lightmapColor, Is.EqualTo(own));
            Assert.That(reader.lightmapIndex, Is.EqualTo(-1).Or.EqualTo(0xFFFF), "no lightmap, as before");
            Assert.That(baked.lightmapIndex, Is.EqualTo(0), "its own lightmap again");
            Assert.That(baked.lightmapScaleOffset, Is.EqualTo(new Vector4(0.5f, 0.5f, 0.25f, 0f)));
        }

        [Test]
        public void WithNoLightmapsOfTheScenesOwnTheLightIsReadNonDirectionallyUntilItIsTakenBack() {
            LightmapSettings.lightmaps = new LightmapData[0];
            LightmapSettings.lightmapsMode = LightmapsMode.CombinedDirectional;
            var light = new RenderTexture(8, 4, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            _created.Add(light);
            light.Create();

            TexelLinkedGiLightmaps.Entry entry = TexelLinkedGiLightmaps.Add(light, new[] { Renderer() }, new[] { new Vector4(1f, 1f, 0f, 0f) });
            Assert.That(LightmapSettings.lightmapsMode, Is.EqualTo(LightmapsMode.NonDirectional), "builds keep only the plain lightmap variants");

            TexelLinkedGiLightmaps.Remove(entry);
            Assert.That(LightmapSettings.lightmapsMode, Is.EqualTo(LightmapsMode.CombinedDirectional), "the scene's mode again");
        }

        // As a Quest player does when the demo loads a scene additively after its volume has woken.
        [Test]
        public void ReadersMovedByASceneLoadReadTheLightAgainAtTheNextRefresh() {
            LightmapSettings.lightmaps = new LightmapData[0];
            var light = new RenderTexture(8, 4, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            _created.Add(light);
            light.Create();
            MeshRenderer reader = Renderer();
            TexelLinkedGiLightmaps.Entry entry = TexelLinkedGiLightmaps.Add(light, new[] { reader }, new[] { new Vector4(1f, 1f, 0f, 0f) });
            Texture shared = LightmapSettings.lightmaps[0].lightmapColor;
            reader.lightmapIndex = -1;
            TexelLinkedGiLightmaps.Refresh(entry, false);
            Assert.That(reader.lightmapIndex, Is.EqualTo(-1).Or.EqualTo(0xFFFF), "game code may take a renderer off its lightmap");

            LightmapSettings.lightmaps = new[] { LightmapSettings.lightmaps[0], new LightmapData() };
            reader.lightmapIndex = 1;
            TexelLinkedGiLightmaps.SceneLoaded(default, UnityEngine.SceneManagement.LoadSceneMode.Additive);
            TexelLinkedGiLightmaps.Refresh(entry, false);

            LightmapData[] lightmaps = LightmapSettings.lightmaps;
            Assert.That(lightmaps.Length, Is.EqualTo(2), "the scene's empty slot stays");
            Assert.That(lightmaps[reader.lightmapIndex].lightmapColor, Is.EqualTo(shared));
            Assert.That(LightmapSettings.lightmapsMode, Is.EqualTo(LightmapsMode.NonDirectional), "an empty slot is no lightmap of the scene's");
            TexelLinkedGiLightmaps.Remove(entry);
        }

        MeshRenderer Renderer() {
            var go = new GameObject("Reader");
            _created.Add(go);
            go.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            return go.AddComponent<MeshRenderer>();
        }

        static Color Read(Texture texture) {
            var target = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            Graphics.Blit(texture, target);
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(target, 0, TextureFormat.RGBAFloat);
            request.WaitForCompletion();
            RenderTexture.ReleaseTemporary(target);
            return request.GetData<Color>()[0];
        }
    }
}
