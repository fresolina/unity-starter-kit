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
        }

        static SurfaceType Make(SurfaceGenerator generator) {
            var type = ScriptableObject.CreateInstance<SurfaceType>();
            type.Generator = generator;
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
