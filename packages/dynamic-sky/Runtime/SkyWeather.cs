using System;
using UnityEngine;

namespace Acurati.DynamicSky {
    /// <summary>What the sky's weather is: the few numbers the clouds and the air are driven by.</summary>
    [Serializable]
    public struct SkyWeather {
        [Range(0f, 1f), Tooltip("The share of the sky the cumulus layer covers.")]
        public float CloudCoverage;
        [Range(0f, 1f), Tooltip("How thick the clouds are: thin ones let the sun through, thick ones are dark underneath.")]
        public float CloudDensity;
        [Range(0f, 1f), Tooltip("The share of the sky the high cirrus covers.")]
        public float Cirrus;
        [Min(0f), Tooltip("Multiplies the atmosphere's haze.")]
        public float Haze;

        public static SkyWeather Clear => new SkyWeather { CloudCoverage = 0.05f, CloudDensity = 0.6f, Cirrus = 0.02f, Haze = 0.8f };
        public static SkyWeather Fair => new SkyWeather { CloudCoverage = 0.3f, CloudDensity = 0.8f, Cirrus = 0.1f, Haze = 1f };
        public static SkyWeather PartlyCloudy => new SkyWeather { CloudCoverage = 0.5f, CloudDensity = 0.9f, Cirrus = 0.3f, Haze = 1.2f };
        public static SkyWeather Overcast => new SkyWeather { CloudCoverage = 0.95f, CloudDensity = 1f, Cirrus = 0.4f, Haze = 1.8f };
        public static SkyWeather Storm => new SkyWeather { CloudCoverage = 1f, CloudDensity = 1f, Cirrus = 0.1f, Haze = 2.5f };

        public static SkyWeather Lerp(SkyWeather a, SkyWeather b, float t) => new SkyWeather {
            CloudCoverage = Mathf.Lerp(a.CloudCoverage, b.CloudCoverage, t),
            CloudDensity = Mathf.Lerp(a.CloudDensity, b.CloudDensity, t),
            Cirrus = Mathf.Lerp(a.Cirrus, b.Cirrus, t),
            Haze = Mathf.Lerp(a.Haze, b.Haze, t),
        };
    }

    /// <summary>
    /// Weather made up from a seed. It is a function of the seed and the time alone: the weather of a period is a
    /// hash of the seed and the period's number, chosen among the presets and varied a little, and the weather between two
    /// periods eases from the one to the next. So the same seed and the same time give the same weather however the time
    /// was reached (a jump, a slow run, any frame rate), which is what a deterministic test needs.
    /// </summary>
    public static class SkyWeatherGenerator {
        static readonly SkyWeather[] s_presets = {
            SkyWeather.Clear, SkyWeather.Fair, SkyWeather.PartlyCloudy, SkyWeather.Overcast, SkyWeather.Storm,
        };
        // Odds of each preset, in the order above: mostly fair weather.
        static readonly float[] s_weights = { 0.22f, 0.28f, 0.27f, 0.16f, 0.07f };

        /// <summary>The weather at <paramref name="seconds"/> into the clock, changing over <paramref name="periodSeconds"/>.</summary>
        public static SkyWeather At(int seed, double seconds, float periodSeconds) {
            double slotF = seconds / Math.Max(periodSeconds, 1f);
            long slot = (long)Math.Floor(slotF);
            float t = (float)(slotF - slot);
            t = t * t * (3f - 2f * t);
            return SkyWeather.Lerp(ForSlot(seed, slot), ForSlot(seed, slot + 1), t);
        }

        /// <summary>The weather of one period.</summary>
        public static SkyWeather ForSlot(int seed, long slot) {
            uint s = unchecked((uint)seed);
            uint lo = unchecked((uint)slot), hi = unchecked((uint)(slot >> 32));
            float pick = SkyRandom.Value(s ^ 0xA5A5A5u, lo, hi);
            int index = s_presets.Length - 1;
            float acc = 0f;
            for (int i = 0; i < s_weights.Length; i++) {
                acc += s_weights[i];
                if (pick < acc) {
                    index = i;
                    break;
                }
            }
            SkyWeather w = s_presets[index];
            float jitter = SkyRandom.Value(s ^ 0x5A5A5Au, lo, hi) * 2f - 1f;
            w.CloudCoverage = Mathf.Clamp01(w.CloudCoverage + 0.12f * jitter);
            w.CloudDensity = Mathf.Clamp01(w.CloudDensity - 0.1f * Mathf.Abs(jitter));
            w.Cirrus = Mathf.Clamp01(w.Cirrus + 0.15f * (SkyRandom.Value(s ^ 0x777u, lo, hi) - 0.5f));
            return w;
        }
    }
}
