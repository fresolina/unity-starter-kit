using System.Collections.Generic;
using System.IO;
using System.Linq;
using Acurati.SimpleGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// The visual check renderer on a block on a floor: its camera and light see only a layer of their own, so whatever
    /// else the scene holds stays out of the images.
    /// </summary>
    public class VisualChecksTests {
        const int Layer = 31;
        const int Width = 160;
        const int Height = 90;

        readonly List<GameObject> _created = new List<GameObject>();
        string _folder;
        Camera _camera;
        Light _sun;

        [SetUp]
        public void SetUp() {
            GameObject floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.localScale = new Vector3(6f, 0.2f, 6f);
            GameObject block = GameObject.CreatePrimitive(PrimitiveType.Cube);
            block.transform.position = new Vector3(0f, 0.6f, 0f);
            floor.layer = Layer;
            block.layer = Layer;
            _created.Add(floor);
            _created.Add(block);

            _sun = new GameObject("Sun").AddComponent<Light>();
            _created.Add(_sun.gameObject);
            _sun.type = LightType.Directional;
            _sun.shadows = LightShadows.Hard;
            _sun.cullingMask = 1 << Layer;
            _sun.transform.rotation = Quaternion.Euler(60f, 30f, 0f);

            _camera = new GameObject("Camera").AddComponent<Camera>();
            _created.Add(_camera.gameObject);
            _camera.cullingMask = 1 << Layer;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            // Grey, as a sky would be: on black, a project's auto exposure meters mostly empty background, goes to its
            // brightest and turns both suns' images white.
            _camera.backgroundColor = new Color(0.4f, 0.4f, 0.4f);
            _camera.transform.SetPositionAndRotation(new Vector3(0f, 5f, -5f), Quaternion.Euler(45f, 0f, 0f));

            _folder = FileUtil.GetUniqueTempPathInProject();
        }

        [TearDown]
        public void TearDown() {
            foreach (GameObject created in _created) {
                Object.DestroyImmediate(created);
            }
            _created.Clear();
            if (Directory.Exists(_folder)) {
                Directory.Delete(_folder, true);
            }
        }

        [Test]
        public void EverySunAndViewGetsAnImageAndTheCameraAndSunArePutBack() {
            var views = new[] {
                new VisualCheckSet.View { Name = "Front", Position = new Vector3(0f, 4f, -4f), Rotation = new Vector3(45f, 0f, 0f) },
                new VisualCheckSet.View { Name = "Side", Position = new Vector3(4f, 4f, 0f), Rotation = new Vector3(45f, -90f, 0f) },
            };
            var suns = new[] { new VisualCheckSet.SunAngle { Name = "Low", Elevation = 5f, Azimuth = 90f } };
            Vector3 cameraPosition = _camera.transform.position;
            Quaternion cameraRotation = _camera.transform.rotation;
            Quaternion sunRotation = _sun.transform.rotation;
            File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(_folder).FullName, "Stale.png"), new byte[] { 1 });

            string sheet = VisualChecks.Render(_camera, _sun, null, views, suns, true, _folder, Width, Height);

            Assert.That(Directory.GetFiles(_folder, "*.png").Select(Path.GetFileName), Is.EquivalentTo(new[] {
                "Scene sun - 01 Front.png", "Scene sun - 02 Side.png", "Low - 01 Front.png", "Low - 02 Side.png",
                VisualChecks.ContactSheetName,
            }), "one image per sun and view, the contact sheet, and the stale image gone");
            Assert.That(sheet, Is.EqualTo(Path.Combine(_folder, VisualChecks.ContactSheetName)));
            Assert.That(_camera.transform.position, Is.EqualTo(cameraPosition));
            Assert.That(_camera.transform.rotation, Is.EqualTo(cameraRotation));
            Assert.That(_camera.targetTexture, Is.Null);
            Assert.That(_sun.transform.rotation, Is.EqualTo(sunRotation));

            Texture2D front = Load("Scene sun - 01 Front.png");
            Texture2D lowFront = Load("Low - 01 Front.png");
            Texture2D contactSheet = Load(VisualChecks.ContactSheetName);
            try {
                Assert.That(front.width, Is.EqualTo(Width));
                Assert.That(front.height, Is.EqualTo(Height));
                // Thumbnails are the image at most 320 wide, so these stay whole: two columns and two rows, 4 apart.
                Assert.That(contactSheet.width, Is.EqualTo(2 * Width + 4));
                Assert.That(contactSheet.height, Is.EqualTo(2 * Height + 4));
                Assert.That(MeanDifference(front, lowFront), Is.GreaterThan(0.02f), "the sun turned for the low sun's images");
            } finally {
                Object.DestroyImmediate(front);
                Object.DestroyImmediate(lowFront);
                Object.DestroyImmediate(contactSheet);
            }
        }

        [Test]
        public void ASetWithoutViewsIsRefused() {
            Assert.Throws<System.ArgumentException>(() => VisualChecks.Render(_camera, _sun, null,
                new VisualCheckSet.View[0], new VisualCheckSet.SunAngle[0], true, _folder, Width, Height));
        }

        Texture2D Load(string file) {
            var texture = new Texture2D(2, 2);
            texture.LoadImage(File.ReadAllBytes(Path.Combine(_folder, file)));
            return texture;
        }

        static float MeanDifference(Texture2D a, Texture2D b) {
            Color[] pa = a.GetPixels();
            Color[] pb = b.GetPixels();
            float sum = 0f;
            for (int i = 0; i < pa.Length; i++) {
                sum += Mathf.Abs(pa[i].r - pb[i].r) + Mathf.Abs(pa[i].g - pb[i].g) + Mathf.Abs(pa[i].b - pb[i].b);
            }
            return sum / (3f * pa.Length);
        }
    }
}
