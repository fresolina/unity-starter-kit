using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.DynamicSky.Samples {
    /// <summary>
    /// What the sky costs on a device, headsets included: shows a list of cases in turn, some rounds of them, and logs when
    /// each begins and ends ("[SkyBench]"), for a script that reads the device's GPU time in between
    /// (scripts/quest-sky-bench.ps1). The first case draws no sky: what the others cost is their difference to it. Every sky
    /// is measured with each of the settings that change its cost: the full sky, one cloud layer, the sky cache and the Super
    /// Cheap quality. The view is held on the upper half of the sky, however the headset is turned (towards the sun at sunset),
    /// and time stands still, but for the cases with drifting clouds. Before the rounds, every case is shown once and logged
    /// as "look", for a screenshot: a time means nothing if the picture is wrong.
    /// It runs when the player is started with <c>-skyBench &lt;seconds a case&gt;</c>. <c>-skyLooksOnly</c> stops after the
    /// looks, <c>-skyOnly &lt;text&gt;</c> keeps the cases with the text in their name, and <c>-skySunset &lt;degrees&gt;</c>
    /// moves the sunset's sun.
    /// </summary>
    public sealed class SkyBench : MonoBehaviour {
        const int Rounds = 3;
        // Long enough for a script to see the log's line and take its screenshot.
        const float LookSeconds = 8f;
        // The sunset's sun, in degrees of elevation: low enough for stars above, with the glow still over the horizon.
        const float DefaultSunsetElevation = -11f;
        const int SunsetDay = 80;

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

        enum Hour { Day, Sunset, Night }

        enum Setting { Full, CumulusOnly, Cached, SuperCheap }

        readonly struct Case {
            public readonly string Name;
            public readonly Hour Hour;
            public readonly bool NoSky, Drifting;
            public readonly Other Other;
            public readonly SkyWeather Weather;
            public readonly Setting Setting;

            public Case(string name, SkyWeather weather, Hour hour = Hour.Day, Setting setting = Setting.Full, bool noSky = false,
                bool drifting = false, Other other = Other.None) {
                Name = name;
                Weather = weather;
                Hour = hour;
                Setting = setting;
                NoSky = noSky;
                Drifting = drifting;
                Other = other;
            }
        }

        static SkyWeather Weather(float coverage, float cirrus) {
            SkyWeather w = SkyWeather.PartlyCloudy;
            w.CloudCoverage = coverage;
            w.Cirrus = cirrus;
            return w;
        }

        static string NameOf(Setting setting) => setting switch {
            Setting.CumulusOnly => "cumulus only",
            Setting.Cached => "sky cache",
            Setting.SuperCheap => "super cheap",
            _ => "full",
        };

        static List<Case> Cases() {
            var cases = new List<Case> {
                new Case("no sky", Weather(0f, 0f), noSky: true),
                new Case("flat colour skybox", Weather(0f, 0f), other: Other.Flat),
                new Case("the compared skybox", Weather(0f, 0f), other: Other.Compared),
                new Case("day, cloud code with hardly a cloud", Weather(0.02f, 0f)),
                new Case("day, partly cloudy, drifting, full", SkyWeather.PartlyCloudy, drifting: true),
                new Case("day, partly cloudy, drifting, sky cache", SkyWeather.PartlyCloudy, setting: Setting.Cached, drifting: true),
            };
            var skies = new (string Name, Hour Hour, SkyWeather Weather, bool Clouds)[] {
                ("day, air only", Hour.Day, Weather(0f, 0f), false),
                ("day, partly cloudy", Hour.Day, SkyWeather.PartlyCloudy, true),
                ("day, overcast", Hour.Day, SkyWeather.Overcast, true),
                ("sunset, air and stars", Hour.Sunset, Weather(0f, 0f), false),
                ("sunset, partly cloudy", Hour.Sunset, SkyWeather.PartlyCloudy, true),
                ("night, air and stars", Hour.Night, Weather(0f, 0f), false),
                ("night, partly cloudy", Hour.Night, SkyWeather.PartlyCloudy, true),
            };
            foreach (var sky in skies) {
                foreach (Setting setting in (Setting[])Enum.GetValues(typeof(Setting))) {
                    // Without clouds there is no layer to leave out.
                    if (setting != Setting.CumulusOnly || sky.Clouds) {
                        cases.Add(new Case($"{sky.Name}, {NameOf(setting)}", sky.Weather, sky.Hour, setting));
                    }
                }
            }
            return cases;
        }

        bool _holding;
        float _moonAge, _yaw, _sunsetElevation;

        IEnumerator Start() {
            float seconds = Number("-skyBench", 0f);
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
            _sunsetElevation = Number("-skySunset", DefaultSunsetElevation);
            List<Case> cases = Cases();
            string only = Argument("-skyOnly")?.Replace('_', ' ');
            if (only != null) {
                cases.RemoveAll(c => !c.Name.Contains(only));
            }
            cases.RemoveAll(c => (c.Other == Other.Compared && _comparedSkybox == null) || (c.Other == Other.Flat && _flatSkybox == null));
            foreach (Case c in cases) {
                yield return Present(c);
                Debug.Log($"[SkyBench] look {c.Name}");
                yield return new WaitForSecondsRealtime(LookSeconds);
                // What the view was exposed by: a picture too dark or too bright is told apart by it.
                Debug.Log($"[SkyBench] seen {c.Name}: sun {SkyCalendar.Elevation(_sky.Bodies.SunDirection):F2} degrees at {_sky.TimeOfDay:F3} h, " +
                    $"ambient from above {_sky.AmbientUp.r:G3} {_sky.AmbientUp.g:G3} {_sky.AmbientUp.b:G3} nits, {_sky.AmbientRenders} probes");
            }
            int rounds = Array.IndexOf(Environment.GetCommandLineArgs(), "-skyLooksOnly") >= 0 ? 0 : Rounds;
            for (int round = 0; round < rounds; round++) {
                foreach (Case c in cases) {
                    yield return Present(c);
                    Debug.Log($"[SkyBench] begin {round} {c.Name}");
                    yield return new WaitForSecondsRealtime(seconds);
                    Debug.Log($"[SkyBench] end {round} {c.Name}");
                }
            }
            Debug.Log("[SkyBench] Done");
        }

        // Shows a case with the ambient light, which the view is exposed by, settled to it. Left to itself, a sky that stands
        // still gets one probe after a jump, drawn with the ground still lit as in the case before: a day's ground left a deep
        // twilight exposed a hundred times too dark.
        IEnumerator Present(Case c) {
            Show(c);
            // The probe that showing asked for has to be in, or it would arrive after the ones below and replace them.
            // By time and by frames: one slow frame, as when the scene loads, is longer than the time alone.
            yield return new WaitForSecondsRealtime(0.5f);
            for (int frame = 0; frame < 30; frame++) {
                yield return null;
            }
            // Each draws the probe twice, each time with the ground lit by the one before.
            _sky.UpdateAmbientNow();
            _sky.UpdateAmbientNow();
        }

        void Show(Case c) {
            _yaw = 0f;
            switch (c.Hour) {
                case Hour.Night:
                    _sky.DayOfYear = 300;
                    _sky.TimeOfDay = 0f;
                    // A full moon at that midnight.
                    _sky.MoonAgeAtYearStart = Mathf.Repeat(SkyCalendar.SynodicMonth / 2f - 300f, SkyCalendar.SynodicMonth);
                    break;
                case Hour.Sunset:
                    _sky.DayOfYear = SunsetDay;
                    // A new moon, down with the sun: the stars have the upper sky to themselves.
                    _sky.MoonAgeAtYearStart = Mathf.Repeat(-SunsetDay, SkyCalendar.SynodicMonth);
                    _sky.TimeOfDay = SunsetHour(out _yaw);
                    break;
                default:
                    _sky.DayOfYear = 172;
                    _sky.TimeOfDay = 15f;
                    // As the scene has it, not as the other cases leave it: a moon up by day costs a fetch a pixel more.
                    _sky.MoonAgeAtYearStart = _moonAge;
                    break;
            }
            _sky.Weather = c.Weather;
            _sky.CloudLayers = c.Setting == Setting.CumulusOnly ? SkyCloudLayers.CumulusOnly : SkyCloudLayers.Both;
            _sky.UseSkyCache = c.Setting == Setting.Cached;
            _sky.Quality = c.Setting == Setting.SuperCheap ? SkyQuality.SuperCheap : SkyQuality.Full;
            // A drifting case lets the clock run: the sun stands still.
            _sky.UseTimeOfDay = c.Drifting;
            _sky.Evaluate();
            // A new sky's cache whole, not a tile a frame into the case's time.
            _sky.UpdateCachesNow();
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

        // The evening hour of the sunset's day at which the sun is at the sunset's elevation, and the compass bearing it is at then.
        float SunsetHour(out float azimuth) {
            float noon = 12f, midnight = 24f;
            for (int i = 0; i < 20; i++) {
                float hour = (noon + midnight) / 2f;
                if (SkyCalendar.Elevation(SunAt(hour)) > _sunsetElevation) {
                    noon = hour;
                } else {
                    midnight = hour;
                }
            }
            azimuth = SkyCalendar.Azimuth(SunAt(noon));
            return noon;
        }

        Vector3 SunAt(float hour) => SkyCalendar.Compute(SunsetDay, hour, _sky.Latitude, 0f).SunDirection;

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
            Quaternion wanted = Quaternion.Euler(-_pitch, _yaw, 0f);
            if (eye.parent == null) {
                eye.rotation = wanted;
            } else {
                eye.parent.rotation = wanted * Quaternion.Inverse(eye.localRotation);
            }
        }

        static string Argument(string name) {
            string[] arguments = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(arguments, name);
            return i >= 0 && i + 1 < arguments.Length ? arguments[i + 1] : null;
        }

        static float Number(string name, float fallback) =>
            float.TryParse(Argument(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value)
                ? value : fallback;
    }
}
