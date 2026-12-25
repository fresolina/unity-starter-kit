using System;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// The runtime on the GPU (Docs/texel-linked-realtime-gi/design.md, The update and Reading the light): it bounces light as
    /// the CPU solver does, one bounce an update; the sky lights only what sees it; Texel Linked GI/Lit reads the light
    /// texture; a lost light texture comes back; and an update allocates nothing.
    /// </summary>
    public class TexelLinkedGiRuntimeTests {
        static readonly Vector3 s_centre = new Vector3(-400f, 2f, 600f);

        TestScene _scene;

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
        }

        [TearDown]
        public void TearDown() {
            _scene.Dispose();
            // The Lit test points the shaders at its own texture: back to the open scene's volume, if any.
            TexelLinkedGiVolume.BindGlobals();
        }

        [Test]
        public void TheGpuMatchesTheCpuSolver() {
            _scene.TwoRooms(s_centre, _scene.Material(0.6f, 0.2f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = Runtime(data);
            Update(runtime, 30, Dark);
            AssertMatches(runtime.ReadIncoming(), TexelLinkedGiCpuSolver.Run(data, null, 30), "after 30 updates");
        }

        [Test]
        public void EachUpdateAddsOneBounce() {
            _scene.TwoRooms(s_centre, _scene.Material(0.6f, 0.2f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = Runtime(data);
            int done = 0;
            foreach (int updates in new[] { 1, 2, 3, 5 }) {
                Update(runtime, updates - done, Dark);
                done = updates;
                AssertMatches(runtime.ReadIncoming(), TexelLinkedGiCpuSolver.Run(data, null, updates), $"after {updates} updates");
            }
        }

        [Test]
        public void TheSkyLightsOnlyWhatSeesIt() {
            // A closed room 3 m inside on a ground slab, under a bright sky: the ground outside takes the sky, nothing inside
            // sees it, directly or through a bounce.
            Material grey = _scene.Material(0.5f);
            _scene.Slab(s_centre + new Vector3(0f, -0.15f, 0f), new Vector3(9f, 0.1f, 9f), grey);
            _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(3.2f, 0.1f, 3.2f), grey);
            _scene.Slab(s_centre + new Vector3(0f, 3.05f, 0f), new Vector3(3.2f, 0.1f, 3.2f), grey);
            _scene.Slab(s_centre + new Vector3(-1.55f, 1.5f, 0f), new Vector3(0.1f, 3f, 3.2f), grey);
            _scene.Slab(s_centre + new Vector3(1.55f, 1.5f, 0f), new Vector3(0.1f, 3f, 3.2f), grey);
            _scene.Slab(s_centre + new Vector3(0f, 1.5f, -1.55f), new Vector3(3f, 3f, 0.1f), grey);
            _scene.Slab(s_centre + new Vector3(0f, 1.5f, 1.55f), new Vector3(3f, 3f, 0.1f), grey);
            _scene.Room("Room", s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(3f, 3f, 3f));
            _scene.MakeVolume(s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(10f, 4f, 10f), texelSize: 0.5f);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            var sky = new SphericalHarmonicsL2();
            sky.AddAmbientLight(Color.white * 2f);
            using var runtime = Runtime(data);
            Update(runtime, 10, new SHCoefficients(sky));
            Vector3[] light = runtime.ReadIncoming();
            float brightestInside = 0f, brightestOutside = 0f;
            for (int t = 0; t < data.TexelCount; t++) {
                if (data.TexelRooms[t] < data.RoomCount) {
                    brightestInside = Mathf.Max(brightestInside, light[t].x);
                } else {
                    brightestOutside = Mathf.Max(brightestOutside, light[t].x);
                }
            }
            Assert.That(brightestOutside, Is.GreaterThan(1f), "the ground and the roof take the sky");
            Assert.That(brightestInside, Is.LessThan(1e-3f), "the room stays dark");
        }

        [Test]
        public void TheLitCopyReadsTheLightTexture() {
            // A quad of Texel Linked GI/Lit whose renderer's rect covers a light texture of one colour, rendered twice with
            // twice the light: the difference is the diffuse albedo times the light, whatever else lights it.
            Material material = _scene.Material(0.5f);
            material.SetFloat("_Smoothness", 0f);
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            try {
                Object.DestroyImmediate(quad.GetComponent<Collider>());
                Mesh mesh = Object.Instantiate(quad.GetComponent<MeshFilter>().sharedMesh);
                mesh.uv2 = mesh.uv;
                quad.GetComponent<MeshFilter>().sharedMesh = mesh;
                quad.transform.position = s_centre + new Vector3(0f, 0f, 2f);
                quad.transform.rotation = Quaternion.LookRotation(Vector3.forward);
                var renderer = quad.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.SetShaderUserValue(1u);
                var rects = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, 16);
                var table = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
                table.SetData(new uint[1]);
                var readers = new GraphicsBuffer(GraphicsBuffer.Target.Structured, TexelLinkedGiRuntime.ReaderVectors, 16);
                readers.SetData(new Vector4[TexelLinkedGiRuntime.ReaderVectors]);
                rects.SetData(new[] { Vector4.zero, new Vector4(1f, 1f, 0f, 0f) });
                var light = new Texture2D(4, 4, TextureFormat.RGBAHalf, false, true) { filterMode = FilterMode.Bilinear };
                var cameraObject = new GameObject("Camera");
                var target = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                try {
                    Camera camera = cameraObject.AddComponent<Camera>();
                    camera.transform.position = s_centre;
                    camera.clearFlags = CameraClearFlags.SolidColor;
                    camera.backgroundColor = Color.black;
                    camera.fieldOfView = 20f;
                    camera.allowHDR = true;
                    camera.allowMSAA = false;
                    camera.targetTexture = target;
                    Shader.SetGlobalBuffer("_TexelLinkedGiRects", rects);
                    Shader.SetGlobalInteger("_TexelLinkedGiRectCount", 2);
                    Shader.SetGlobalBuffer("_TexelLinkedGiReaders", readers);
                    Shader.SetGlobalInteger("_TexelLinkedGiReaderCount", 1);
                    // Off: scaled to the light, the reflection would change with it.
                    Shader.SetGlobalInteger("_TexelLinkedGiReflectionsFollowLight", 0);
                    // Contact occlusion off, its table bound all the same: a draw whose shader has a buffer unbound does not draw.
                    Shader.SetGlobalInteger("_TexelLinkedGiAoOn", 0);
                    Shader.SetGlobalBuffer("_TexelLinkedGiAoTable", table);
                    Shader.SetGlobalTexture("_TexelLinkedGiAo", Texture2D.whiteTexture);
                    Shader.SetGlobalTexture("_TexelLinkedGiLight", light);
                    Shader.EnableKeyword(TexelLinkedGiVolume.Keyword);
                    float once = Render(camera, light, 0.25f), twice = Render(camera, light, 0.5f);
                    // URP's diffuse: the albedo times one minus a dielectric's reflectivity.
                    Assert.That(twice - once, Is.EqualTo(0.5f * 0.96f * 0.25f).Within(0.01f), $"{once} then {twice}");

                    // A reflection whose blurred mips hold a light that nothing in front of the quad gives, as from a window behind it: a rough
                    // surface does not mirror what it does not receive, and a polished one still shows it.
                    var cube = new Cubemap(64, TextureFormat.RGBAHalf, true);
                    DefaultReflectionMode mode = RenderSettings.defaultReflectionMode;
                    Texture custom = RenderSettings.customReflectionTexture;
                    float intensity = RenderSettings.reflectionIntensity;
                    try {
                        for (int mip = 0; mip < cube.mipmapCount; mip++) {
                            float held = mip == cube.mipmapCount - 1 ? 0.01f : 100f;
                            var pixels = new Color[(64 >> mip) * (64 >> mip)];
                            System.Array.Fill(pixels, new Color(held, held, held));
                            for (int face = 0; face < 6; face++) {
                                cube.SetPixels(pixels, (CubemapFace)face, mip);
                            }
                        }
                        cube.Apply(false);
                        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                        RenderSettings.customReflectionTexture = cube;
                        RenderSettings.reflectionIntensity = 1f;
                        float Reflected(float smoothness, int follow) {
                            material.SetFloat("_Smoothness", smoothness);
                            Shader.SetGlobalInteger("_TexelLinkedGiReflectionsFollowLight", follow);
                            return Render(camera, light, 0.25f);
                        }
                        RenderSettings.reflectionIntensity = 0f;
                        float without = Reflected(0.5f, 0);
                        RenderSettings.reflectionIntensity = 1f;
                        Assert.That(Reflected(0.5f, 0) - without, Is.GreaterThan(2f), "the reflection as it is");
                        Assert.That(Reflected(0.5f, 1) - without, Is.InRange(0.01f, 0.1f), "held to the light received");
                        Assert.That(Reflected(1f, 1), Is.EqualTo(Reflected(1f, 0)).Within(1f).Percent, "polished");
                    } finally {
                        material.SetFloat("_Smoothness", 0f);
                        Shader.SetGlobalInteger("_TexelLinkedGiReflectionsFollowLight", 0);
                        RenderSettings.defaultReflectionMode = mode;
                        RenderSettings.customReflectionTexture = custom;
                        RenderSettings.reflectionIntensity = intensity;
                        Object.DestroyImmediate(cube);
                    }

                    // The first user value past the rects' is the first reader's: its probe's even light, and little of one from beyond the
                    // quad, which faces the camera.
                    renderer.SetShaderUserValue(2u);
                    float dark = Render(camera, light, 0.5f);
                    readers.SetData(new[] { new Vector4(0f, 0f, 0f, 0.25f), new Vector4(0f, 0f, 0f, 0.25f), new Vector4(0f, 0f, 0f, 0.25f) });
                    float even = Render(camera, light, 0.5f);
                    readers.SetData(new[] { new Vector4(0f, 0f, 0.4f, 0.25f), new Vector4(0f, 0f, 0.4f, 0.25f), new Vector4(0f, 0f, 0.4f, 0.25f) });
                    float behind = Render(camera, light, 0.5f);
                    Assert.That(even - dark, Is.EqualTo(0.5f * 0.96f * 0.25f).Within(0.01f), $"{dark} then {even}");
                    Assert.That(behind, Is.InRange(dark, dark + 0.3f * (even - dark)), "little of a light that comes from beyond the quad");

                    // A part of a door's leaf takes the light of its side of the leaf, all of it however it is tilted, and what faces along the leaf
                    // that on its edges once the leaf stands in a room: here a dim room on the quad's side of the leaf, daylight on the other.
                    renderer.SetShaderUserValue(0u);
                    renderer.lightProbeUsage = LightProbeUsage.CustomProvided;
                    float Leaf(Vector3 across, float own, float edges, float beside = 2f, float reach = 1f) {
                        var block = new MaterialPropertyBlock();
                        block.CopySHCoefficientArraysFrom(new[] { TexelLinkedGiDoors.Probe(Vector3.one * own, Vector3.one * 50f, across) });
                        block.SetVector("_TexelLinkedGiLeaf", new Vector4(across.x, across.y, across.z, -Vector3.Dot(across, s_centre + across * beside)));
                        block.SetVector("_TexelLinkedGiLeafEdges", new Vector4(edges, edges, edges, reach));
                        renderer.SetPropertyBlock(block);
                        return Render(camera, light, 0.5f);
                    }
                    Vector3 tilted = new Vector3(0.8f, 0f, 0.6f);
                    float room = 0.5f * 0.96f * 0.25f;
                    Assert.That(Leaf(tilted, 0.25f, 0f) - Leaf(tilted, 0f, 0f), Is.EqualTo(room).Within(0.01f), "its own side's");
                    Assert.That(Leaf(tilted, 0f, 0f, -2f) - Leaf(tilted, 0f, 0f), Is.EqualTo(0.5f * 0.96f * 50f).Within(1f), "the other side's, from there");
                    Assert.That(Leaf(Vector3.right, 0f, 0.25f) - Leaf(Vector3.right, 0f, 0f), Is.EqualTo(room).Within(0.01f), "an edge's");
                    Assert.That(Leaf(Vector3.right, 0f, 0.25f, -2f), Is.EqualTo(Leaf(Vector3.right, 0f, 0.25f)).Within(0.01f), "the same on the side in daylight");
                    // Shut, the end of a batten or the side of a handle is lit as the side it is on.
                    Assert.That(Leaf(Vector3.right, 0.25f, 0f, 2f, 0f) - Leaf(Vector3.right, 0f, 0f, 2f, 0f), Is.EqualTo(room).Within(0.01f), "what faces along a shut leaf");
                    // Round a knob in a dim room, with daylight on the other side, it is that of the room all the way.
                    for (float angle = 0f; angle <= 90f; angle += 6f) {
                        Vector3 turned = Quaternion.Euler(0f, angle, 0f) * Vector3.forward;
                        Assert.That(Leaf(turned, 0.25f, 0.25f, 4f) - Leaf(turned, 0f, 0f, 4f), Is.EqualTo(room).Within(0.01f), $"turned by {angle} degrees");
                    }
                } finally {
                    Object.DestroyImmediate(cameraObject);
                    target.Release();
                    Object.DestroyImmediate(target);
                    Object.DestroyImmediate(light);
                    rects.Release();
                    table.Release();
                    readers.Release();
                    Object.DestroyImmediate(mesh);
                }
            } finally {
                Object.DestroyImmediate(quad);
            }
        }

        [Test]
        public void ALostLightTextureComesBack() {
            _scene.TwoRooms(s_centre, _scene.Material(0.6f, 0.2f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = Runtime(data);
            Update(runtime, 60, Dark);
            Color[] before = runtime.ReadLight();
            runtime.LightTexture.Release();
            Assert.That(runtime.LightTexture.IsCreated(), Is.False);
            Update(runtime, 1, Dark);
            Assert.That(runtime.LightTexture.IsCreated(), Is.True);
            Color[] after = runtime.ReadLight();
            float most = 0f;
            for (int p = 0; p < before.Length; p++) {
                most = Mathf.Max(most, Mathf.Abs(after[p].r - before[p].r) / Mathf.Max(before[p].r, 1e-3f));
            }
            Assert.That(most, Is.LessThan(0.01f), "every pixel as it was, the light having settled");
        }

        [Test]
        public void AnUpdateAllocatesNothing() {
            // The update as the volume records it every frame, a light flickering and its light bounced, the sky set (TexelLinkedGiLights searches the scene for lights every 30 updates, which allocates, and is not part of
            // this).
            _scene.TwoRooms(s_centre, _scene.Material(0.6f, 0.2f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight light = runtime.AddLight(TexelLinkedGiLights.Source.Directional(Vector3.down, Color.white));
            var commands = new CommandBuffer();
            SHCoefficients sky = Dark;
            try {
                for (int i = 0; i < 10; i++) {
                    Step(runtime, commands, light, i, sky);
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 100; i++) {
                    Step(runtime, commands, light, i, sky);
                }
                Assert.That(GC.GetAllocatedBytesForCurrentThread() - allocated, Is.Zero);
            } finally {
                commands.Release();
            }
        }

        static void Step(TexelLinkedGiRuntime runtime, CommandBuffer commands, TexelLinkedGiRuntime.DrawnLight light, int i, SHCoefficients sky) {
            commands.Clear();
            runtime.SetColour(light, Vector3.one * (1f + 0.5f * (i % 2)));
            runtime.SetSky(sky);
            runtime.Record(commands);
            Graphics.ExecuteCommandBuffer(commands);
        }

        static SHCoefficients Dark => new SHCoefficients(new SphericalHarmonicsL2());

        // A runtime starting dark, not from the bake's light, that bounces every update.
        static TexelLinkedGiRuntime Runtime(TexelLinkedGiData data) {
            var runtime = new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), data) {
                SettleBounces = 1000,
            };
            runtime.Work();
            return runtime;
        }

        static void Update(TexelLinkedGiRuntime runtime, int updates, SHCoefficients sky) {
            using var commands = new CommandBuffer();
            runtime.SetSky(sky);
            for (int i = 0; i < updates; i++) {
                commands.Clear();
                runtime.Record(commands);
                Graphics.ExecuteCommandBuffer(commands);
            }
        }

        // Within 1 % per texel, and a thousandth of the brightest for halves near zero.
        static void AssertMatches(Vector3[] gpu, Vector3[] cpu, string when) {
            float brightest = 0f;
            foreach (Vector3 c in cpu) {
                brightest = Mathf.Max(brightest, c.x);
            }
            Assert.That(brightest, Is.GreaterThan(0f));
            for (int t = 0; t < cpu.Length; t++) {
                Assert.That(gpu[t].x, Is.EqualTo(cpu[t].x).Within(cpu[t].x * 0.01f + brightest * 1e-3f), $"texel {t} {when}");
            }
        }

        // The quad's colour at the middle of the view with the light texture filled with the given light, linear.
        static float Render(Camera camera, Texture2D light, float value) {
            RenderTexture active = RenderTexture.active;
            var pixels = new Color[light.width * light.height];
            Array.Fill(pixels, new Color(value, value, value, 1f));
            light.SetPixels(pixels);
            light.Apply();
            camera.Render();
            RenderTexture.active = camera.targetTexture;
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true);
            pixel.ReadPixels(new Rect(32, 32, 1, 1), 0, 0);
            RenderTexture.active = active;
            float red = pixel.GetPixel(0, 0).r;
            Object.DestroyImmediate(pixel);
            return red;
        }
    }
}
