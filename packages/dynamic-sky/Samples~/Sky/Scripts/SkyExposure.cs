using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.DynamicSky.Samples {
    /// <summary>
    /// Exposes the view from the sky's own ambient light, and tonemaps it, so the sample shows noon and a moonlit night
    /// alike. It meters nothing, so it costs next to nothing and gives the same picture for the same sky: what a
    /// measurement of the sky needs. A game that looks into rooms wants a metering auto exposure instead.
    /// Needs Use Exposure turned on in URP's graphics settings.
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class SkyExposure : MonoBehaviour {
        [SerializeField] DynamicSky _sky;
        [SerializeField, Tooltip("The sky's ambient light upwards is shown at this brightness, by day.")]
        float _key = 0.25f;
        [SerializeField, Tooltip("The lowest EV: how far the eye makes up for a dark night.")]
        float _minEv = -4f;
        [SerializeField] float _maxEv = 16f;

        Volume _volume;
        VolumeProfile _profile;
        ExposureVolume _exposure;

        void OnEnable() {
            _profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _profile.hideFlags = HideFlags.HideAndDontSave;
            _exposure = _profile.Add<ExposureVolume>(true);
            _profile.Add<Tonemapping>().mode.Override(TonemappingMode.Neutral);
            var go = new GameObject("Sky Exposure Volume") { hideFlags = HideFlags.HideAndDontSave };
            go.layer = gameObject.layer;
            _volume = go.AddComponent<Volume>();
            _volume.isGlobal = true;
            _volume.priority = 100f;
            _volume.sharedProfile = _profile;
            Apply();
        }

        void OnDisable() {
            if (_volume != null) {
                Remove(_volume.gameObject);
            }
            if (_profile != null) {
                foreach (VolumeComponent component in _profile.components) {
                    Remove(component);
                }
                Remove(_profile);
            }
        }

        static void Remove(Object o) {
            if (Application.isPlaying) {
                Destroy(o);
            } else {
                DestroyImmediate(o);
            }
        }

        void LateUpdate() => Apply();

        static float OnTheGround(Light light) =>
            light != null && light.enabled ? light.intensity * Mathf.Max(-light.transform.forward.y, 0f) : 0f;

        void Apply() {
            if (_sky == null || _exposure == null) {
                return;
            }
            Color up = _sky.AmbientUp;
            float nits = 0.2126f * up.r + 0.7152f * up.g + 0.0722f * up.b;
            // WebGL 2 cannot read the GPU back, so the sky has no ambient light to go by there: a tenth of what the sun and moon
            // light a white ground with stands in.
            if (!SystemInfo.supportsAsyncGPUReadback) {
                nits = 0.1f * (OnTheGround(_sky.SunLight) + OnTheGround(_sky.MoonLight));
            }
            nits = Mathf.Max(nits, 1e-4f);
            _exposure.mode.Override(ExposureVolume.Mode.Fixed);
            _exposure.fixedExposure.Override(Mathf.Clamp(Mathf.Log(nits / _key, 2f), _minEv, _maxEv));
        }
    }
}
