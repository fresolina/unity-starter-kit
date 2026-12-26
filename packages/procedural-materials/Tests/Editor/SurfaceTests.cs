using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Acurati.ProceduralMaterials.Tests {
    /// <summary>Generating, caching and applying, which need a graphics device.</summary>
    public class SurfaceTests {
        static Type[] Generators() => TypeCache.GetTypesDerivedFrom<SurfaceGenerator>().Where(t => !t.IsAbstract).ToArray();

        static Type[] PerPixelGenerators() => Generators()
            .Where(t => ((SurfaceGenerator)Activator.CreateInstance(t)).PixelShaderResource != null).ToArray();

        SurfaceType _bricks, _wood;
        GameObject _root;
        MeshFilter _filter;
        MeshRenderer _renderer;

        [SetUp]
        public void SetUp() {
            ProceduralTextureCache.Clear();
            ProceduralTextureCache.Quality = 2;
            // The generators are tested on what they draw, before compression.
            ProceduralTextureCache.Compression = false;
            _bricks = Make(new BrickGenerator { Seed = 5 });
            _wood = Make(new WoodGenerator { Seed = 5 });
            _root = new GameObject("Surface test");
            GameObject model = GameObject.CreatePrimitive(PrimitiveType.Cube);
            model.name = "Model";
            model.transform.SetParent(_root.transform, false);
            model.transform.localScale = new Vector3(3f, 2f, 0.2f);
            _filter = model.GetComponent<MeshFilter>();
            _renderer = model.GetComponent<MeshRenderer>();
        }

        [TearDown]
        public void TearDown() {
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_bricks);
            Object.DestroyImmediate(_wood);
            ProceduralTextureCache.Clear();
            ProceduralTextureCache.Quality = 0;
            ProceduralTextureCache.Compression = true;
            ProceduralTextureCache.TexelsPerFrame = 0;
            ProceduralTextureCache.CacheTextures = false;
            TextureCompressor.ForceThroughCpu = false;
        }

        // Lets the blocks that are on their way back arrive, and the cache take them.
        static IEnumerator Compressed() {
            // A map's blocks are asked for once the one before it has arrived.
            for (int i = 0; i < 100 && ProceduralTextureCache.Compressing; i++) {
                AsyncGPUReadback.WaitAllRequests();
                yield return null;
            }
            Assert.IsFalse(ProceduralTextureCache.Compressing, "still compressing");
        }

        [UnityTest]
        public IEnumerator BlocksThroughTheCpuGiveTheSameTextures() {
            if (!TextureCompressor.Supported) {
                Assert.Ignore("This device cannot compress.");
            }
            ProceduralTextureCache.Compression = true;
            // With a metal map, so that there are three maps to bring back.
            SurfaceType iron = Make(new IronGenerator { Seed = 5 });
            try {
                string[] maps = Maps(iron);
                Material copied = ProceduralTextureCache.Acquire(iron);
                var expected = maps.Select(map => (copied.GetTexture(map).graphicsFormat,
                    Sampled(copied.GetTexture(map), 0), Sampled(copied.GetTexture(map), 2))).ToArray();
                ProceduralTextureCache.Clear();

                TextureCompressor.ForceThroughCpu = true;
                Material read = ProceduralTextureCache.Acquire(iron);
                Assert.IsFalse(UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsCompressedFormat(
                    read.mainTexture.graphicsFormat), "shown uncompressed until the blocks are back");
                yield return Compressed();
                for (int i = 0; i < maps.Length; i++) {
                    Texture texture = read.GetTexture(maps[i]);
                    Assert.AreEqual(expected[i].graphicsFormat, texture.graphicsFormat, maps[i]);
                    CollectionAssert.AreEqual(expected[i].Item2, Sampled(texture, 0), maps[i]);
                    CollectionAssert.AreEqual(expected[i].Item3, Sampled(texture, 2), maps[i]);
                }
            } finally {
                Object.DestroyImmediate(iron);
            }
        }

        [UnityTest]
        public IEnumerator ASetFreedWhileItsBlocksAreOnTheirWayIsLeftAlone() {
            if (!TextureCompressor.Supported) {
                Assert.Ignore("This device cannot compress.");
            }
            ProceduralTextureCache.Compression = true;
            TextureCompressor.ForceThroughCpu = true;
            ProceduralTextureCache.Acquire(_bricks);
            ProceduralTextureCache.Clear();
            // A scene change can collect unreferenced native textures before the readbacks complete.
            EditorUtility.UnloadUnusedAssetsImmediate();
            yield return Compressed();
            Assert.AreEqual(0, ProceduralTextureCache.Count);
            Assert.AreEqual(0, ProceduralTextureCache.Bytes);
        }

        [Test]
        public void ANormalMapIsBc5OnlyWhereTheShadersReadItThere() {
            Assert.AreEqual((UnityEngine.Experimental.Rendering.GraphicsFormat.RG_BC5_UNorm, TextureCompressor.Bc5Pass),
                TextureCompressor.Choose(srgb: false, normal: true, astc: false, twoChannels: true));
            Assert.AreEqual((UnityEngine.Experimental.Rendering.GraphicsFormat.RGBA_BC7_UNorm, TextureCompressor.Bc7Pass),
                TextureCompressor.Choose(srgb: false, normal: true, astc: false, twoChannels: false));
            Assert.AreEqual((UnityEngine.Experimental.Rendering.GraphicsFormat.RGBA_ASTC4X4_UNorm, TextureCompressor.AstcNormalPass),
                TextureCompressor.Choose(srgb: false, normal: true, astc: true, twoChannels: false));
        }

        static SurfaceType Make(SurfaceGenerator generator) {
            var type = ScriptableObject.CreateInstance<SurfaceType>();
            type.Generator = generator;
            // Baked unless a test says otherwise.
            type.PerPixel = false;
            return type;
        }

        static Color32[] Pixels(Texture texture) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, 0, TextureFormat.RGBA32);
            request.WaitForCompletion();
            Assert.IsFalse(request.hasError);
            return request.GetData<Color32>().ToArray();
        }

        static int Difference(Color32 a, Color32 b) => Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b);

        // The maps a type's materials show, the one of SurfaceGenerator.ExtraMap last.
        static string[] Maps(SurfaceType type) => type.Generator.ExtraMap switch {
            ExtraMap.Metallic => new[] { "_BaseMap", "_BumpMap", "_MetallicGlossMap" },
            ExtraMap.Emission => new[] { "_BaseMap", "_BumpMap", "_EmissionMap" },
            _ => new[] { "_BaseMap", "_BumpMap" },
        };

        static Type[] GeneratorsWithAnExtraMap() => Generators()
            .Where(t => ((SurfaceGenerator)Activator.CreateInstance(t)).ExtraMap != ExtraMap.None).ToArray();

        static void AssertAPictureWithoutSeams(Texture texture) {
            Color32[] pixels = Pixels(texture);
            int width = texture.width, height = texture.height;
            Assert.Greater(pixels.Select(p => p.r + p.g * 256).Distinct().Count(), 16, "a picture");
            // Opposite edges are neighbours: they differ no more than the most different neighbouring columns or
            // rows inside. Not than the average ones: a gap between boards lies on the edge, as others lie inside.
            var columns = new double[width];
            var rows = new double[height];
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    // The last column and row are compared with the first.
                    columns[x] += Difference(pixels[y * width + x], pixels[y * width + (x + 1) % width]);
                    rows[y] += Difference(pixels[y * width + x], pixels[(y + 1) % height * width + x]);
                }
            }
            Assert.LessOrEqual(columns[width - 1], columns.Take(width - 1).Max() * 1.2 + height, "left and right");
            Assert.LessOrEqual(rows[height - 1], rows.Take(height - 1).Max() * 1.2 + width, "top and bottom");
        }

        [Test]
        public void EveryGeneratorDrawsATextureWithoutSeams([ValueSource(nameof(Generators))] Type generator,
            [Values("_BaseMap", "_BumpMap")] string map) {
            SurfaceType type = Make((SurfaceGenerator)Activator.CreateInstance(generator));
            try {
                AssertAPictureWithoutSeams(ProceduralTextureCache.Acquire(type).GetTexture(map));
            } finally {
                Object.DestroyImmediate(type);
            }
        }

        [Test]
        public void ADugFaceWithStonesHasNoSeams([Values("_BaseMap", "_BumpMap")] string map, [Values(2.4f, 0.5f)] float covered) {
            Assert.AreEqual((0f, 0f), (new EarthGenerator().Spade, new EarthGenerator().Stones), "types saved without them keep their look");
            SurfaceType plain = Make(new EarthGenerator { Seed = 6, Covered = covered, Roots = 0.5f });
            SurfaceType cut = Make(new EarthGenerator { Seed = 6, Covered = covered, Roots = 0.5f, Spade = 0.8f });
            SurfaceType dug = Make(new EarthGenerator { Seed = 6, Covered = covered, Roots = 0.5f, Spade = 0.8f, Stones = 1f });
            try {
                Texture texture = ProceduralTextureCache.Acquire(dug).GetTexture(map);
                AssertAPictureWithoutSeams(texture);
                Color32[] strokes = Pixels(ProceduralTextureCache.Acquire(cut).GetTexture(map));
                CollectionAssert.AreNotEqual(Pixels(ProceduralTextureCache.Acquire(plain).GetTexture(map)), strokes, "the spade shows");
                CollectionAssert.AreNotEqual(strokes, Pixels(texture), "and the stones");
            } finally {
                Object.DestroyImmediate(plain);
                Object.DestroyImmediate(cut);
                Object.DestroyImmediate(dug);
            }
        }

        [Test]
        public void AnExtraMapIsShownWithoutSeams([ValueSource(nameof(GeneratorsWithAnExtraMap))] Type generator) {
            SurfaceType type = Make((SurfaceGenerator)Activator.CreateInstance(generator));
            try {
                Material material = ProceduralTextureCache.Acquire(type);
                Assert.IsTrue(material.IsKeywordEnabled(type.Generator.ExtraMap == ExtraMap.Metallic
                    ? "_METALLICSPECGLOSSMAP" : "_EMISSION"));
                AssertAPictureWithoutSeams(material.GetTexture(Maps(type)[2]));
            } finally {
                Object.DestroyImmediate(type);
            }
        }

        [Test]
        public void TheSameSeedGivesTheSameTextureAndAnotherDoesNot([ValueSource(nameof(Generators))] Type generator) {
            var settings = (SurfaceGenerator)Activator.CreateInstance(generator);
            SurfaceType type = Make(settings);
            try {
                Color32[] first = Pixels(ProceduralTextureCache.Acquire(type).mainTexture);
                ProceduralTextureCache.Clear();
                CollectionAssert.AreEqual(first, Pixels(ProceduralTextureCache.Acquire(type).mainTexture));
                settings.Seed++;
                CollectionAssert.AreNotEqual(first, Pixels(ProceduralTextureCache.Acquire(type).mainTexture));
            } finally {
                Object.DestroyImmediate(type);
            }
        }

        [Test]
        public void AChangedSettingIsAnotherKey() {
            var bricks = new BrickGenerator();
            string before = bricks.KeyText();
            bricks.Mortar = Color.red;
            Assert.AreNotEqual(before, bricks.KeyText());
        }

        [Test]
        public void ATypeIsGeneratedOnceAndKept() {
            int before = ProceduralTextureCache.Generated;
            ProceduralSurface surface = _root.AddComponent<ProceduralSurface>();
            surface.Type = _bricks;
            Material bricks = _renderer.sharedMaterial;
            Material again = ProceduralTextureCache.Acquire(_bricks);
            Assert.AreSame(bricks, again);
            ProceduralTextureCache.Release(again);
            surface.Type = _wood;
            surface.Type = _bricks;
            Assert.AreEqual(before + 2, ProceduralTextureCache.Generated);

            Object.DestroyImmediate(surface);
            long budget = ProceduralTextureCache.BudgetBytes;
            try {
                ProceduralTextureCache.BudgetBytes = 0;
                ProceduralTextureCache.Release(ProceduralTextureCache.Acquire(_bricks));
                Assert.AreEqual(0, ProceduralTextureCache.Count, "nothing is held, so nothing is kept over the budget");
            } finally {
                ProceduralTextureCache.BudgetBytes = budget;
            }
        }

        [Test]
        public void APerPixelTypeBakesNothingUnlessATemplateAsksForTextures() {
            _bricks.PerPixel = true;
            int before = ProceduralTextureCache.Generated;
            Material perPixel = ProceduralTextureCache.Acquire(_bricks);
            Assert.AreEqual(before, ProceduralTextureCache.Generated);
            Assert.AreEqual(_bricks.Generator.PixelShaderResource, "ProceduralMaterials/Bricks Lit");
            Assert.AreSame(Resources.Load<Shader>(_bricks.Generator.PixelShaderResource), perPixel.shader);
            Assert.IsNotNull(perPixel.GetTexture("_Detail"));
            Assert.AreSame(perPixel, ProceduralTextureCache.Acquire(_bricks));

            var template = new Material(Resources.Load<Material>("ProceduralMaterials/Surface Template"));
            try {
                Material baked = ProceduralTextureCache.Acquire(_bricks, template);
                Assert.AreEqual(before + 1, ProceduralTextureCache.Generated);
                Assert.AreSame(template.shader, baked.shader);
                Assert.IsNotNull(baked.GetTexture("_BaseMap"));
            } finally {
                Object.DestroyImmediate(template);
            }
        }

        [Test]
        public void ACachedBakedGiSurfaceKeepsAShaderThatReadsBakedGi() {
            _bricks.PerPixel = true;
            ProceduralSurface surface = _root.AddComponent<ProceduralSurface>();
            surface.BakedGi = true;
            surface.Type = _bricks;

            ProceduralTextureCache.CacheTextures = true;
            surface.Refresh();
            ProceduralTextureCache.Finish();
            surface.ShowCached();

            Material cached = _renderer.sharedMaterial;
            Assert.AreEqual("Procedural Materials/Cached Lit Baked GI", cached.shader.name);
            Assert.IsNotNull(cached.GetTexture("_BaseMap"));
            Assert.IsTrue(cached.IsKeywordEnabled("_NORMALMAP"));
        }

        [Test]
        public void CachingKeepsASurfacePerPixelUntilItsTexturesAreReady() {
            _bricks.PerPixel = true;
            Material original = _renderer.sharedMaterial;
            ProceduralSurface surface = _root.AddComponent<ProceduralSurface>();
            surface.Type = _bricks;
            Shader perPixel = _renderer.sharedMaterial.shader;

            int generated = ProceduralTextureCache.Generated;
            long without = ProceduralTextureCache.Bytes;
            Assert.AreEqual(1, ProceduralTextureCache.Count, "nothing is baked before it is asked for");

            ProceduralTextureCache.TexelsPerFrame = 8192;
            ProceduralTextureCache.CacheTextures = true;
            surface.Refresh();
            Assert.IsTrue(surface.Caching);
            Assert.AreEqual(generated + 1, ProceduralTextureCache.Generated);
            ProceduralTextureCache.Advance(ProceduralTextureCache.TexelsPerFrame);
            surface.ShowCached();
            Assert.AreSame(perPixel, _renderer.sharedMaterial.shader, "per pixel part way");

            ProceduralTextureCache.Finish();
            surface.ShowCached();
            Assert.IsFalse(surface.Caching);
            Assert.AreNotSame(perPixel, _renderer.sharedMaterial.shader);
            Assert.AreEqual(512, _renderer.sharedMaterial.mainTexture.width);

            Texture cached = _renderer.sharedMaterial.mainTexture;

            ProceduralTextureCache.CacheTextures = false;
            surface.Refresh();
            Assert.AreSame(perPixel, _renderer.sharedMaterial.shader, "per pixel again");
            Assert.IsTrue(cached == null, "the cached texture is destroyed");
            Assert.AreEqual(1, ProceduralTextureCache.Count);
            Assert.AreEqual(without, ProceduralTextureCache.Bytes);

            // Switched off part way: what was begun goes too.
            ProceduralTextureCache.CacheTextures = true;
            surface.Refresh();
            ProceduralTextureCache.Advance(ProceduralTextureCache.TexelsPerFrame);
            ProceduralTextureCache.CacheTextures = false;
            surface.Refresh();
            Assert.IsFalse(ProceduralTextureCache.Generating);
            Assert.AreEqual(without, ProceduralTextureCache.Bytes);

            // A set that nobody holds any more goes with the switch itself.
            ProceduralTextureCache.CacheTextures = true;
            surface.Refresh();
            surface.enabled = false;
            Assert.AreEqual(2, ProceduralTextureCache.Count);
            ProceduralTextureCache.CacheTextures = false;
            Assert.AreEqual(1, ProceduralTextureCache.Count);
            Assert.AreSame(original, _renderer.sharedMaterial);
        }

        [Test]
        public void SwitchingCachingOffKeepsTheTexturesThatOthersAskedFor() {
            Material baked = ProceduralTextureCache.Acquire(_bricks);
            ProceduralTextureCache.Release(baked);
            _bricks.PerPixel = true;
            ProceduralTextureCache.CacheTextures = true;
            ProceduralSurface surface = _root.AddComponent<ProceduralSurface>();
            surface.Type = _bricks;
            ProceduralTextureCache.CacheTextures = false;
            surface.Refresh();
            Assert.IsTrue(baked.mainTexture != null);
            Assert.AreEqual(2, ProceduralTextureCache.Count);
        }

        [Test]
        public void ATypesResolutionSizesItsBakedTextures() {
            // The setup's quality is a quarter of the generator's size.
            Texture full = ProceduralTextureCache.Acquire(_bricks).mainTexture;
            _bricks.Resolution = SurfaceResolution.Double;
            Texture doubled = ProceduralTextureCache.Acquire(_bricks).mainTexture;
            _bricks.Resolution = SurfaceResolution.Half;
            Texture half = ProceduralTextureCache.Acquire(_bricks).mainTexture;
            Assert.AreEqual(full.width * 2, doubled.width);
            Assert.AreEqual(full.height * 2, doubled.height);
            Assert.AreEqual(full.width / 2, half.width);
        }

        [Test]
        public void ThePerPixelShadersCompile([ValueSource(nameof(Generators))] Type generator) {
            var made = (SurfaceGenerator)Activator.CreateInstance(generator);
            string resource = made.PixelShaderResource;
            Assert.IsNotNull(resource, "A surface type has a per pixel shader as well as baked textures.");
            foreach (string name in new[] { resource, made.BakedGiPixelShaderResource }) {
                var material = new Material(Resources.Load<Shader>(name));
                try {
                    for (int pass = 0; pass < material.passCount; pass++) {
                        UnityEditor.ShaderUtil.CompilePass(material, pass, true);
                    }
                    Assert.IsFalse(UnityEditor.ShaderUtil.ShaderHasError(material.shader), name);
                } finally {
                    Object.DestroyImmediate(material);
                }
            }
        }

        // The light a camera sees of the test's cube, its mean, with a lightmap of one colour on it.
        Color Lit(Color light) {
            var lightmap = new Texture2D(4, 4, TextureFormat.RGBAFloat, false, true);
            var target = new RenderTexture(32, 32, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var read = new Texture2D(32, 32, TextureFormat.RGBAFloat, false, true);
            var eye = new GameObject("Eye");
            RenderTexture active = RenderTexture.active;
            try {
                lightmap.SetPixels(Enumerable.Repeat(light, 16).ToArray());
                lightmap.Apply();
                LightmapSettings.lightmapsMode = LightmapsMode.NonDirectional;
                LightmapSettings.lightmaps = new[] { new LightmapData { lightmapColor = lightmap } };
                _renderer.lightmapIndex = 0;
                _renderer.lightmapScaleOffset = new Vector4(1f, 1f, 0f, 0f);
                // Close enough that the cube's 3 x 2 m face fills the picture.
                eye.transform.position = _root.transform.position + new Vector3(0f, 0f, -1f);
                Camera camera = eye.AddComponent<Camera>();
                camera.fieldOfView = 60f;
                camera.nearClipPlane = 0.05f;
                camera.allowMSAA = false;
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, 32, 32), 0, 0);
                Color[] pixels = read.GetPixels();
                return new Color(pixels.Average(p => p.r), pixels.Average(p => p.g), pixels.Average(p => p.b));
            } finally {
                RenderTexture.active = active;
                foreach (Object made in new Object[] { eye, target, read, lightmap }) {
                    Object.DestroyImmediate(made);
                }
            }
        }

        [Test]
        public void APerPixelSurfaceReadsItsLightmap([ValueSource(nameof(PerPixelGenerators))] Type generator) {
            LightmapData[] lightmaps = LightmapSettings.lightmaps;
            LightmapsMode mode = LightmapSettings.lightmapsMode;
            DefaultReflectionMode reflections = RenderSettings.defaultReflectionMode;
            Texture reflection = RenderSettings.customReflectionTexture;
            bool async = ShaderUtil.allowAsyncCompilation;
            SurfaceType type = Make((SurfaceGenerator)Activator.CreateInstance(generator));
            type.PerPixel = true;
            var black = new Cubemap(4, TextureFormat.RGBA32, false);
            foreach (CubemapFace face in new[] { CubemapFace.PositiveX, CubemapFace.NegativeX, CubemapFace.PositiveY, CubemapFace.NegativeY,
                CubemapFace.PositiveZ, CubemapFace.NegativeZ }) {
                black.SetPixels(Enumerable.Repeat(Color.black, 16).ToArray(), face);
            }
            black.Apply();
            try {
                // Else the first picture has the placeholder's colour.
                ShaderUtil.allowAsyncCompilation = false;
                // Nothing to reflect: how much a surface reflects follows its light too, but only up to what there is.
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                RenderSettings.customReflectionTexture = black;
                _root.transform.position = new Vector3(5000f, 5000f, 5000f);
                _renderer.sharedMaterial = ProceduralTextureCache.Acquire(type);
                // What else lights it, the scene's lights and sky, is the same in all.
                Color none = Lit(Color.black), once = Lit(new Color(0f, 1f, 0f)) - none, twice = Lit(new Color(0f, 2f, 0f)) - none;
                Assert.Greater(once.g, 0.005f, "the lightmap lights the surface");
                Assert.AreEqual(2f, twice.g / once.g, 0.02f, "in proportion to its light");
                Assert.AreEqual(0f, once.r, once.g * 0.01f, "in its own colour");
            } finally {
                ShaderUtil.allowAsyncCompilation = async;
                RenderSettings.defaultReflectionMode = reflections;
                RenderSettings.customReflectionTexture = reflection;
                Object.DestroyImmediate(black);
                LightmapSettings.lightmaps = lightmaps;
                LightmapSettings.lightmapsMode = mode;
                Object.DestroyImmediate(type);
            }
        }

        [Test]
        public void ASurfaceWhoseLightmapIsDarkMirrorsNoBrightSky() {
            LightmapData[] lightmaps = LightmapSettings.lightmaps;
            LightmapsMode mode = LightmapSettings.lightmapsMode;
            DefaultReflectionMode reflections = RenderSettings.defaultReflectionMode;
            Texture reflection = RenderSettings.customReflectionTexture;
            bool async = ShaderUtil.allowAsyncCompilation;
            var sky = new Cubemap(16, TextureFormat.RGBAHalf, true);
            SurfaceType type = Make(new TileGenerator());
            type.PerPixel = true;
            try {
                ShaderUtil.allowAsyncCompilation = false;
                _root.transform.position = new Vector3(5000f, 5000f, 5000f);
                _renderer.sharedMaterial = ProceduralTextureCache.Acquire(type);
                Color Under(float bright, float light) {
                    foreach (CubemapFace face in new[] { CubemapFace.PositiveX, CubemapFace.NegativeX, CubemapFace.PositiveY, CubemapFace.NegativeY,
                        CubemapFace.PositiveZ, CubemapFace.NegativeZ }) {
                        sky.SetPixels(Enumerable.Repeat(new Color(bright, bright, bright), 256).ToArray(), face);
                    }
                    sky.Apply(true);
                    RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                    RenderSettings.customReflectionTexture = sky;
                    return Lit(new Color(light, light, light));
                }
                Color dark = Under(0f, 0f);
                Assert.AreEqual(dark.g, Under(100f, 0f).g, 0.001f, "in the dark");
                Assert.Greater(Under(100f, 100f).g, Under(0f, 100f).g * 1.02f, "but where as much light reaches it, it does");
            } finally {
                ShaderUtil.allowAsyncCompilation = async;
                RenderSettings.defaultReflectionMode = reflections;
                RenderSettings.customReflectionTexture = reflection;
                LightmapSettings.lightmaps = lightmaps;
                LightmapSettings.lightmapsMode = mode;
                Object.DestroyImmediate(sky);
                Object.DestroyImmediate(type);
            }
        }

        [Test]
        public void ARendererMayGoPerPixelWhereTheOthersHaveTheTemplate() {
            _bricks.PerPixel = true;
            GameObject other = Object.Instantiate(_renderer.gameObject, _root.transform);
            var otherRenderer = other.GetComponent<MeshRenderer>();
            // Another shader than the package's own template has, to tell them apart.
            var template = new Material(Resources.Load<Material>("ProceduralMaterials/Surface Template")) { shader = Shader.Find("Universal Render Pipeline/Simple Lit") };
            try {
                ProceduralSurface surface = _root.AddComponent<ProceduralSurface>();
                surface.Template = template;
                surface.PerPixelRenderers.Add(_renderer);
                surface.Type = _bricks;
                Shader perPixel = Resources.Load<Shader>(_bricks.Generator.PixelShaderResource);
                Assert.AreSame(perPixel, _renderer.sharedMaterial.shader);
                Assert.AreSame(template.shader, otherRenderer.sharedMaterial.shader);

                // Cached, it has the template's shader too, which may read light that the per pixel one does not.
                ProceduralTextureCache.CacheTextures = true;
                surface.Refresh();
                ProceduralTextureCache.Finish();
                surface.ShowCached();
                Assert.AreSame(otherRenderer.sharedMaterial, _renderer.sharedMaterial);

                ProceduralTextureCache.CacheTextures = false;
                surface.ShownLighting = new ProceduralSurface.Lighting { Template = template };
                Assert.AreSame(template.shader, _renderer.sharedMaterial.shader, "the lighting shown has its own list");
                surface.ShownLighting = new ProceduralSurface.Lighting { Template = template, PerPixelRenderers = new[] { otherRenderer } };
                Assert.AreSame(template.shader, _renderer.sharedMaterial.shader);
                Assert.AreSame(perPixel, otherRenderer.sharedMaterial.shader);

                surface.ShownLighting = null;
                _bricks.PerPixel = false;
                surface.Refresh();
                Assert.AreSame(template.shader, _renderer.sharedMaterial.shader, "a type that is not per pixel keeps the template");
            } finally {
                Object.DestroyImmediate(template);
            }
        }

        // A shader file's lines without comments and blank lines.
        static string Code(string resource) {
            string path = Path.GetFullPath(AssetDatabase.GetAssetPath(Resources.Load<Shader>(resource)));
            return string.Join("\n", File.ReadAllLines(path).Select(line => line.Trim())
                .Where(line => line.Length > 0 && !line.StartsWith("//")));
        }

        [Test]
        public void TheBakedGiSiblingDiffersOnlyInThePackage([ValueSource(nameof(PerPixelGenerators))] Type generator) {
            var made = (SurfaceGenerator)Activator.CreateInstance(generator);
            string plain = Code(made.PixelShaderResource), sibling = Code(made.BakedGiPixelShaderResource);
            // The sibling has an optional SubShader of its own first, and then the plain one, the same in both.
            int first = sibling.IndexOf("SubShader {", StringComparison.Ordinal), second = sibling.LastIndexOf("SubShader {", StringComparison.Ordinal);
            Assert.Less(first, second);
            Assert.AreEqual(Regex.Replace(plain, "^(Shader \"[^\"]+)\"", "$1 Baked GI\""), sibling.Remove(first, second - first));
            // It draws the same surface: what it includes and defines of this package is what the plain one does.
            string[] Own(string code) => code.Split('\n')
                .Where(line => line.Contains("com.acurati.procedural-materials") || line.StartsWith("#define") && !line.Contains("BAKED_GI")).ToArray();
            CollectionAssert.AreEqual(Own(sibling.Substring(second)), Own(sibling.Substring(first, second - first)));
        }

        [Test]
        public void TheBakedColoursAreTheOnesSet() {
            var bricks = (BrickGenerator)_bricks.Generator;
            // Everything one colour, so that the texture is that colour but for its shading and noise.
            bricks.LightBrick = bricks.DarkBrick = bricks.BurntBrick = bricks.Mortar = new Color(0.5f, 0.3f, 0.2f);
            Color32[] pixels = Pixels(ProceduralTextureCache.Acquire(_bricks).mainTexture);
            Assert.AreEqual(0.5, pixels.Average(p => p.r / 255.0), 0.06);
            Assert.AreEqual(0.2, pixels.Average(p => p.b / 255.0), 0.04);
        }

        // A mip as the shader samples it, colours sRGB encoded, whatever the texture's format.
        static Color32[] Sampled(Texture texture, int mip) {
            int width = texture.width >> mip, height = texture.height >> mip;
            var material = new Material(Resources.Load<Shader>("ProceduralMaterials/Compress"));
            var target = new RenderTexture(width, height, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm);
            try {
                target.Create();
                var values = new MaterialPropertyBlock();
                values.SetTexture("_Source", texture);
                values.SetFloat("_Mip", mip);
                values.SetFloat("_Srgb", UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsSRGBFormat(texture.graphicsFormat) ? 1f : 0f);
                using (var commands = new CommandBuffer()) {
                    commands.SetRenderTarget(target);
                    commands.DrawProcedural(Matrix4x4.identity, material, TextureCompressor.ReadPass, MeshTopology.Triangles, 3, 1, values);
                    Graphics.ExecuteCommandBuffer(commands);
                }
                return Pixels(target);
            } finally {
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(material);
            }
        }

        static double Psnr(Color32[] a, Color32[] b, int channels) {
            double squares = 0;
            for (int i = 0; i < a.Length; i++) {
                for (int c = 0; c < channels; c++) {
                    double d = a[i][c] - b[i][c];
                    squares += d * d;
                }
            }
            return 10 * Math.Log10(255.0 * 255.0 * a.Length * channels / Math.Max(squares, 1e-9));
        }

        [Test]
        public void CompressedTexturesLookAsTheUncompressedOnes([ValueSource(nameof(Generators))] Type generator) {
            if (!TextureCompressor.Supported) {
                Assert.Ignore("This device cannot compress.");
            }
            ProceduralTextureCache.Quality = 0;
            SurfaceType type = Make((SurfaceGenerator)Activator.CreateInstance(generator));
            try {
                Material plain = ProceduralTextureCache.Acquire(type);
                ProceduralTextureCache.Compression = true;
                Material packed = ProceduralTextureCache.Acquire(type);
                Assert.AreNotSame(plain, packed);
                var report = new System.Text.StringBuilder();
                double worstColour = 99, worstNormal = 99;
                foreach (string map in Maps(type)) {
                    Texture a = plain.GetTexture(map), b = packed.GetTexture(map);
                    bool normal = map == "_BumpMap";
                    // BC5 only where the build target's shaders read a normal there, such as not on Android.
                    bool bc5 = TextureCompressor.NormalFitsTwoChannels();
                    // Metal is a number, and stays one.
                    string colourFormat = map == "_MetallicGlossMap" ? "RGBA_BC7_UNorm" : "RGBA_BC7_SRGB";
                    Assert.AreEqual(normal ? bc5 ? "RG_BC5_UNorm" : "RGBA_BC7_UNorm" : colourFormat, b.graphicsFormat.ToString());
                    for (int mip = 0; Math.Min(a.width, a.height) >> mip >= 16; mip++) {
                        double psnr = Psnr(Sampled(a, mip), Sampled(b, mip), normal ? 2 : 4);
                        report.Append($"{map} mip {mip}: {psnr:F1} dB; ");
                        if (normal) {
                            worstNormal = Math.Min(worstNormal, psnr);
                        } else {
                            worstColour = Math.Min(worstColour, psnr);
                        }
                    }
                }
                TestContext.WriteLine(report.ToString());
                Debug.Log($"{generator.Name} compressed: {report}");
                Assert.Greater(worstColour, 32, report.ToString());
                // BC7 puts x and y on one line per block and BC5 does not, so rough normal maps lose more in BC7.
                Assert.Greater(worstNormal, TextureCompressor.NormalFitsTwoChannels() ? 32 : 29, report.ToString());
            } finally {
                Object.DestroyImmediate(type);
            }
        }

        // What a mip of a texture reads as once a pass has made ASTC blocks of it, decoded by Unity on the CPU. Their
        // being copied into a texture is tried only on a device that samples ASTC.
        static Color32[] ThroughAstc(Texture source, int mip, int pass) {
            RenderTexture previous = RenderTexture.active;
            RenderTexture blocks = TextureCompressor.Encode(source, mip, pass);
            int width = blocks.width * 4, height = blocks.height;
            var bytes = new RenderTexture(width, height, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm);
            var material = new Material(Resources.Load<Shader>("ProceduralMaterials/Compress"));
            var decoded = new Texture2D(width, height * 4, TextureFormat.ASTC_4x4, false, true);
            try {
                bytes.Create();
                var values = new MaterialPropertyBlock();
                values.SetTexture("_Blocks", blocks);
                using (var commands = new CommandBuffer()) {
                    commands.SetRenderTarget(bytes);
                    commands.DrawProcedural(Matrix4x4.identity, material, TextureCompressor.BytesPass, MeshTopology.Triangles, 3, 1, values);
                    Graphics.ExecuteCommandBuffer(commands);
                }
                decoded.LoadRawTextureData(Pixels(bytes).SelectMany(p => new[] { p.r, p.g, p.b, p.a }).ToArray());
                return decoded.GetPixels32();
            } finally {
                RenderTexture.active = previous;
                Object.DestroyImmediate(decoded);
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(bytes);
                Object.DestroyImmediate(blocks);
            }
        }

        [TestCase(TextureCompressor.AstcColourPass, 2)]
        [TestCase(TextureCompressor.AstcTwoPass, 0)]
        public void AnAstcBlockOfOneColourDecodesToThatColour(int pass, int off) {
            const int Size = 64;
            var source = new Texture2D(Size, Size, TextureFormat.RGBA32, false, true);
            var random = new System.Random(3);
            var pixels = new Color32[Size * Size];
            var block = new byte[4];
            for (int y = 0; y < Size; y += 4) {
                for (int x = 0; x < Size; x += 4) {
                    random.NextBytes(block);
                    for (int i = 0; i < 16; i++) {
                        pixels[(y + i / 4) * Size + x + i % 4] = new Color32(block[0], block[1], block[2], block[3]);
                    }
                }
            }
            source.SetPixels32(pixels);
            source.Apply();
            try {
                Color32[] decoded = ThroughAstc(source, 0, pass);
                bool two = pass == TextureCompressor.AstcTwoPass;
                for (int i = 0; i < pixels.Length; i++) {
                    Color32 wanted = pixels[i], got = decoded[i];
                    if (two) {
                        wanted.r = wanted.b = wanted.g;
                    }
                    for (int c = 0; c < 4; c++) {
                        Assert.AreEqual(wanted[c], got[c], off, $"texel {i}, channel {c}: {wanted} became {got}");
                    }
                }
            } finally {
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void AstcTexturesLookAsTheUncompressedOnes([ValueSource(nameof(Generators))] Type generator) {
            ProceduralTextureCache.Quality = 0;
            SurfaceType type = Make((SurfaceGenerator)Activator.CreateInstance(generator));
            var two = (Texture2D)null;
            try {
                Material plain = ProceduralTextureCache.Acquire(type);
                Texture colour = plain.GetTexture("_BaseMap"), normal = plain.GetTexture("_BumpMap");
                // The normal map as a platform with ASTC stores one: x in alpha, y in green.
                Color32[] flat = Pixels(normal);
                two = new Texture2D(normal.width, normal.height, TextureFormat.RGBA32, false, true);
                two.SetPixels32(flat.Select(p => new Color32(255, p.g, 255, p.r)).ToArray());
                two.Apply();

                var report = new System.Text.StringBuilder();
                double worstColour = 99;
                foreach (string map in Maps(type).Where(m => m != "_BumpMap")) {
                    Texture picture = plain.GetTexture(map);
                    for (int mip = 0; Math.Min(picture.width, picture.height) >> mip >= 16; mip++) {
                        double psnr = Psnr(Sampled(picture, mip), ThroughAstc(picture, mip, TextureCompressor.AstcColourPass), 4);
                        report.Append($"{map} mip {mip}: {psnr:F1} dB; ");
                        worstColour = Math.Min(worstColour, psnr);
                    }
                }
                Color32[] wanted = Sampled(two, 0), got = ThroughAstc(two, 0, TextureCompressor.AstcTwoPass);
                // Green and alpha only.
                double slopes = Psnr(wanted.Select(p => new Color32(p.g, p.a, 0, 0)).ToArray(),
                    got.Select(p => new Color32(p.g, p.a, 0, 0)).ToArray(), 2);
                report.Append($"normal mip 0: {slopes:F1} dB");
                Debug.Log($"{generator.Name} as ASTC: {report}");
                Assert.Greater(worstColour, 32, report.ToString());
                Assert.Greater(slopes, 32, report.ToString());
            } finally {
                Object.DestroyImmediate(two);
                Object.DestroyImmediate(type);
            }
        }

        [Test]
        public void DistantTexelsGetLessSmoothWhereTheNormalsDisagreeAndKeepTheirColour() {
            Texture texture = ProceduralTextureCache.Acquire(_bricks).mainTexture;
            Color32[] near = Sampled(texture, 0), far = Sampled(texture, 4);
            Assert.Less(far.Average(p => (double)p.a), near.Average(p => (double)p.a) - 2, "smoothness");
            // Colours are averaged as light, so their mean as light is kept.
            double Light(Color32[] pixels) => pixels.Average(p => (double)Mathf.GammaToLinearSpace(p.r / 255f));
            Assert.AreEqual(Light(near), Light(far), 0.01, "colour");
        }

        [Test]
        public void GeneratingSpreadOverFramesGivesTheSameTextureAfterAPlaceholder() {
            Color32[] atOnce = Pixels(ProceduralTextureCache.Acquire(_bricks).mainTexture);
            ProceduralTextureCache.Clear();
            ProceduralTextureCache.TexelsPerFrame = 8192;
            Material material = ProceduralTextureCache.Acquire(_bricks);
            Assert.IsTrue(ProceduralTextureCache.Generating);
            Assert.AreEqual(1, material.mainTexture.width, "a placeholder of one texel");
            int frames = 0;
            while (ProceduralTextureCache.Generating && frames < 1000) {
                ProceduralTextureCache.Advance(ProceduralTextureCache.TexelsPerFrame);
                frames++;
            }
            Assert.Greater(frames, 8);
            Assert.AreEqual(512, material.mainTexture.width);
            CollectionAssert.AreEqual(atOnce, Pixels(material.mainTexture));
        }

        [Test]
        public void ASetFreedPartWayIsGivenUp() {
            ProceduralTextureCache.TexelsPerFrame = 8192;
            ProceduralTextureCache.Acquire(_wood);
            ProceduralTextureCache.Advance(ProceduralTextureCache.TexelsPerFrame);
            ProceduralTextureCache.Clear();
            Assert.IsFalse(ProceduralTextureCache.Generating);
            Assert.AreEqual(0, ProceduralTextureCache.Count);
        }

        [Test]
        public void AHeightMapIsBakedOnlyWhereATypeAsksForIt() {
            Material flat = ProceduralTextureCache.Acquire(_bricks);
            Assert.IsFalse(flat.IsKeywordEnabled("_PARALLAXMAP"));
            long without = ProceduralTextureCache.Bytes;

            _bricks.HeightMap = true;
            Material relief = ProceduralTextureCache.Acquire(_bricks);
            Assert.AreNotSame(flat, relief);
            Assert.IsTrue(relief.IsKeywordEnabled("_PARALLAXMAP"));
            Assert.Greater(relief.GetFloat("_Parallax"), 0f);
            Texture map = relief.GetTexture("_ParallaxMap");
            Assert.AreEqual(relief.mainTexture.width / 4, map.width);
            // Both sets, and a height map of a sixteenth of one of the second's two maps.
            Assert.AreEqual(without * 2 + without / 32, ProceduralTextureCache.Bytes, 4.0);

            try {
                ProceduralTextureCache.HeightMaps = false;
                Assert.AreSame(flat, ProceduralTextureCache.Acquire(_bricks));
            } finally {
                ProceduralTextureCache.HeightMaps = true;
            }

            _bricks.HeightScale = 2f;
            Material deeper = ProceduralTextureCache.Acquire(_bricks);
            Assert.AreEqual(relief.GetFloat("_Parallax") * 2f, deeper.GetFloat("_Parallax"), 1e-6f);
            Assert.AreSame(map, deeper.GetTexture("_ParallaxMap"), "the same textures, seen deeper");
        }

        [Test]
        public void TheHeightMapKeepsTheBricksOnTheMeshAndSinksTheMortar([Values(0f, 0.4f, 1f)] float wear) {
            ((BrickGenerator)_bricks.Generator).Wear = wear;
            _bricks.HeightMap = true;
            // At full size: a small map is blurred over more than a joint.
            ProceduralTextureCache.Quality = 0;
            Color32[] pixels = Pixels(ProceduralTextureCache.Acquire(_bricks).GetTexture("_ParallaxMap"));
            int[] sorted = pixels.Select(p => (int)p.g).OrderBy(g => g).ToArray();
            // Bricks cover most of the tile, so three quarters of the way up is on a face.
            Assert.AreEqual(128, sorted[sorted.Length * 3 / 4], 16, "faces on the mesh");
            Assert.Less(sorted[sorted.Length / 100], 40, "mortar well behind them");
            Assert.Less(pixels.Count(p => p.g == 0 || p.g == 255), pixels.Length / 100, "clipped");
        }

        [Test]
        public void ATemplateWithoutAHeightMapGetsNone() {
            _bricks.HeightMap = true;
            var template = new Material(Resources.Load<Material>("ProceduralMaterials/Surface Template")) { name = "Flat template" };
            try {
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Flat template has no height map"));
                Assert.IsFalse(ProceduralTextureCache.Acquire(_bricks, template).IsKeywordEnabled("_PARALLAXMAP"));
                ProceduralTextureCache.Acquire(_bricks, template);
            } finally {
                Object.DestroyImmediate(template);
            }
        }

        [Test]
        public void DisablingPutsTheOriginalsBack() {
            Mesh mesh = _filter.sharedMesh;
            Material material = _renderer.sharedMaterial;
            ProceduralSurface surface = _root.AddComponent<ProceduralSurface>();
            surface.Type = _bricks;
            Assert.AreNotSame(mesh, _filter.sharedMesh);
            Assert.AreEqual(mesh.vertexCount, _filter.sharedMesh.vertexCount);
            Assert.AreEqual(mesh.name, _filter.sharedMesh.name);
            Assert.AreNotSame(material, _renderer.sharedMaterial);
            surface.enabled = false;
            Assert.AreSame(mesh, _filter.sharedMesh);
            Assert.AreSame(material, _renderer.sharedMaterial);
        }

        [Test]
        public void ASurfaceEnabledInsideAnotherTakesItsRenderersOver() {
            GameObject inner = new GameObject("Inner");
            inner.transform.SetParent(_root.transform, false);
            GameObject model = GameObject.CreatePrimitive(PrimitiveType.Cube);
            model.transform.SetParent(inner.transform, false);
            MeshFilter filter = model.GetComponent<MeshFilter>();
            MeshRenderer renderer = model.GetComponent<MeshRenderer>();
            Mesh mesh = filter.sharedMesh;
            Material material = renderer.sharedMaterial;
            ProceduralSurface nested = inner.AddComponent<ProceduralSurface>();
            nested.Type = _wood;
            nested.enabled = false;
            ProceduralSurface outer = _root.AddComponent<ProceduralSurface>();
            outer.Type = _bricks;
            Assert.AreNotSame(mesh, filter.sharedMesh, "the outer covers it while the nested one is off");

            nested.enabled = true;
            // As saving does: the outer first.
            outer.Suspend();
            nested.Suspend();

            Assert.AreSame(mesh, filter.sharedMesh);
            Assert.AreSame(material, renderer.sharedMaterial);
        }

        [Test]
        public void ADuplicateGetsBackTheOriginals() {
            Mesh mesh = _filter.sharedMesh;
            Material material = _renderer.sharedMaterial;
            _root.AddComponent<ProceduralSurface>().Type = _bricks;
            GameObject copy = Object.Instantiate(_root);
            try {
                copy.GetComponent<ProceduralSurface>().enabled = false;
                Assert.AreSame(mesh, copy.GetComponentInChildren<MeshFilter>().sharedMesh);
                Assert.AreSame(material, copy.GetComponentInChildren<MeshRenderer>().sharedMaterial);
            } finally {
                Object.DestroyImmediate(copy);
            }
        }

        [Test]
        public void ASavedSceneKeepsItsOwnMeshAndMaterial() {
            const string Path = "Assets/Procedural Materials Test.unity";
            _root.AddComponent<ProceduralSurface>().Type = _bricks;
            Mesh copy = _filter.sharedMesh;
            try {
                Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), Path, true));
                string text = File.ReadAllText(Path);
                StringAssert.Contains("m_Mesh: {fileID: 10202, guid: 0000000000000000e000000000000000", text);
                Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(text, "_dressed: *\r?\n"), "no key to changes");
                StringAssert.DoesNotContain("_changes", text);
                Assert.AreNotSame(Resources.GetBuiltinResource<Mesh>("Cube.fbx"), _filter.sharedMesh, "applied again");
            } finally {
                AssetDatabase.DeleteAsset(Path);
            }
        }

        [Test]
        public void APrefabMadeFromASurfacedObjectKeepsTheOriginals() {
            const string Path = "Assets/Procedural Materials Test.prefab";
            Mesh mesh = _filter.sharedMesh;
            Material material = _renderer.sharedMaterial;
            _root.AddComponent<ProceduralSurface>().Type = _bricks;
            try {
                PrefabUtility.SaveAsPrefabAsset(_root, Path);
                Editor.PrefabRepair.Repair(Path);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Path);
                Assert.AreSame(mesh, prefab.GetComponentInChildren<MeshFilter>().sharedMesh);
                Assert.AreSame(material, prefab.GetComponentInChildren<MeshRenderer>().sharedMaterial);
            } finally {
                AssetDatabase.DeleteAsset(Path);
            }
        }

        [Test]
        public void AFitForABuildBecomesTheScenesMeshAndNeedsOnlyMaterialsAfter() {
            Mesh original = _filter.sharedMesh;
            ProceduralSurface surface = _root.AddComponent<ProceduralSurface>();
            surface.Type = _bricks;
            surface.BakeFit(new FittedMeshes(HideFlags.None));
            Mesh built = _filter.sharedMesh;
            try {
                Assert.AreNotSame(original, built);
                Assert.AreEqual(HideFlags.None, built.hideFlags, "saved with the built scene");
                surface.Refresh();
                Assert.AreSame(built, _filter.sharedMesh);
                Assert.AreSame(ProceduralTextureCache.Acquire(_bricks), _renderer.sharedMaterial);
                surface.enabled = false;
                Assert.AreSame(built, _filter.sharedMesh, "the fit stays");
                Assert.AreNotSame(ProceduralTextureCache.Acquire(_bricks), _renderer.sharedMaterial);
            } finally {
                _filter.sharedMesh = original;
                Object.DestroyImmediate(built);
            }
        }

        [Test]
        public void CopiesOfAnObjectShareOneFittedMesh() {
            // Far enough apart, and at places that round, for the two fits to differ in their last bits.
            _root.transform.position = new Vector3(0.1f, 0.2f, 0.3f);
            ProceduralSurface surface = _root.AddComponent<ProceduralSurface>();
            surface.Type = _bricks;
            GameObject copy = Object.Instantiate(_root);
            try {
                copy.transform.position = new Vector3(137.3f, 4.7f, -89.9f);
                var other = copy.GetComponent<ProceduralSurface>();
                other.Refresh();
                var filter = copy.GetComponentInChildren<MeshFilter>();
                Mesh shared = _filter.sharedMesh;
                Assert.AreSame(shared, filter.sharedMesh);

                surface.enabled = false;
                Assert.IsTrue(shared != null, "the copy still uses it");
                Assert.AreSame(shared, filter.sharedMesh);
                other.enabled = false;
                Assert.IsTrue(shared == null, "destroyed with its last user");
            } finally {
                Object.DestroyImmediate(copy);
            }
        }

        [Test]
        public void ObjectsOfOtherSizesGetMeshesOfTheirOwn() {
            _root.AddComponent<ProceduralSurface>().Type = _bricks;
            GameObject copy = Object.Instantiate(_root);
            try {
                var filter = copy.GetComponentInChildren<MeshFilter>();
                filter.transform.localScale = new Vector3(5f, 2f, 0.2f);
                copy.GetComponent<ProceduralSurface>().Refresh();
                Assert.AreNotSame(_filter.sharedMesh, filter.sharedMesh);
            } finally {
                Object.DestroyImmediate(copy);
            }
        }

        [Test]
        public void ASourceMeshChangedSinceIsNotGivenTheOldCopy() {
            Mesh original = _filter.sharedMesh;
            Mesh source = Object.Instantiate(original);
            _filter.sharedMesh = source;
            ProceduralSurface surface = _root.AddComponent<ProceduralSurface>();
            surface.Type = _bricks;
            Mesh first = _filter.sharedMesh;
            GameObject copy = Object.Instantiate(_root);
            try {
                var other = copy.GetComponent<ProceduralSurface>();
                other.Refresh();
                var filter = copy.GetComponentInChildren<MeshFilter>();
                Assert.AreSame(first, filter.sharedMesh);
                // Something the fit does not read.
                source.colors = Enumerable.Repeat(Color.red, source.vertexCount).ToArray();
                other.Refresh();
                Assert.AreNotSame(first, filter.sharedMesh);
                Assert.AreEqual(source.vertexCount, filter.sharedMesh.colors.Length);
            } finally {
                Object.DestroyImmediate(copy);
                surface.enabled = false;
                _filter.sharedMesh = original;
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void SurfacesOfABuiltSceneShareTheirFittedMeshes() {
            Mesh original = _filter.sharedMesh;
            ProceduralSurface surface = _root.AddComponent<ProceduralSurface>();
            surface.Type = _bricks;
            GameObject copy = Object.Instantiate(_root);
            var meshes = new FittedMeshes(HideFlags.None);
            Mesh built = null;
            try {
                copy.transform.position = new Vector3(3f, 0f, 0f);
                surface.BakeFit(meshes);
                copy.GetComponent<ProceduralSurface>().BakeFit(meshes);
                built = _filter.sharedMesh;
                Assert.AreSame(built, copy.GetComponentInChildren<MeshFilter>().sharedMesh);
                Assert.AreEqual(1, meshes.Count);
            } finally {
                _filter.sharedMesh = original;
                Object.DestroyImmediate(copy);
                Object.DestroyImmediate(built);
            }
        }

        // A prefab of the surfaced cube with Fit In Prefab on, its fit stored, and a spawned copy of it to work with.
        void WithAPrefabFit(Action<string, GameObject> use) {
            const string Path = "Assets/Procedural Materials Fit Test.prefab";
            // A prefab can only keep a type that is an asset.
            const string TypePath = "Assets/Procedural Materials Fit Test Type.asset";
            AssetDatabase.CreateAsset(Object.Instantiate(_bricks), TypePath);
            var surfaced = _root.AddComponent<ProceduralSurface>();
            surfaced.FitInPrefab = true;
            surfaced.Type = AssetDatabase.LoadAssetAtPath<SurfaceType>(TypePath);
            GameObject spawned = null;
            try {
                PrefabUtility.SaveAsPrefabAsset(_root, Path);
                Editor.PrefabRepair.Repair(Path);
                Editor.PrefabBake.Update(Path);
                spawned = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(Path));
                use(Path, spawned);
            } finally {
                Object.DestroyImmediate(spawned);
                AssetDatabase.DeleteAsset(Path);
                AssetDatabase.DeleteAsset("Assets/Procedural Materials Fit Test Fit.asset");
                surfaced.enabled = false;
                AssetDatabase.DeleteAsset(TypePath);
            }
        }

        [Test]
        public void APrefabKeepsItsOwnMeshAndStoresAFittedOneBesideIt() {
            WithAPrefabFit((path, spawned) => {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var surface = prefab.GetComponent<ProceduralSurface>();
                Mesh own = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
                Assert.AreSame(own, prefab.GetComponentInChildren<MeshFilter>().sharedMesh);
                Mesh fitted = surface.StoredFit.Pieces.Single().Fitted;
                Assert.AreEqual("Assets/Procedural Materials Fit Test Fit.asset", AssetDatabase.GetAssetPath(fitted));
                CollectionAssert.Contains(AssetDatabase.GetLabels(prefab), Editor.PrefabBake.Label);
                Assert.IsFalse(Editor.PrefabBake.Update(path), "nothing has changed, so nothing is written");

                surface.FitInPrefab = false;
                PrefabUtility.SavePrefabAsset(prefab);
                Editor.PrefabBake.Update(path);
                prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.IsEmpty(prefab.GetComponent<ProceduralSurface>().StoredFit.Pieces);
                Assert.IsNull(AssetDatabase.LoadMainAssetAtPath("Assets/Procedural Materials Fit Test Fit.asset"));
                CollectionAssert.DoesNotContain(AssetDatabase.GetLabels(prefab), Editor.PrefabBake.Label);
            });
        }

        [Test]
        public void AStoredFitServesASpawnedCopyHoweverItIsMovedAndTurnedRoundTheVertical() {
            WithAPrefabFit((path, spawned) => {
                var surface = spawned.GetComponent<ProceduralSurface>();
                surface.enabled = false;
                spawned.transform.SetPositionAndRotation(new Vector3(41.3f, 2f, -7.9f), Quaternion.Euler(0f, 73f, 0f));
                Assert.IsTrue(surface.StoredFitApplies());
                spawned.transform.rotation = Quaternion.Euler(40f, 0f, 0f);
                Assert.IsFalse(surface.StoredFitApplies(), "courses would not be level");
                spawned.transform.rotation = Quaternion.identity;
                spawned.transform.localScale = new Vector3(2f, 1f, 1f);
                Assert.IsFalse(surface.StoredFitApplies(), "another size");
            });
        }

        [Test]
        public void AStoredFitOfBoardsServesATiltedCopy() {
            _bricks.Generator = new WoodGenerator();
            WithAPrefabFit((path, spawned) => {
                var surface = spawned.GetComponent<ProceduralSurface>();
                surface.enabled = false;
                spawned.transform.rotation = Quaternion.Euler(40f, 10f, 70f);
                Assert.IsTrue(surface.StoredFitApplies());
            });
        }

        [Test]
        public void AChangedTypeLeavesAStoredFitUnusedUntilItIsMadeAgain() {
            WithAPrefabFit((path, spawned) => {
                var surface = spawned.GetComponent<ProceduralSurface>();
                surface.enabled = false;
                Assert.IsTrue(surface.StoredFitApplies());
                Mesh stored = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<ProceduralSurface>()
                    .StoredFit.Pieces.Single().Fitted;
                SurfaceType type = surface.Type;
                ((BrickGenerator)type.Generator).Brick.x = 0.3f;
                Assert.IsFalse(surface.StoredFitApplies());
                EditorUtility.SetDirty(type);
                AssetDatabase.SaveAssetIfDirty(type);
                Assert.IsTrue(Editor.PrefabBake.Update(path));
                Mesh again = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<ProceduralSurface>()
                    .StoredFit.Pieces.Single().Fitted;
                Assert.AreSame(stored, again, "written over, so that what refers to it still does");
            });
        }

        [Test]
        public void AResizedObjectIsFittedAgain() {
            ProceduralSurface surface = _root.AddComponent<ProceduralSurface>();
            surface.Type = _bricks;
            Vector2[] before = _filter.sharedMesh.uv;
            _filter.transform.localScale = new Vector3(5f, 2f, 0.2f);
            surface.Refresh();
            CollectionAssert.AreNotEqual(before, _filter.sharedMesh.uv);
        }
    }
}
