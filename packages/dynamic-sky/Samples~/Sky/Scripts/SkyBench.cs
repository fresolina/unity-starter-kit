using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.DynamicSky.Samples {
    /// <summary>
    /// What the sky costs on a device, headsets included: shows a list of cases in turn, some rounds of them, and logs when
    /// each begins and ends ("[SkyBench]"), for a script that reads the device's GPU time in between
    /// (scripts/quest-sky-bench.ps1). The first case draws no sky: what the others cost is their difference to it. The view
    /// is held on the upper half of the sky, however the headset is turned, and time stands still, but for the cases with drifting clouds.
    /// It runs when the player is started with <c>-skyBench &lt;seconds a case&gt;</c>.
    /// </summary>
    public sealed class SkyBench : MonoBehaviour {
        const int Rounds = 3;

        [SerializeField] DynamicSky _sky;
        [SerializeField, Tooltip("The ground is hidden while measuring, so that every pixel the view has above the horizon is sky.")]
        GameObject _ground;
        [SerializeField, Tooltip("A skybox to compare with, such as Unity's Default-Skybox; its case is left out when empty.")]
        Material _comparedSkybox;
        [SerializeField, Tooltip("A skybox of one colour: what shading every sky pixel costs at least; its case is left out when empty.")]
        Material _flatSkybox;
        [SerializeField, Tooltip("The view is held this many degrees above the horizon while measuring.")]
        float _pitch = 40f;

        enum Other { None, Flat, Compared }

        readonly struct Case {
            public readonly string Name;
            public readonly bool Night, NoSky, Drifting;
            public readonly Other Other;
            public readonly SkyWeather Weather;
            public readonly SkyCloudLayers Layers;
            public readonly SkyQuality Quality;

            public Case(string name, SkyWeather weather, bool night = false, bool noSky = false, bool drifting = false,
                Other other = Other.None, SkyCloudLayers layers = SkyCloudLayers.Both, SkyQuality quality = SkyQuality.Full) {
                Name = name;
                Weather = weather;
                Night = night;
                NoSky = noSky;
                Drifting = drifting;
                Other = other;
                Layers = layers;
                Quality = quality;
            }
        }

        static SkyWeather Weather(float coverage, float cirrus) {
            SkyWeather w = SkyWeather.PartlyCloudy;
            w.CloudCoverage = coverage;
            w.Cirrus = cirrus;
            return w;
        }

        static List<Case> Cases() => new List<Case> {
            new Case("no sky", Weather(0f, 0f), noSky: true),
            new Case("flat colour skybox", Weather(0f, 0f), other: Other.Flat),
            new Case("the compared skybox", Weather(0f, 0f), other: Other.Compared),
            new Case("day, air only", Weather(0f, 0f)),
            new Case("day, cloud code with hardly a cloud", Weather(0.02f, 0f)),
            new Case("day, partly cloudy", SkyWeather.PartlyCloudy),
            new Case("day, overcast", SkyWeather.Overcast),
            new Case("day, partly cloudy, cumulus only", SkyWeather.PartlyCloudy, layers: SkyCloudLayers.CumulusOnly),
            new Case("day, partly cloudy, drifting", SkyWeather.PartlyCloudy, drifting: true),
            new Case("night, air and stars", Weather(0f, 0f), night: true),
            new Case("night, partly cloudy", SkyWeather.PartlyCloudy, night: true),
            new Case("super cheap: day, air only", Weather(0f, 0f), quality: SkyQuality.SuperCheap),
            new Case("super cheap: day, partly cloudy", SkyWeather.PartlyCloudy, quality: SkyQuality.SuperCheap),
            new Case("super cheap: day, overcast", SkyWeather.Overcast, quality: SkyQuality.SuperCheap),
            new Case("super cheap: night, partly cloudy", SkyWeather.PartlyCloudy, night: true, quality: SkyQuality.SuperCheap),
        };
        bool _holding;
        float _moonAge;

        IEnumerator Start() {
            float seconds = Seconds();
            if (seconds <= 0f) {
                yield break;
            }
            _moonAge = _sky.MoonAgeAtYearStart;
            _sky.UseTimeOfDay = false;
            _sky.DayLengthMinutes = 0f;
            _sky.ClockSeconds = 100.0;
            if (_ground != null) {
                _ground.SetActive(false);
            }
            _holding = true;
            List<Case> cases = Cases();
            cases.RemoveAll(c => (c.Other == Other.Compared && _comparedSkybox == null) || (c.Other == Other.Flat && _flatSkybox == null));
            for (int round = 0; round < Rounds; round++) {
                foreach (Case c in cases) {
                    Show(c);
                    Debug.Log($"[SkyBench] begin {round} {c.Name}");
                    yield return new WaitForSecondsRealtime(seconds);
                    Debug.Log($"[SkyBench] end {round} {c.Name}");
                }
            }
            Debug.Log("[SkyBench] Done");
        }

        void Show(Case c) {
            if (c.Night) {
                _sky.DayOfYear = 300;
                _sky.TimeOfDay = 0f;
                // A full moon at that midnight.
                _sky.MoonAgeAtYearStart = Mathf.Repeat(SkyCalendar.SynodicMonth / 2f - 300f, SkyCalendar.SynodicMonth);
            } else {
                _sky.DayOfYear = 172;
                _sky.TimeOfDay = 15f;
                // As the scene has it, not as the night cases leave it: a moon up by day costs a fetch a pixel more.
                _sky.MoonAgeAtYearStart = _moonAge;
            }
            _sky.Weather = c.Weather;
            _sky.CloudLayers = c.Layers;
            _sky.UseSkyCache = false;
            _sky.Quality = c.Quality;
            // A drifting case lets the clock run: the sun stands still.
            _sky.UseTimeOfDay = c.Drifting;
            _sky.Evaluate();
            foreach (Camera view in Camera.allCameras) {
                view.clearFlags = c.NoSky ? CameraClearFlags.SolidColor : CameraClearFlags.Skybox;
                view.backgroundColor = Color.black;
                // A camera's own skybox goes before the scene's, which the sky keeps its own. URP takes it whenever the
                // component is there, disabled or not, and with no material draws no sky: so it is there for its case only.
                Skybox own = view.GetComponent<Skybox>();
                if (c.Other != Other.None) {
                    if (own == null) {
                        own = view.gameObject.AddComponent<Skybox>();
                    }
                    own.material = c.Other == Other.Flat ? _flatSkybox : _comparedSkybox;
                } else if (own != null) {
                    Destroy(own);
                }
            }
        }

        void OnEnable() => Application.onBeforeRender += Hold;

        void OnDisable() => Application.onBeforeRender -= Hold;

        // Turns the camera's parent so that the camera looks the same way however the head is turned. After the head's pose
        // has been applied, just before rendering.
        [UnityEngine.Scripting.Preserve]
        [BeforeRenderOrder(10000)]
        void Hold() {
            Camera view = Camera.main;
            if (!_holding || view == null) {
                return;
            }
            Transform eye = view.transform;
            Quaternion wanted = Quaternion.Euler(-_pitch, 0f, 0f);
            if (eye.parent == null) {
                eye.rotation = wanted;
            } else {
                eye.parent.rotation = wanted * Quaternion.Inverse(eye.localRotation);
            }
        }

        static float Seconds() {
            string[] arguments = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(arguments, "-skyBench");
            return i >= 0 && i + 1 < arguments.Length
                && float.TryParse(arguments[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float s) ? s : 0f;
        }
    }
}
