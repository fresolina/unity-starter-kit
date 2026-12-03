using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Acurati.DynamicTextures.Tests {
    /// <summary>Generating, caching and applying, which need a graphics device.</summary>
    public class SurfaceTests {
        static Type[] Generators() => TypeCache.GetTypesDerivedFrom<SurfaceGenerator>().Where(t => !t.IsAbstract).ToArray();

        SurfaceType _bricks, _wood;
        GameObject _root;
        MeshFilter _filter;
        MeshRenderer _renderer;

        [SetUp]
        public void SetUp() {
            DynamicTextureCache.Clear();
            DynamicTextureCache.Quality = 2;
            // The generators are tested on what they draw, before compression.
            DynamicTextureCache.Compression = false;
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
            DynamicTextureCache.Clear();
            DynamicTextureCache.Quality = 0;
            DynamicTextureCache.Compression = true;
            DynamicTextureCache.TexelsPerFrame = 0;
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

        [Test]
        public void EveryGeneratorDrawsATextureWithoutSeams([ValueSource(nameof(Generators))] Type generator,
            [Values("_BaseMap", "_BumpMap")] string map) {
            SurfaceType type = Make((SurfaceGenerator)Activator.CreateInstance(generator));
            try {
                Texture texture = DynamicTextureCache.Acquire(type).GetTexture(map);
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
            } finally {
                Object.DestroyImmediate(type);
            }
        }

        [Test]
        public void TheSameSeedGivesTheSameTextureAndAnotherDoesNot([ValueSource(nameof(Generators))] Type generator) {
            var settings = (SurfaceGenerator)Activator.CreateInstance(generator);
            SurfaceType type = Make(settings);
            try {
                Color32[] first = Pixels(DynamicTextureCache.Acquire(type).mainTexture);
                DynamicTextureCache.Clear();
                CollectionAssert.AreEqual(first, Pixels(DynamicTextureCache.Acquire(type).mainTexture));
                settings.Seed++;
                CollectionAssert.AreNotEqual(first, Pixels(DynamicTextureCache.Acquire(type).mainTexture));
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
            int before = DynamicTextureCache.Generated;
            DynamicSurface surface = _root.AddComponent<DynamicSurface>();
            surface.Type = _bricks;
            Material bricks = _renderer.sharedMaterial;
            Material again = DynamicTextureCache.Acquire(_bricks);
            Assert.AreSame(bricks, again);
            DynamicTextureCache.Release(again);
            surface.Type = _wood;
            surface.Type = _bricks;
            Assert.AreEqual(before + 2, DynamicTextureCache.Generated);

            Object.DestroyImmediate(surface);
            long budget = DynamicTextureCache.BudgetBytes;
            try {
                DynamicTextureCache.BudgetBytes = 0;
                DynamicTextureCache.Release(DynamicTextureCache.Acquire(_bricks));
                Assert.AreEqual(0, DynamicTextureCache.Count, "nothing is held, so nothing is kept over the budget");
            } finally {
                DynamicTextureCache.BudgetBytes = budget;
            }
        }

        [Test]
        public void APerPixelTypeBakesNothingUnlessATemplateAsksForTextures() {
            _bricks.PerPixel = true;
            int before = DynamicTextureCache.Generated;
            Material perPixel = DynamicTextureCache.Acquire(_bricks);
            Assert.AreEqual(before, DynamicTextureCache.Generated);
            Assert.AreEqual(_bricks.Generator.PixelShaderResource, "DynamicTextures/Bricks Lit");
            Assert.AreSame(Resources.Load<Shader>(_bricks.Generator.PixelShaderResource), perPixel.shader);
            Assert.IsNotNull(perPixel.GetTexture("_Detail"));
            Assert.AreSame(perPixel, DynamicTextureCache.Acquire(_bricks));

            var template = new Material(Resources.Load<Material>("DynamicTextures/Surface Template"));
            try {
                Material baked = DynamicTextureCache.Acquire(_bricks, template);
                Assert.AreEqual(before + 1, DynamicTextureCache.Generated);
                Assert.AreSame(template.shader, baked.shader);
                Assert.IsNotNull(baked.GetTexture("_BaseMap"));
            } finally {
                Object.DestroyImmediate(template);
            }
        }

        [Test]
        public void ATypesResolutionSizesItsBakedTextures() {
            // The setup's quality is a quarter of the generator's size.
            Texture full = DynamicTextureCache.Acquire(_bricks).mainTexture;
            _bricks.Resolution = SurfaceResolution.Double;
            Texture doubled = DynamicTextureCache.Acquire(_bricks).mainTexture;
            _bricks.Resolution = SurfaceResolution.Half;
            Texture half = DynamicTextureCache.Acquire(_bricks).mainTexture;
            Assert.AreEqual(full.width * 2, doubled.width);
            Assert.AreEqual(full.height * 2, doubled.height);
            Assert.AreEqual(full.width / 2, half.width);
        }

        [Test]
        public void ThePerPixelShadersCompile([ValueSource(nameof(Generators))] Type generator) {
            string resource = ((SurfaceGenerator)Activator.CreateInstance(generator)).PixelShaderResource;
            if (resource == null) {
                Assert.Pass("Only baked.");
            }
            var material = new Material(Resources.Load<Shader>(resource));
            try {
                for (int pass = 0; pass < material.passCount; pass++) {
                    UnityEditor.ShaderUtil.CompilePass(material, pass, true);
                }
                Assert.IsFalse(UnityEditor.ShaderUtil.ShaderHasError(material.shader));
            } finally {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void TheBakedColoursAreTheOnesSet() {
            var bricks = (BrickGenerator)_bricks.Generator;
            // Everything one colour, so that the texture is that colour but for its shading and noise.
            bricks.LightBrick = bricks.DarkBrick = bricks.BurntBrick = bricks.Mortar = new Color(0.5f, 0.3f, 0.2f);
            Color32[] pixels = Pixels(DynamicTextureCache.Acquire(_bricks).mainTexture);
            Assert.AreEqual(0.5, pixels.Average(p => p.r / 255.0), 0.06);
            Assert.AreEqual(0.2, pixels.Average(p => p.b / 255.0), 0.04);
        }

        // A mip as the shader samples it, colours sRGB encoded, whatever the texture's format.
        static Color32[] Sampled(Texture texture, int mip) {
            int width = texture.width >> mip, height = texture.height >> mip;
            var material = new Material(Resources.Load<Shader>("DynamicTextures/Compress"));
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
            DynamicTextureCache.Quality = 0;
            SurfaceType type = Make((SurfaceGenerator)Activator.CreateInstance(generator));
            try {
                Material plain = DynamicTextureCache.Acquire(type);
                DynamicTextureCache.Compression = true;
                Material packed = DynamicTextureCache.Acquire(type);
                Assert.AreNotSame(plain, packed);
                var report = new System.Text.StringBuilder();
                double worstColour = 99, worstNormal = 99;
                foreach (string map in new[] { "_BaseMap", "_BumpMap" }) {
                    Texture a = plain.GetTexture(map), b = packed.GetTexture(map);
                    bool normal = map == "_BumpMap";
                    Assert.AreEqual(normal ? "RG_BC5_UNorm" : "RGBA_BC7_SRGB", b.graphicsFormat.ToString());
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
                Assert.Greater(worstNormal, 32, report.ToString());
            } finally {
                Object.DestroyImmediate(type);
            }
        }

        [Test]
        public void DistantTexelsGetLessSmoothWhereTheNormalsDisagreeAndKeepTheirColour() {
            Texture texture = DynamicTextureCache.Acquire(_bricks).mainTexture;
            Color32[] near = Sampled(texture, 0), far = Sampled(texture, 4);
            Assert.Less(far.Average(p => (double)p.a), near.Average(p => (double)p.a) - 2, "smoothness");
            // Colours are averaged as light, so their mean as light is kept.
            double Light(Color32[] pixels) => pixels.Average(p => (double)Mathf.GammaToLinearSpace(p.r / 255f));
            Assert.AreEqual(Light(near), Light(far), 0.01, "colour");
        }

        [Test]
        public void GeneratingSpreadOverFramesGivesTheSameTextureAfterAPlaceholder() {
            Color32[] atOnce = Pixels(DynamicTextureCache.Acquire(_bricks).mainTexture);
            DynamicTextureCache.Clear();
            DynamicTextureCache.TexelsPerFrame = 8192;
            Material material = DynamicTextureCache.Acquire(_bricks);
            Assert.IsTrue(DynamicTextureCache.Generating);
            Assert.AreEqual(1, material.mainTexture.width, "a placeholder of one texel");
            int frames = 0;
            while (DynamicTextureCache.Generating && frames < 1000) {
                DynamicTextureCache.Advance(DynamicTextureCache.TexelsPerFrame);
                frames++;
            }
            Assert.Greater(frames, 8);
            Assert.AreEqual(512, material.mainTexture.width);
            CollectionAssert.AreEqual(atOnce, Pixels(material.mainTexture));
        }

        [Test]
        public void ASetFreedPartWayIsGivenUp() {
            DynamicTextureCache.TexelsPerFrame = 8192;
            DynamicTextureCache.Acquire(_wood);
            DynamicTextureCache.Advance(DynamicTextureCache.TexelsPerFrame);
            DynamicTextureCache.Clear();
            Assert.IsFalse(DynamicTextureCache.Generating);
            Assert.AreEqual(0, DynamicTextureCache.Count);
        }

        [Test]
        public void DisablingPutsTheOriginalsBack() {
            Mesh mesh = _filter.sharedMesh;
            Material material = _renderer.sharedMaterial;
            DynamicSurface surface = _root.AddComponent<DynamicSurface>();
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
        public void ADuplicateGetsBackTheOriginals() {
            Mesh mesh = _filter.sharedMesh;
            Material material = _renderer.sharedMaterial;
            _root.AddComponent<DynamicSurface>().Type = _bricks;
            GameObject copy = Object.Instantiate(_root);
            try {
                copy.GetComponent<DynamicSurface>().enabled = false;
                Assert.AreSame(mesh, copy.GetComponentInChildren<MeshFilter>().sharedMesh);
                Assert.AreSame(material, copy.GetComponentInChildren<MeshRenderer>().sharedMaterial);
            } finally {
                Object.DestroyImmediate(copy);
            }
        }

        [Test]
        public void ASavedSceneKeepsItsOwnMeshAndMaterial() {
            const string Path = "Assets/Dynamic Textures Test.unity";
            _root.AddComponent<DynamicSurface>().Type = _bricks;
            Mesh copy = _filter.sharedMesh;
            try {
                Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), Path, true));
                string text = File.ReadAllText(Path);
                StringAssert.Contains("m_Mesh: {fileID: 10202, guid: 0000000000000000e000000000000000", text);
                StringAssert.Contains("_changes: []", text);
                Assert.AreNotSame(Resources.GetBuiltinResource<Mesh>("Cube.fbx"), _filter.sharedMesh, "applied again");
            } finally {
                AssetDatabase.DeleteAsset(Path);
            }
        }

        [Test]
        public void APrefabMadeFromASurfacedObjectKeepsTheOriginals() {
            const string Path = "Assets/Dynamic Textures Test.prefab";
            Mesh mesh = _filter.sharedMesh;
            Material material = _renderer.sharedMaterial;
            _root.AddComponent<DynamicSurface>().Type = _bricks;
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
            DynamicSurface surface = _root.AddComponent<DynamicSurface>();
            surface.Type = _bricks;
            surface.BakeFit();
            Mesh built = _filter.sharedMesh;
            try {
                Assert.AreNotSame(original, built);
                Assert.AreEqual(HideFlags.None, built.hideFlags, "saved with the built scene");
                surface.Refresh();
                Assert.AreSame(built, _filter.sharedMesh);
                Assert.AreSame(DynamicTextureCache.Acquire(_bricks), _renderer.sharedMaterial);
                surface.enabled = false;
                Assert.AreSame(built, _filter.sharedMesh, "the fit stays");
                Assert.AreNotSame(DynamicTextureCache.Acquire(_bricks), _renderer.sharedMaterial);
            } finally {
                _filter.sharedMesh = original;
                Object.DestroyImmediate(built);
            }
        }

        [Test]
        public void AResizedObjectIsFittedAgain() {
            DynamicSurface surface = _root.AddComponent<DynamicSurface>();
            surface.Type = _bricks;
            Vector2[] before = _filter.sharedMesh.uv;
            _filter.transform.localScale = new Vector3(5f, 2f, 0.2f);
            surface.Refresh();
            CollectionAssert.AreNotEqual(before, _filter.sharedMesh.uv);
        }
    }
}
