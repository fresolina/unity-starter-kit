using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// Holds a light's bounce steady while the light itself flickers (Docs/texel-linked-realtime-gi/design.md, Light sources): a
    /// candle, a fire. The bounce takes <see cref="Intensity"/> in place of the light's own, so a flicker computes nothing. Switching,
    /// moving or recolouring the light is bounced as ever. Not for a light that is dimmed, unless what dims it sets this too.
    /// </summary>
    [RequireComponent(typeof(Light))]
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Texel Linked GI Steady Light")]
    public sealed class TexelLinkedGiSteadyLight : MonoBehaviour {
        [Tooltip("The intensity the bounce takes while the light is on, whatever the light's own does: the mean of its flicker.")]
        [SerializeField, Min(0f)] float _intensity = 1f;

        /// <summary>The intensity the bounce takes while the light is on.</summary>
        public float Intensity {
            get => _intensity;
            set => _intensity = Mathf.Max(value, 0f);
        }

        void Reset() => _intensity = GetComponent<Light>().intensity;

        // For the Inspector's tick.
        void OnEnable() { }
    }
}
