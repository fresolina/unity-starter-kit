using UnityEngine;

namespace Acurati.TracedGi.Samples {
    /// <summary>
    /// Flickers a light like a wood fire: its intensity follows two layers of noise around the intensity it starts with.
    /// The bounce light follows in the same frame: the light's layer is converged at unit strength and only scaled.
    /// </summary>
    [RequireComponent(typeof(Light))]
    public sealed class FireFlicker : MonoBehaviour {
        [Tooltip("How far the intensity strays from where it started, as a share of it.")]
        [SerializeField, Range(0f, 1f)] float _amount = 0.3f;

        [Tooltip("How fast the flicker changes.")]
        [SerializeField, Min(0f)] float _speed = 5f;

        Light _light;
        float _baseIntensity;
        float _seed;

        void OnEnable() {
            _light = GetComponent<Light>();
            _baseIntensity = _light.intensity;
            _seed = Random.value * 100f;
        }

        void OnDisable() {
            if (_light != null) {
                _light.intensity = _baseIntensity;
            }
        }

        void Update() {
            float t = Time.time * _speed + _seed;
            float noise = Mathf.PerlinNoise(t, 0f) * 0.7f + Mathf.PerlinNoise(t * 2.7f, 3.1f) * 0.3f;
            _light.intensity = _baseIntensity * (1f + _amount * (noise * 2f - 1f));
        }
    }
}
