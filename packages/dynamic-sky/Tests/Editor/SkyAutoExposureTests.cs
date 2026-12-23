using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.DynamicSky.Tests {
    /// <summary>Checks that auto exposure drives URP's exposure while it is on, and lets go of it after, and what its meter reads in a picture.</summary>
    public class SkyAutoExposureTests {
        readonly List<Object> _garbage = new List<Object>();

        [TearDown]
        public void TearDown() {
            foreach (Object o in _garbage) {
                if (o != null) {
                    Object.DestroyImmediate(o);
                }
            }
            _garbage.Clear();
        }
        [Test]
        public void ItSetsUrpsExposureWhileItIsOnAndLetsGoAfter() {
            int exposureLinear = Shader.PropertyToID("_ExposureLinear");
            float before = Shader.GetGlobalFloat(exposureLinear);
            var go = new GameObject("Auto Exposure Test");
            try {
                var exposure = go.AddComponent<SkyAutoExposure>();
                var volume = go.GetComponent<Volume>();
                Assert.IsTrue(volume.enabled && volume.isGlobal);
                Assert.IsTrue(volume.sharedProfile.TryGet(out ExposureVolume urps));
                Assert.AreEqual(exposure.Ev, urps.fixedExposure.value, 1e-4f);
                Assert.AreEqual(Mathf.Pow(2f, -exposure.Ev), Shader.GetGlobalFloat(exposureLinear), 1e-6f);

                exposure.enabled = false;
                Assert.IsFalse(volume.enabled);
                Assert.AreEqual(1f, Shader.GetGlobalFloat(exposureLinear));
            } finally {
                Object.DestroyImmediate(go);
                Shader.SetGlobalFloat(exposureLinear, before);
            }
        }

        // The picture metered is exposed, and must be reckoned back with the exposure it was drawn at. While the exposure moves, that is not the one set since.
        [Test]
        public void AViewReadsTheSameAtAnyExposureAndWhileItMoves([Values(2f, 7f, 12f)] float drawnAt, [Values(0f, 2f, -2f)] float movedBy) {
            Surface(5f, 40f, 100f, 0);
            Assert.AreEqual(100f, Metered(drawnAt, movedBy), 2f);
        }

        // UI is drawn as bright at any exposure. A sign's black panel in daylight opened the exposure, and so on, as it did not get brighter.
        [Test]
        public void UiInTheWorldIsNotLightToIt() {
            Surface(5f, 40f, 100f, 0);
            GameObject panel = Surface(4f, 5f, 0f, LayerMask.NameToLayer("UI"));
            Assert.AreEqual(100f, Metered(7f), 2f);

            // The same thing on another layer is there to be seen.
            panel.layer = 0;
            panel.GetComponent<MeshRenderer>().sharedMaterial.SetColor("_EmissionColor", Color.white);
            Assert.Less(Metered(7f), 90f);
        }

        // What the component reads, in nits, in a view along z, drawn at an exposure of `ev` that has moved since.
        float Metered(float ev, float movedBy = 0f) {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || !SystemInfo.supportsAsyncGPUReadback) {
                Assert.Ignore("no graphics device");
            }
            var go = new GameObject("Auto Exposure under test");
            _garbage.Add(go);
            go.SetActive(false);
            var exposure = go.AddComponent<SkyAutoExposure>();
            var serialized = new SerializedObject(exposure);
            serialized.FindProperty("_startEv").floatValue = ev;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            go.SetActive(true);

            var cameraGo = new GameObject("Camera under test");
            _garbage.Add(cameraGo);
            cameraGo.transform.position = s_origin;
            Camera camera = cameraGo.AddComponent<Camera>();
            var target = new RenderTexture(16, 16, 24);
            _garbage.Add(target);
            camera.targetTexture = target;
            camera.Render(); // as a frame: its volumes are the ones the meter's picture is drawn with
            serialized.FindProperty("_startEv").floatValue = ev + movedBy;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            exposure.enabled = false;
            exposure.enabled = true;
            exposure.Meter(camera);
            AsyncGPUReadback.WaitAllRequests();
            float nits = exposure.SceneLuminance;
            camera.targetTexture = null;
            Object.DestroyImmediate(cameraGo);
            Object.DestroyImmediate(go);
            return nits;
        }

        // Away from whatever is in the open scene.
        static readonly Vector3 s_origin = new Vector3(0f, 5000f, 0f);

        // A square before the camera that gives off so many nits, whatever light there is.
        GameObject Surface(float distance, float size, float nits, int layer) {
            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _garbage.Add(quad);
            quad.layer = layer;
            quad.transform.position = s_origin + Vector3.forward * distance;
            quad.transform.localScale = Vector3.one * size;
            var material = new Material(Shader.Find("Universal Render Pipeline/Simple Lit"));
            _garbage.Add(material);
            material.SetColor("_BaseColor", Color.black);
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", Color.white * nits);
            quad.GetComponent<MeshRenderer>().sharedMaterial = material;
            return quad;
        }
    }
}
