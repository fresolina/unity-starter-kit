using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.DynamicSky.Tests {
    /// <summary>Checks that auto exposure drives URP's exposure while it is on, and lets go of it after.</summary>
    public class SkyAutoExposureTests {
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
    }
}
