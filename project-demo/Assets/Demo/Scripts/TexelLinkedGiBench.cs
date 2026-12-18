using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Acurati.StarterKit;
using Acurati.StarterKit.Samples;
using Acurati.TexelLinkedGi;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;
using Sky = Acurati.DynamicSky.DynamicSky;

namespace Acurati.Demo {
    /// <summary>
    /// Measures Texel Linked Realtime GI on a headset, from the Rooms sample's own view: the GPU time of a frame, and of each
    /// of the update's dispatches by its marker, while nothing changes, a lamp flickers, the flashlight or the sun turns, or a
    /// door swings; each with the lights' realtime shadows and without. Start a development build with
    /// <c>-demoScene Rooms,_texel_linked_GI -texelLinkedGiBench</c>; <c>scripts/quest-texel-linked-gi-bench.ps1</c> does, and
    /// collects the lines. <c>-texelLinkedGiPixelBench</c> instead measures what reading the light costs per pixel, nothing
    /// changing: with contact occlusion, Reflections Follow Light or both switched off, and without GI; and hard shadows
    /// against soft. With <c>-texelLinkedGiTrace light-only/shadows</c> too, it holds that case, for the headset's own GPU
    /// profiler: one case a start, as the profiler crashed an app it attached to again and again (Quest 3, 2026-12-18).
    /// <para>In Playground 2, which it knows by its front door, the cases are what happens there: nothing, the candles flickering, the
    /// sky moving, both as in play, and the door swinging; from where the player starts and from inside the house.</para>
    /// </summary>
    sealed class TexelLinkedGiBench : MonoBehaviour {
        const string Tag = "[TexelLinkedGiBench]";
        // The GPU takes some seconds to reach its level after the scene has loaded: measured at a lower clock until then.
        const float WarmUpSeconds = 8f;

        [NoAutoStaticsCleanup] // Fixed benchmark cases shared across play sessions.
        static readonly string[] s_cases = {
            "still shadows", "still no-shadows", "gi-off shadows", "gi-off no-shadows", "lamp-flickering shadows", "lamp-flickering no-shadows",
            "flashlight-still shadows", "flashlight-still no-shadows", "flashlight-turning shadows", "flashlight-turning no-shadows",
            "door-swinging shadows", "door-swinging no-shadows", "sun-turning shadows", "sun-turning no-shadows",
        };
        [NoAutoStaticsCleanup] // Fixed benchmark cases shared across play sessions.
        static readonly string[] s_pixelCases = {
            "still shadows", "no-occlusion shadows", "no-reflection-scale shadows", "light-only shadows", "gi-off shadows", "still hard-shadows",
            "gi-off hard-shadows", "still no-shadows", "no-occlusion no-shadows", "no-reflection-scale no-shadows", "light-only no-shadows",
            "gi-off no-shadows",
        };
        [NoAutoStaticsCleanup] // Fixed benchmark cases shared across play sessions.
        static readonly string[] s_playgroundCases = {
            "gi-off start", "still start", "candles-flickering start", "sky-moving start", "played-ing start", "door-swinging start",
            "gi-off inside", "still inside", "candles-flickering inside", "sky-moving inside", "played-ing inside", "door-swinging inside",
        };
        static readonly int s_occlusionOn = Shader.PropertyToID("_TexelLinkedGiAoOn");
        static readonly int s_reflectionsFollow = Shader.PropertyToID("_TexelLinkedGiReflectionsFollowLight");
        [NoAutoStaticsCleanup] // Fixed marker names shared across play sessions.
        static readonly string[] s_markers = {
            "Update", "ClearDirect", "ClearFlux", "Draw", "Inject", "PushDown", "Direct", "AddDirect", "RoomLight", "Outgoing", "Level", "Sky", "Gather",
            "Filter", "Padding", "Probes", "Readers",
        };
        // More than any bake's pyramid has; a marker that never runs is left out of the log.
        const int MaxLevels = 16;

        sealed class Marker {
            public string Name;
            public ProfilingSampler Sampler;
            public readonly List<float> Times = new List<float>(1024);
            // A marker that did not run keeps its last time (measured on a Quest 3): one that never changes did not run.
            public int Changes;
        }

        bool _pixels;
        string _trace;
        int _originalOcclusion;
        int _originalReflections;
        Transform _eye;
        Vector3 _position;
        Quaternion _rotation;
        string _case = "still";
        TexelLinkedGiVolume _volume;
        Light _lamp;
        Light _flashlight;
        Light _sun;
        TexelLinkedGiOpening _door;
        float _lampIntensity;
        Quaternion _flashlightRotation;
        Quaternion _sunRotation;
        Quaternion _doorRotation;
        float _doorOpen;
        Transform _hinge;
        // Playground 2's.
        bool _playground;
        Sky _sky;
        float _clockSpeed;
        Light[] _candles;
        float[] _candleIntensities;
        Behaviour[] _flickers;
        Pose _startView;
        // Inside the house's north room, along its longest diagonal.
        static readonly Pose s_inside = new Pose(new Vector3(-4f, 1.7f, 0.6f), Quaternion.LookRotation(new Vector3(8f, -0.9f, 3.4f)));

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Begin() {
            if (!Debug.isDebugBuild) return;
            string[] arguments = Environment.GetCommandLineArgs();
            bool pixels = Array.IndexOf(arguments, "-texelLinkedGiPixelBench") >= 0;
            if (!pixels && Array.IndexOf(arguments, "-texelLinkedGiBench") < 0) return;
            var bench = new GameObject("Texel Linked GI Benchmark").AddComponent<TexelLinkedGiBench>();
            bench._pixels = pixels;
            int trace = Array.IndexOf(arguments, "-texelLinkedGiTrace");
            bench._trace = trace >= 0 && trace + 1 < arguments.Length ? arguments[trace + 1].Replace('/', ' ') : null;
            DontDestroyOnLoad(bench.gameObject);
        }

        IEnumerator Start() {
            float deadline = Time.realtimeSinceStartup + 45f;
            Camera view = null;
            while (_volume == null || !_volume.IsRunning || view == null || !view.stereoEnabled) {
                if (Time.realtimeSinceStartup > deadline) {
                    Debug.LogError($"{Tag} Timed out waiting for a running Texel Linked GI Volume and the XR camera.");
                    yield break;
                }
                yield return null;
                _volume = FindAnyObjectByType<TexelLinkedGiVolume>();
                view = Camera.main;
            }

            Light[] lights = FindObjectsByType<Light>(FindObjectsInactive.Include);
            _door = FindObjectsByType<TexelLinkedGiOpening>().FirstOrDefault(o => o.name == "Front Doorway, Door Half" && o.Leaf.Count > 0);
            _playground = _door != null;
            if (_playground) {
                _sky = FindAnyObjectByType<Sky>();
                _flickers = FindObjectsByType<FlameFlicker>().Where(f => f.GetComponent<Light>().isActiveAndEnabled).ToArray();
                _candles = Array.ConvertAll(_flickers, f => f.GetComponent<Light>());
                _candleIntensities = Array.ConvertAll(_candles, l => l.intensity);
                if (_sky == null || _candles.Length == 0) {
                    Debug.LogError($"{Tag} Timed out: Playground 2 has no Dynamic Sky or no candle that burns.");
                    yield break;
                }
                _clockSpeed = _sky.ClockSpeed;
                // Both would put the door back.
                foreach (Behaviour script in _door.GetComponents<DoorOpening>()) script.enabled = false;
                Door own = _door.Leaf[0].GetComponentInParent<Door>();
                own.enabled = false;
                _hinge = own.transform;
            } else if (!FindRooms(lights)) {
                yield break;
            }
            _doorRotation = _hinge.localRotation;
            _doorOpen = _door.Open;
            LightShadows[] shadows = Array.ConvertAll(lights, l => l.shadows);

            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            XRDisplaySubsystem display = displays.Find(subsystem => subsystem.running);
            // Dynamic foveation follows the GPU load, so it would even out the cases being compared.
            if (display != null) display.foveatedRenderingLevel = 0f;

            // The sample's own camera: the demo's player looks from where it stood. The flashlight, which the sample's script hands
            // to the player, stays there, so that no case depends on how the headset is held.
            Transform start = FindObjectsByType<Camera>(FindObjectsInactive.Include)
                .FirstOrDefault(c => c.GetComponentInParent<PlayerRig>(true) == null && c.gameObject.scene == _volume.gameObject.scene)?.transform;
            if (start == null && !_playground) {
                Debug.LogError($"{Tag} Timed out: the scene has no camera of its own.");
                yield break;
            }
            if (!_playground) {
                foreach (Behaviour toggle in FindObjectsByType<MonoBehaviour>().Where(b => b.GetType().Name == "FlashlightToggle")) toggle.enabled = false;
                _flashlight.transform.SetParent(start, false);
                _flashlightRotation = _flashlight.transform.localRotation;
            }
            // Playground 2 holds its player: from where it starts, at a standing person's eyes and not the headset's.
            Transform player = _playground ? view.GetComponentInParent<PlayerRig>(true).transform : null;
            _startView = _playground ? new Pose(player.position + Vector3.up * 1.65f, Quaternion.Euler(0f, player.eulerAngles.y, 0f))
                : new Pose(start.position, start.rotation);
            _position = _startView.position;
            _rotation = _startView.rotation;
            _eye = view.transform;
            Application.onBeforeRender += HoldView;

            List<Marker> markers = Markers();
            TexelLinkedGiVolume.UpdateCounts counts = _volume.Counts;
            Debug.Log($"{Tag} setup {SystemInfo.graphicsDeviceType}, {QualitySettings.names[QualitySettings.GetQualityLevel()]}, "
                + $"eye {XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight}, GPU recorder {SystemInfo.supportsGpuRecorder}, texels={counts.Texels} "
                + $"nodes={counts.Nodes} linkSlots={counts.LinkSlots} paddingPixels={counts.PaddingPixels}, lights on: "
                + string.Join(", ", lights.Where(l => l.isActiveAndEnabled).Select(l => $"{l.name} ({l.type}, {l.shadows})")));

            _originalOcclusion = Shader.GetGlobalInteger(s_occlusionOn);
            _originalReflections = Shader.GetGlobalInteger(s_reflectionsFollow);
            if (_originalOcclusion == 0 || _originalReflections == 0) {
                Debug.LogError($"{Tag} Timed out: the volume has contact occlusion or Reflections Follow Light off, so there is nothing to compare.");
                yield break;
            }
            if (_playground && _pixels) {
                Debug.LogError($"{Tag} Timed out: the cases per pixel are the Rooms sample's.");
                yield break;
            }
            string[] cases = _playground ? s_playgroundCases : _pixels ? s_pixelCases : s_cases;
            if (_trace != null) {
                if (Array.IndexOf(cases, _trace) < 0) {
                    Debug.LogError($"{Tag} Timed out: there is no case {_trace}.");
                    yield break;
                }
                string[] traced = _trace.Split(' ');
                SetCase(traced[0], lights, shadows, traced[1]);
                yield return new WaitForSecondsRealtime(WarmUpSeconds);
                yield return Settled();
                Debug.Log($"{Tag} begin 0 {_trace}");
                yield break;
            }
            yield return new WaitForSecondsRealtime(WarmUpSeconds);
            // Differences per pixel are small: more and shorter rounds, so that a drift falls on every case alike.
            int rounds = _pixels ? 6 : 2;
            float window = _pixels ? 2.5f : 4f;
            bool recordMarkers = !_pixels;

            var gpuTimes = new List<float>(1024);
            var cpuTimes = new List<float>(1024);
            for (int round = 0; round < rounds; round++) {
                for (int i = 0; i < cases.Length; i++) {
                    // Every other round runs backwards, so that a drift with time does not favour a case.
                    string label = cases[round % 2 == 0 ? i : cases.Length - 1 - i];
                    string[] parts = label.Split(' ');
                    SetCase(parts[0], lights, shadows, parts[1]);
                    yield return Settled();
                    // A case whose light never stops moving is settled at once; what is measured arrives some frames late.
                    yield return new WaitForSecondsRealtime(0.5f);

                    // First without the markers' timestamps: what the player gets.
                    gpuTimes.Clear();
                    counts = _volume.Counts;
                    int firstFrame = Time.frameCount;
                    Debug.Log($"{Tag} begin {round} {label}");
                    float end = Time.realtimeSinceStartup + window;
                    while (Time.realtimeSinceStartup < end) {
                        yield return null;
                        if (display != null && display.TryGetAppGPUTimeLastFrame(out float seconds) && seconds > 0f) gpuTimes.Add(seconds * 1000f);
                    }
                    TexelLinkedGiVolume.UpdateCounts now = _volume.Counts;
                    Debug.Log(FormattableString.Invariant(
                        $"{Tag} end {round} {label} frames={Time.frameCount - firstFrame} bounces={now.Bounces - counts.Bounces} draws={now.LightDraws - counts.LightDraws} gpuMean={(gpuTimes.Count > 0 ? gpuTimes.Average() : float.NaN):F3} gpuMedian={Percentile(gpuTimes, 0.5f):F2} gpuP95={Percentile(gpuTimes, 0.95f):F2}"));
                    if (!recordMarkers) continue;

                    foreach (Marker marker in markers) {
                        marker.Times.Clear();
                        marker.Changes = 0;
                        marker.Sampler.enableRecording = true;
                    }
                    gpuTimes.Clear();
                    cpuTimes.Clear();
                    // The GPU's times arrive some frames late.
                    yield return new WaitForSecondsRealtime(0.5f);
                    end = Time.realtimeSinceStartup + window;
                    while (Time.realtimeSinceStartup < end) {
                        yield return null;
                        foreach (Marker marker in markers) {
                            float time = marker.Sampler.gpuElapsedTime;
                            if (marker.Times.Count > 0 && marker.Times[marker.Times.Count - 1] != time) marker.Changes++;
                            marker.Times.Add(time);
                        }
                        cpuTimes.Add(markers[0].Sampler.inlineCpuElapsedTime);
                        if (display != null && display.TryGetAppGPUTimeLastFrame(out float seconds) && seconds > 0f) gpuTimes.Add(seconds * 1000f);
                    }
                    foreach (Marker marker in markers) marker.Sampler.enableRecording = false;
                    Debug.Log(FormattableString.Invariant(
                        $"{Tag} marked {round} {label} gpuMedian={Percentile(gpuTimes, 0.5f):F2} recordCpuMedian={Percentile(cpuTimes, 0.5f):F3}"));
                    foreach (Marker marker in markers) {
                        if (marker.Changes == 0) continue;
                        Debug.Log(FormattableString.Invariant(
                            $"{Tag} marker {round} {label} name={marker.Name.Replace(' ', '_')} median={Percentile(marker.Times, 0.5f):F4} p95={Percentile(marker.Times, 0.95f):F4} changes={marker.Changes} of={marker.Times.Count}"));
                    }
                }
            }
            Debug.Log($"{Tag} Done");
        }

        // The Rooms sample's lights and door; false, and said, where one is missing.
        bool FindRooms(Light[] lights) {
            _flashlight = lights.FirstOrDefault(l => l.name == "Flashlight");
            _lamp = lights.FirstOrDefault(l => l.name == "Lamp");
            _sun = lights.FirstOrDefault(l => l.type == LightType.Directional);
            _door = FindObjectsByType<TexelLinkedGiOpening>().FirstOrDefault(o => o.name == "Door Switch 6-7" && o.Leaf.Count > 0);
            if (_flashlight == null || _lamp == null || _sun == null || _door == null) {
                Debug.LogError($"{Tag} Timed out: the scene lacks the Rooms sample's Flashlight, Lamp, Sun or Door Switch 6-7.");
                return false;
            }
            // The door's leaf hangs under its hinge, which the sample's own script turns every frame.
            Transform hinge = _door.Leaf[0].transform;
            Behaviour script = null;
            while (hinge != null && (script = DoorScript(hinge)) == null) hinge = hinge.parent;
            if (script == null) {
                Debug.LogError($"{Tag} Timed out: the door {_door.name} has no hinge with a RoomsDoor.");
                return false;
            }
            script.enabled = false;
            _hinge = hinge;
            _lampIntensity = _lamp.intensity;
            _sunRotation = _sun.transform.rotation;
            return true;
        }

        // Not GetComponent("RoomsDoor"): three packages' samples have a class of that name, and a player then finds none.
        static Behaviour DoorScript(Transform on) => on.GetComponents<MonoBehaviour>().FirstOrDefault(b => b != null && b.GetType().Name == "RoomsDoor");

        static List<Marker> Markers() {
            var names = new List<string>();
            foreach (string name in s_markers) {
                if (name == "Level" || name == "PushDown") {
                    for (int level = 1; level <= MaxLevels; level++) names.Add($"TexelLinkedGi.{name} {level}");
                } else {
                    names.Add($"TexelLinkedGi.{name}");
                }
            }
            // URP's shadow map passes.
            names.Add("Draw Main Light Shadowmap");
            names.Add("Draw Additional Lights Shadowmap");
            return names.ConvertAll(name => new Marker { Name = name, Sampler = new ProfilingSampler(name) });
        }

        // Until the bounces stop, for a case in which nothing changes; one that keeps changing is not waited for.
        IEnumerator Settled() {
            if (_case.EndsWith("ing", StringComparison.Ordinal)) yield break;
            float deadline = Time.realtimeSinceStartup + 10f;
            int bounces = -1;
            // The lights are searched for every 30 updates, so a quiet stretch has to be longer than that.
            for (int quiet = 0; quiet < 40; quiet++) {
                int now = _volume.Counts.Bounces;
                if (now != bounces) quiet = 0;
                bounces = now;
                if (Time.realtimeSinceStartup > deadline) {
                    Debug.LogError($"{Tag} The light did not settle in {_case}.");
                    yield break;
                }
                yield return null;
            }
        }

        void SetCase(string name, Light[] lights, LightShadows[] shadows, string shadowing) {
            _case = name;
            for (int i = 0; i < lights.Length; i++) {
                if (lights[i] == null) continue;
                lights[i].shadows = shadows[i] == LightShadows.None || shadowing == "no-shadows" ? LightShadows.None
                    : shadowing == "hard-shadows" ? LightShadows.Hard : shadows[i];
            }
            // By the keyword and not the volume, which would load its data and settle its light again; nothing is dispatched
            // meanwhile, as nothing changes.
            Shader.SetKeyword(GlobalKeyword.Create(TexelLinkedGiVolume.Keyword), name != "gi-off");
            Shader.SetGlobalInteger(s_occlusionOn, name is "no-occlusion" or "light-only" ? 0 : _originalOcclusion);
            Shader.SetGlobalInteger(s_reflectionsFollow, name is "no-reflection-scale" or "light-only" ? 0 : _originalReflections);
            _hinge.localRotation = _doorRotation;
            _door.Open = _doorOpen;
            if (_playground) {
                Pose view = shadowing == "inside" ? s_inside : _startView;
                _position = view.position;
                _rotation = view.rotation;
                bool played = name == "played-ing";
                _sky.ClockSpeed = played || name == "sky-moving" ? _clockSpeed : 0f;
                for (int i = 0; i < _candles.Length; i++) {
                    _candles[i].intensity = _candleIntensities[i];
                    _flickers[i].enabled = played || name == "candles-flickering";
                }
                return;
            }
            _flashlight.enabled = name.StartsWith("flashlight", StringComparison.Ordinal);
            _lamp.intensity = _lampIntensity;
            _flashlight.transform.localRotation = _flashlightRotation;
            _sun.transform.rotation = _sunRotation;
        }

        // Each moves enough every frame for the GI to follow it every frame (TexelLinkedGiLights' thresholds).
        void Update() {
            float swing = Mathf.PingPong(Time.frameCount, 60) / 60f;
            switch (_case) {
                case "lamp-flickering":
                    _lamp.intensity = _lampIntensity * (Time.frameCount % 2 == 0 ? 1f : 0.95f);
                    break;
                case "flashlight-turning":
                    _flashlight.transform.localRotation = _flashlightRotation * Quaternion.Euler(0f, Mathf.Lerp(-30f, 30f, swing), 0f);
                    break;
                case "door-swinging":
                    _door.Open = swing;
                    _hinge.localRotation = (_playground ? _doorRotation : Quaternion.identity) * Quaternion.Euler(0f, 90f * swing, 0f);
                    break;
                case "sun-turning":
                    _sun.transform.rotation = Quaternion.Euler(0f, Mathf.Lerp(-25f, 25f, swing), 0f) * _sunRotation;
                    break;
            }
        }

        static float Percentile(List<float> values, float share) {
            if (values.Count == 0) return float.NaN;
            var sorted = new List<float>(values);
            sorted.Sort();
            return sorted[Mathf.Clamp(Mathf.CeilToInt(sorted.Count * share) - 1, 0, sorted.Count - 1)];
        }

        void OnDestroy() => Application.onBeforeRender -= HoldView;

        [UnityEngine.Scripting.Preserve]
        [BeforeRenderOrder(10000)]
        void HoldView() {
            if (_eye == null) return;
            Transform parent = _eye.parent;
            parent.rotation = _rotation * Quaternion.Inverse(_eye.localRotation);
            parent.position += _position - _eye.position;
        }
    }
}
