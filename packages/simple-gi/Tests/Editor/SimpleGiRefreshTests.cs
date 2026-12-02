using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// <see cref="SimpleGiSystem.Refresh"/> on cubes on a layer of their own: added, removed and changed objects are
    /// picked up, and every other box keeps its light exactly, history and all.
    /// </summary>
    public class SimpleGiRefreshTests {
        const int Layer = 30;

        readonly List<GameObject> _created = new List<GameObject>();
        SimpleGiSystem _system;
        SphericalHarmonicsL2 _ambientProbe;

        [SetUp]
        public void SetUp() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            // A uniform white sky, so every box gets light to keep.
            _ambientProbe = RenderSettings.ambientProbe;
            var sky = new SphericalHarmonicsL2();
            sky.AddAmbientLight(Color.white);
            RenderSettings.ambientProbe = sky;

            Cube(new Vector3(0f, -0.1f, 0f), new Vector3(6f, 0.2f, 6f));
            Cube(new Vector3(0f, 0.5f, 0f), Vector3.one);
            var host = new GameObject("Simple GI");
            _created.Add(host);
            host.SetActive(false);
            _system = host.AddComponent<SimpleGiSystem>();
            var serialized = new SerializedObject(_system);
            serialized.FindProperty("_layers").intValue = 1 << Layer;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            host.SetActive(true);
            _system.Settle();
        }

        [TearDown]
        public void TearDown() {
            foreach (GameObject created in _created) {
                if (created != null) {
                    Object.DestroyImmediate(created);
                }
            }
            _created.Clear();
            RenderSettings.ambientProbe = _ambientProbe;
        }

        [Test]
        public void AnAddedObjectGetsABoxAndTheOthersKeepTheirLight() {
            Assert.That(_system.BoxCount, Is.EqualTo(2));
            Dictionary<Vector3, Vector4[]> before = LightByBox();

            Cube(new Vector3(2f, 0.5f, 0f), Vector3.one);
            _system.Refresh();

            Assert.That(_system.BoxCount, Is.EqualTo(3));
            Dictionary<Vector3, Vector4[]> after = LightByBox();
            foreach (KeyValuePair<Vector3, Vector4[]> box in before) {
                Assert.That(after[box.Key], Is.EqualTo(box.Value), $"the box at {box.Key} kept its light");
                Assert.That(box.Value[0].x, Is.GreaterThan(0.1f), $"the box at {box.Key} had light to keep");
            }
            Vector4[] added = after[new Vector3(2f, 0.5f, 0f)];
            Assert.That(added, Has.All.EqualTo(Vector4.zero), "the new box starts from nothing");
            Assert.That(_system.Converged, Is.False, "the new box has light to settle");

            _system.Settle();
            Assert.That(LightByBox()[new Vector3(2f, 0.5f, 0f)][0].x, Is.GreaterThan(0.1f), "the new box's light settled");
        }

        [Test]
        public void WhereTheGpuCannotBeWaitedForTheLightStartsOverOnceTheCoverageArrives() {
            Dictionary<Vector3, Vector4[]> before = LightByBox();
            BoxCoverage.ForceLater = true;
            try {
                Cube(new Vector3(2f, 0.5f, 0f), Vector3.one);
                _system.Refresh();
                Assert.That(_system.Cache, Is.Null, "no light until the coverage has been read");
                // A second change before the first one's coverage arrives: only the last counts.
                Cube(new Vector3(-2f, 0.5f, 0f), Vector3.one);
                _system.Refresh();
                AsyncGPUReadback.WaitAllRequests();
            } finally {
                BoxCoverage.ForceLater = false;
            }

            Assert.That(_system.BoxCount, Is.EqualTo(4));
            Assert.That(_system.Cache, Is.Not.Null);
            _system.Settle();
            Dictionary<Vector3, Vector4[]> after = LightByBox();
            Assert.That(after.Keys, Is.SupersetOf(before.Keys));
            foreach (KeyValuePair<Vector3, Vector4[]> box in after) {
                Assert.That(box.Value[0].x, Is.GreaterThan(0.1f), $"the box at {box.Key} has light");
            }
        }

        [Test]
        public void ARemovedObjectLosesItsBoxAndTheOthersKeepTheirLight() {
            GameObject removed = Cube(new Vector3(-2f, 0.5f, 0f), Vector3.one);
            _system.Refresh();
            _system.Settle();
            Dictionary<Vector3, Vector4[]> before = LightByBox();

            Object.DestroyImmediate(removed);
            _system.Refresh();

            Assert.That(_system.BoxCount, Is.EqualTo(2));
            Dictionary<Vector3, Vector4[]> after = LightByBox();
            Assert.That(after.Keys, Is.EquivalentTo(new[] { new Vector3(0f, -0.1f, 0f), new Vector3(0f, 0.5f, 0f) }));
            foreach (KeyValuePair<Vector3, Vector4[]> box in after) {
                Assert.That(box.Value, Is.EqualTo(before[box.Key]), $"the box at {box.Key} kept its light");
            }
        }

        [Test]
        public void AnObjectWhoseMeshChangedStartsOverAndTheOthersKeepTheirLight() {
            GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh sphereMesh = sphere.GetComponent<MeshFilter>().sharedMesh;
            Object.DestroyImmediate(sphere);
            GameObject changed = Cube(new Vector3(-2f, 0.5f, 0f), Vector3.one);
            _system.Refresh();
            _system.Settle();
            Dictionary<Vector3, Vector4[]> before = LightByBox();

            changed.GetComponent<MeshFilter>().sharedMesh = sphereMesh;
            _system.Refresh();

            Assert.That(_system.BoxCount, Is.EqualTo(3));
            Dictionary<Vector3, Vector4[]> after = LightByBox();
            Assert.That(after[new Vector3(-2f, 0.5f, 0f)], Has.All.EqualTo(Vector4.zero), "the changed box starts from nothing");
            Assert.That(after[new Vector3(0f, -0.1f, 0f)], Is.EqualTo(before[new Vector3(0f, -0.1f, 0f)]));
            Assert.That(after[new Vector3(0f, 0.5f, 0f)], Is.EqualTo(before[new Vector3(0f, 0.5f, 0f)]));
        }

        GameObject Cube(Vector3 position, Vector3 scale) {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _created.Add(cube);
            cube.layer = Layer;
            cube.transform.position = position;
            cube.transform.localScale = scale;
            return cube;
        }

        /// <summary>Every box's texels (light and update count), by the box's centre rounded to centimetres.</summary>
        Dictionary<Vector3, Vector4[]> LightByBox() {
            PackedHalf4[] texels = _system.Cache.Read();
            var byBox = new Dictionary<Vector3, Vector4[]>();
            for (int box = 0; box < _system.BoxCount; box++) {
                var light = new Vector4[_system.Cache.TexelsInBox(box)];
                int first = _system.Cache.FirstTexel(box, 0);
                for (int i = 0; i < light.Length; i++) {
                    light[i] = texels[first + i].ToVector4();
                }
                Vector3 center = _system.Boxes[box].Center;
                byBox.Add(new Vector3(Mathf.Round(center.x * 100f), Mathf.Round(center.y * 100f), Mathf.Round(center.z * 100f)) / 100f, light);
            }
            return byBox;
        }
    }
}
