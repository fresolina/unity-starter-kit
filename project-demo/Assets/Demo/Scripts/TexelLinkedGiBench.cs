using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Acurati.BakedGi;
using Acurati.ProceduralMaterials;
using Acurati.StarterKit;
using Acurati.StarterKit.Samples;
using Acurati.TexelLinkedGi;
using Acurati.TracedGi;
using Unity.Profiling;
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
    /// sky moving, both as in play, and the door swinging; from where the player starts and from inside the house. There it measures
    /// Baked GI too, the same cases, where a copy of the scene is lit by it (<c>scripts/GiComparisonScene.cs</c>), and Traced Surface GI, which is
    /// measured in its own Rooms sample as well, for its doors: the copy's do not change its light.</para>
    /// <para>In the Editor's Play mode it measures on the PC, without a headset's frame times: the update's markers and the pass that draws
    /// the opaque surfaces (<c>GiComparisonScene.Play</c> and <c>Measure</c>).</para>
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
            "cabin-door-swinging start",
            "gi-off inside", "still inside", "candles-flickering inside", "sky-moving inside", "played-ing inside", "door-swinging inside",
            "cabin-door-swinging inside",
        };
        // A flashlight from where the view is, for what follows it.
        [NoAutoStaticsCleanup] // Fixed benchmark cases shared across play sessions.
        static readonly string[] s_flashlightCases = { "flashlight-turning start", "flashlight-turning inside" };
        // What a door's swing costs Texel Linked GI without the cabin's candle, whose Indirect Multiplier is then 0, and with all of the
        // geometry drawn from every light.
        [NoAutoStaticsCleanup] // Fixed benchmark cases shared across play sessions.
        static readonly string[] s_doorCases = {
            "cabin-door-no-candle start", "cabin-door-whole-mesh start", "door-whole-mesh start",
            "cabin-door-no-candle inside", "cabin-door-whole-mesh inside", "door-whole-mesh inside",
        };
        [NoAutoStaticsCleanup] // Fixed benchmark cases shared across play sessions.
        static readonly string[] s_playgroundPixelCases = {
            "gi-off start", "light-only start", "no-occlusion start", "no-reflection-scale start", "still start",
            "gi-off inside", "light-only inside", "no-occlusion inside", "no-reflection-scale inside", "still inside",
        };
        // What only Baked GI reads: its shadow masks, and the bounce of the lights it did not bake.
        [NoAutoStaticsCleanup] // Fixed benchmark cases shared across play sessions.
        static readonly string[] s_bakedPixelCases = { "no-masks start", "no-fill start", "no-masks inside", "no-fill inside" };
        static readonly int s_masksOn = Shader.PropertyToID("_BakedGiMaskOn");
        static readonly int s_fillOn = Shader.PropertyToID("_BakedGiFillOn");
        // The main thread's markers.
        [NoAutoStaticsCleanup] // Fixed marker names shared across play sessions.
        static readonly string[] s_cpuMarkers = {
            "Texel Linked GI Update", "Texel Linked GI Find Lights", "Texel Linked GI Find Doors", "Texel Linked GI Find Readers",
            "Texel Linked GI Rooms In View", "Texel Linked GI Record",
        };
        [NoAutoStaticsCleanup] // Fixed marker names shared across play sessions.
        static readonly string[] s_bakedCpuMarkers = {
            "Baked GI Update", "Baked GI Compose", "Baked GI Compose Probes", "Baked GI Masks Compose", "Baked GI Find Readers", "Baked GI Fill",
            "Baked GI Sort Shadow Casters", "Baked GI Number Lamps", "Baked GI Lamp Numbers",
        };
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
        int _originalMasks;
        int _occlusionOn;
        int _reflectionsFollow;
        // Instead of _volume, where the scene is lit by Baked GI.
        BakedGiVolume _baked;
        TracedGiVolume _traced;
        // Its updates so far, as a frame without work dispatches nothing, and the last one's frame.
        int _tracedUpdates;
        int _tracedFrame = -1;
        // The door of Traced Surface GI's Rooms sample: its own script swings it and tells the volume, at each end of a swing.
        Behaviour _tracedDoor;
        System.Reflection.FieldInfo _tracedDoorOpen;
        // Playground 2's cabin door, whose light both follow: the front door has no Baked GI Switch.
        Transform _cabinHinge;
        Quaternion _cabinRotation;
        TexelLinkedGiOpening _cabinDoor;
        BakedGiSwitch _cabinSwitch;
        float _cabinOpen;
        float _cabinSwitchOpen;
        Transform _eye;
        Vector3 _position;
        Quaternion _rotation;
        string _case = "still";
        RenderTexture[] _busy;
        int _busyFrame = -1;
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
        Light _cabinCandle;
        float _cabinCandleBounce;
        // Whether every light draws all of the geometry: the runtime's own switch for comparing, reached past its access.
        Action<bool> _wholeMesh;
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
            while ((_volume == null || !_volume.IsRunning) && (_baked == null || !_baked.IsLoaded) && (_traced == null || !_traced.IsRunning) || view == null || !view.stereoEnabled && !Application.isEditor) {
                if (Time.realtimeSinceStartup > deadline) {
                    Debug.LogError($"{Tag} Timed out waiting for a running Texel Linked GI, Baked GI or Traced GI Volume and the XR camera.");
                    yield break;
                }
                yield return null;
                _volume = FindAnyObjectByType<TexelLinkedGiVolume>();
                _baked = _volume == null ? FindAnyObjectByType<BakedGiVolume>() : null;
                _traced = _volume == null && _baked == null ? FindAnyObjectByType<TracedGiVolume>() : null;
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
                foreach (RoomDoorLight light in FindObjectsByType<RoomDoorLight>()) {
                    DoorOpening opening = FindObjectsByType<DoorOpening>().FirstOrDefault(o => o.Door != null && o.Door == light.Door);
                    if (opening == null || light.Door == own) continue;
                    light.enabled = opening.enabled = light.Door.enabled = false;
                    _cabinHinge = light.Door.transform;
                    _cabinDoor = opening.GetComponent<TexelLinkedGiOpening>();
                    _cabinSwitch = light.GetComponent<BakedGiSwitch>();
                    break;
                }
                if (_cabinHinge == null) {
                    Debug.LogError($"{Tag} Timed out: no door has both a Baked GI Switch and a Texel Linked GI Opening that follow it.");
                    yield break;
                }
                _cabinRotation = _cabinHinge.localRotation;
                _cabinOpen = _cabinDoor.Open;
                _cabinSwitchOpen = _cabinSwitch.Open;
                _cabinCandle = _candles.OrderBy(c => (c.transform.position - _cabinHinge.position).sqrMagnitude).First();
                _cabinCandleBounce = _cabinCandle.bounceIntensity;
                if (_volume != null && !FindWholeMesh()) {
                    Debug.LogError($"{Tag} Timed out: the volume has no light to draw, or its runtime no WholeMesh.");
                    yield break;
                }
            } else if (_baked != null) {
                Debug.LogError($"{Tag} Timed out: Baked GI is measured in Playground 2 only.");
                yield break;
            } else if (!FindRooms(lights)) {
                yield break;
            }
            if (_hinge != null) _doorRotation = _hinge.localRotation;
            if (_door != null) _doorOpen = _door.Open;
            if (_flashlight == null) {
                // As the Rooms sample of Texel Linked GI has it.
                _flashlight = new GameObject("Bench Flashlight").AddComponent<Light>();
                _flashlight.type = LightType.Spot;
                _flashlight.intensity = 9f;
                _flashlight.range = 10f;
                _flashlight.spotAngle = 50f;
                _flashlight.innerSpotAngle = 30f;
                _flashlight.shadows = LightShadows.None;
                _flashlight.enabled = false;
            }
            LightShadows[] shadows = Array.ConvertAll(lights, l => l.shadows);

            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            XRDisplaySubsystem display = displays.Find(subsystem => subsystem.running);
            // Dynamic foveation follows the GPU load, so it would even out the cases being compared.
            if (display != null) display.foveatedRenderingLevel = 0f;

            // The sample's own camera: the demo's player looks from where it stood. The flashlight, which the sample's script hands
            // to the player, stays there, so that no case depends on how the headset is held.
            Transform start = FindObjectsByType<Camera>(FindObjectsInactive.Include)
                .FirstOrDefault(c => c.GetComponentInParent<PlayerRig>(true) == null && c.gameObject.scene == (_door != null ? _door.gameObject : _traced.gameObject).scene)?.transform;
            if (start == null && !_playground) {
                Debug.LogError($"{Tag} Timed out: the scene has no camera of its own.");
                yield break;
            }
            if (!_playground) {
                foreach (Behaviour toggle in FindObjectsByType<MonoBehaviour>().Where(b => b.GetType().Name == "FlashlightToggle")) toggle.enabled = false;
                _flashlight.transform.SetParent(start, false);
            }
            _flashlightRotation = _flashlight.transform.localRotation;
            // Playground 2 holds its player: from where it starts, at a standing person's eyes and not the headset's.
            Transform player = _playground ? view.GetComponentInParent<PlayerRig>(true).transform : null;
            _startView = _playground ? new Pose(player.position + Vector3.up * 1.65f, Quaternion.Euler(0f, player.eulerAngles.y, 0f))
                : new Pose(start.position, start.rotation);
            _position = _startView.position;
            _rotation = _startView.rotation;
            _eye = view.transform;
            Application.onBeforeRender += HoldView;

            List<Marker> markers = Markers();
            string[] cpuNames = _baked != null ? s_bakedCpuMarkers : _traced != null ? new[] { "Traced Surface GI.Record" } : s_cpuMarkers;
            var cpuMarkers = Array.ConvertAll(cpuNames, name => new Marker { Name = "CPU " + name });
            (int Work, long Drawn) counts = Counts();
            string solution = _baked != null ? $"Baked GI, receivers={_baked.Receivers.Count}"
                : _traced != null ? $"Traced Surface GI, finest texel={_traced.TexelSize} raysPerTexel={_traced.RaysPerTexel} probesPerFrame={_traced.ProbesPerFrame} bake='{_traced.BakeStatus}'"
                : $"Texel Linked GI, texels={_volume.Counts.Texels} nodes={_volume.Counts.Nodes} linkSlots={_volume.Counts.LinkSlots} paddingPixels={_volume.Counts.PaddingPixels}";
            Debug.Log($"{Tag} setup {SystemInfo.graphicsDeviceType}, {QualitySettings.names[QualitySettings.GetQualityLevel()]}, "
                + $"eye {XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight}, GPU recorder {SystemInfo.supportsGpuRecorder}, {solution}, lights on: "
                + string.Join(", ", lights.Where(l => l.isActiveAndEnabled).Select(l => $"{l.name} ({l.type}, {l.shadows})")));

            // The surfaces are drawn per pixel until their textures are done, at several times the cost.
            while (ProceduralTextureCache.Unfinished > 0 && Time.realtimeSinceStartup < deadline + 60f) yield return null;
            yield return new WaitForSecondsRealtime(1f);
            Debug.Log($"{Tag} surfaces cached={ProceduralTextureCache.CacheTextures} unfinished={ProceduralTextureCache.Unfinished}: "
                + string.Join(", ", FindObjectsByType<MeshRenderer>().Where(m => m.enabled).SelectMany(m => m.sharedMaterials).Where(m => m != null)
                    .GroupBy(m => m.shader.name).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} x{g.Count()}")));

            if (Application.isEditor) RenderPipelineManager.endContextRendering += KeepBusy;
            string prefix = _baked != null ? "_BakedGi" : _traced != null ? "_TracedGi" : "_TexelLinkedGi";
            _occlusionOn = Shader.PropertyToID(prefix + "AoOn");
            _reflectionsFollow = Shader.PropertyToID(prefix + "ReflectionsFollowLight");
            _originalOcclusion = Shader.GetGlobalInteger(_occlusionOn);
            _originalReflections = Shader.GetGlobalInteger(_reflectionsFollow);
            _originalMasks = Shader.GetGlobalInteger(s_masksOn);
            if (_originalOcclusion == 0 || _originalReflections == 0) {
                Debug.LogError($"{Tag} Timed out: the volume has contact occlusion or Reflections Follow Light off, so there is nothing to compare.");
                yield break;
            }
            // Traced Surface GI's volume in Playground 2 follows no door.
            string[] cases = !_playground ? _pixels ? s_pixelCases : s_cases
                : !_pixels ? _baked != null ? s_playgroundCases : _traced != null ? s_playgroundCases.Where(c => !c.Contains("door")).Concat(s_flashlightCases).ToArray()
                    : s_playgroundCases.Concat(s_flashlightCases).Concat(Application.isEditor ? Array.Empty<string>() : s_doorCases).ToArray() : _baked != null ? s_playgroundPixelCases.Concat(s_bakedPixelCases).ToArray() : s_playgroundPixelCases;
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
            float window = _pixels ? 2.5f : Application.isEditor ? 2f : 4f;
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
                    counts = Counts();
                    int firstFrame = Time.frameCount;
                    Debug.Log($"{Tag} begin {round} {label}");
                    float end = Time.realtimeSinceStartup + window;
                    while (Time.realtimeSinceStartup < end) {
                        yield return null;
                        if (display != null && display.TryGetAppGPUTimeLastFrame(out float seconds) && seconds > 0f) gpuTimes.Add(seconds * 1000f);
                    }
                    (int Work, long Drawn) now = Counts();
                    Debug.Log(FormattableString.Invariant(
                        $"{Tag} end {round} {label} frames={Time.frameCount - firstFrame} bounces={now.Work - counts.Work} draws={now.Drawn - counts.Drawn} gpuMean={(gpuTimes.Count > 0 ? gpuTimes.Average() : float.NaN):F3} gpuMedian={Percentile(gpuTimes, 0.5f):F2} gpuP95={Percentile(gpuTimes, 0.95f):F2}"));
                    if (!recordMarkers) continue;

                    foreach (Marker marker in markers) {
                        marker.Times.Clear();
                        marker.Changes = 0;
                        marker.Sampler.enableRecording = true;
                    }
                    ProfilerRecorder[] recorders = Array.ConvertAll(cpuNames, name => ProfilerRecorder.StartNew(ProfilerCategory.Scripts, name));
                    foreach (Marker marker in cpuMarkers) marker.Times.Clear();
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
                        for (int m = 0; m < recorders.Length; m++) cpuMarkers[m].Times.Add(recorders[m].LastValue * 1e-6f);
                        if (display != null && display.TryGetAppGPUTimeLastFrame(out float seconds) && seconds > 0f) gpuTimes.Add(seconds * 1000f);
                    }
                    foreach (Marker marker in markers) marker.Sampler.enableRecording = false;
                    foreach (ProfilerRecorder recorder in recorders) recorder.Dispose();
                    // All of them, also one that is always 0: that it does not run is a result too.
                    foreach (Marker marker in cpuMarkers) marker.Changes = marker.Times.Count;
                    Debug.Log(FormattableString.Invariant(
                        $"{Tag} marked {round} {label} gpuMedian={Percentile(gpuTimes, 0.5f):F2} recordCpuMedian={Percentile(cpuTimes, 0.5f):F3}"));
                    foreach (Marker marker in markers.Concat(cpuMarkers)) {
                        if (marker.Changes == 0) continue;
                        Debug.Log(FormattableString.Invariant(
                            $"{Tag} marker {round} {label} name={marker.Name.Replace(' ', '_')} median={Percentile(marker.Times, 0.5f):F4} p95={Percentile(marker.Times, 0.95f):F4} changes={marker.Changes} of={marker.Times.Count}"));
                    }
                }
            }
            Debug.Log($"{Tag} Done");
        }

        bool FindWholeMesh() {
            const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            object runtime = typeof(TexelLinkedGiVolume).GetField("_runtime", Any)?.GetValue(_volume);
            System.Reflection.FieldInfo whole = runtime?.GetType().GetField("WholeMesh", Any);
            if (whole != null) _wholeMesh = on => whole.SetValue(runtime, on);
            return whole != null;
        }

        // The Rooms sample's lights and door; false, and said, where one is missing.
        bool FindRooms(Light[] lights) {
            _flashlight = lights.FirstOrDefault(l => l.name == "Flashlight");
            _lamp = lights.FirstOrDefault(l => l.name == "Lamp");
            _sun = lights.FirstOrDefault(l => l.type == LightType.Directional);
            if (_traced != null) return FindTracedRooms();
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

        // Traced Surface GI's Rooms sample: the same door between Rooms 6 and 7, swung by the sample's own script.
        bool FindTracedRooms() {
            GameObject hinge = GameObject.Find("Door Room 6-7");
            _tracedDoor = hinge != null ? DoorScript(hinge.transform) : null;
            _tracedDoorOpen = _tracedDoor?.GetType().GetField("_open", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (_lamp == null || _sun == null || _tracedDoorOpen == null) {
                Debug.LogError($"{Tag} Timed out: the scene lacks the Rooms sample's Lamp, Sun or Door Room 6-7.");
                return false;
            }
            _lampIntensity = _lamp.intensity;
            _sunRotation = _sun.transform.rotation;
            return true;
        }

        // Not GetComponent("RoomsDoor"): three packages' samples have a class of that name, and a player then finds none.
        static Behaviour DoorScript(Transform on) => on.GetComponents<MonoBehaviour>().FirstOrDefault(b => b != null && b.GetType().Name == "RoomsDoor");

        // The bounces and the lights drawn so far; for Baked GI its composes and the blocks of 4 x 4 pixels they wrote.
        (int, long) Counts() => _traced != null ? (_tracedUpdates, 0) : _baked != null ? (_baked.Counts.Composes, _baked.Counts.Blocks) : (_volume.Counts.Bounces, _volume.Counts.LightDraws);

        List<Marker> Markers() {
            var names = new List<string>();
            if (_baked != null) names.AddRange(new[] { "Baked GI Compose", "Baked GI Compose Masks" });
            if (_traced != null) names.AddRange(TracedGiProfiling.Stages.Prepend(TracedGiProfiling.Update).Select(s => s.name));
            foreach (string name in _baked != null || _traced != null ? Array.Empty<string>() : s_markers) {
                if (name == "Level" || name == "PushDown") {
                    for (int level = 1; level <= MaxLevels; level++) names.Add($"TexelLinkedGi.{name} {level}");
                } else {
                    names.Add($"TexelLinkedGi.{name}");
                }
            }
            // The surfaces, with what reading the light costs: a headset tells its whole frame instead.
            if (Application.isEditor) names.Add("DrawOpaqueObjects");
            // URP's shadow map passes.
            names.Add("Draw Main Light Shadowmap");
            names.Add("Draw Additional Lights Shadowmap");
            return names.ConvertAll(name => new Marker { Name = name, Sampler = new ProfilingSampler(name) });
        }

        // Until the bounces stop, for a case in which nothing changes; one that keeps changing is not waited for.
        IEnumerator Settled() {
            if (_case.EndsWith("ing", StringComparison.Ordinal) || Array.Exists(s_doorCases, c => c.StartsWith(_case + " ", StringComparison.Ordinal))) yield break;
            // Traced Surface GI needs a while: a lamp that is not baked is solved anew.
            float deadline = Time.realtimeSinceStartup + (_traced != null ? 60f : 10f);
            int bounces = -1;
            // The lights are searched for every 30 updates, so a quiet stretch has to be longer than that.
            for (int quiet = 0; quiet < 40; quiet++) {
                int now = Counts().Item1;
                if (now != bounces) quiet = 0;
                bounces = now;
                if (Time.realtimeSinceStartup > deadline) {
                    Debug.LogError($"{Tag} The light did not settle in {_case}.");
                    yield break;
                }
                yield return null;
            }
        }

        string Keyword => _baked != null ? BakedGiVolume.Keyword : _traced != null ? TracedGiVolume.Keyword : TexelLinkedGiVolume.Keyword;

        void SetCase(string name, Light[] lights, LightShadows[] shadows, string shadowing) {
            _case = name;
            for (int i = 0; i < lights.Length; i++) {
                if (lights[i] == null) continue;
                lights[i].shadows = shadows[i] == LightShadows.None || shadowing == "no-shadows" ? LightShadows.None
                    : shadowing == "hard-shadows" ? LightShadows.Hard : shadows[i];
            }
            // By the keyword and not the volume, which would load its data and settle its light again; nothing is dispatched
            // meanwhile, as nothing changes.
            Shader.SetKeyword(GlobalKeyword.Create(Keyword), name != "gi-off");
            Shader.SetGlobalInteger(_occlusionOn, name is "no-occlusion" or "light-only" ? 0 : _originalOcclusion);
            Shader.SetGlobalInteger(_reflectionsFollow, name is "no-reflection-scale" or "light-only" ? 0 : _originalReflections);
            if (_hinge != null) _hinge.localRotation = _doorRotation;
            if (_door != null) _door.Open = _doorOpen;
            _flashlight.enabled = name.StartsWith("flashlight", StringComparison.Ordinal);
            _flashlight.transform.localRotation = _flashlightRotation;
            if (_baked != null) {
                Shader.SetGlobalInteger(s_masksOn, name == "no-masks" ? 0 : _originalMasks);
            }
            if (_playground) {
                _cabinHinge.localRotation = _cabinRotation;
                _cabinDoor.Open = _cabinOpen;
                _cabinSwitch.Open = _cabinSwitchOpen;
                Pose view = shadowing == "inside" ? s_inside : _startView;
                _position = view.position;
                _rotation = view.rotation;
                _flashlight.transform.SetPositionAndRotation(_position, _rotation);
                _cabinCandle.bounceIntensity = name == "cabin-door-no-candle" ? 0f : _cabinCandleBounce;
                _wholeMesh?.Invoke(name.EndsWith("whole-mesh", StringComparison.Ordinal));
                bool played = name == "played-ing";
                _sky.ClockSpeed = played || name == "sky-moving" ? _clockSpeed : 0f;
                for (int i = 0; i < _candles.Length; i++) {
                    _candles[i].intensity = _candleIntensities[i];
                    _flickers[i].enabled = played || name == "candles-flickering";
                }
                return;
            }
            _lamp.intensity = _lampIntensity;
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
                    _flashlight.transform.localRotation = (_playground ? _rotation : _flashlightRotation) * Quaternion.Euler(0f, Mathf.Lerp(-30f, 30f, swing), 0f);
                    break;
                case "door-swinging":
                case "door-whole-mesh":
                    if (_tracedDoor != null) {
                        // By the clock: the sample's door takes 0.8 s to swing, and its volume hears of it at the end.
                        _tracedDoorOpen.SetValue(_tracedDoor, (int)(Time.time / 0.9f) % 2 == 0);
                        break;
                    }
                    _door.Open = swing;
                    _hinge.localRotation = (_playground ? _doorRotation : Quaternion.identity) * Quaternion.Euler(0f, 90f * swing, 0f);
                    break;
                case "cabin-door-swinging":
                case "cabin-door-no-candle":
                case "cabin-door-whole-mesh":
                    _cabinDoor.Open = _cabinSwitch.Open = swing;
                    _cabinHinge.localRotation = _cabinRotation * Quaternion.Euler(0f, 90f * swing, 0f);
                    break;
                case "sun-turning":
                    _sun.transform.rotation = Quaternion.Euler(0f, Mathf.Lerp(-25f, 25f, swing), 0f) * _sunRotation;
                    break;
            }
        }

        // After the volume's update, which turns it on again every frame.
        void LateUpdate() {
            if (_traced != null && TracedGiProfiling.LastUpdateFrame != _tracedFrame) {
                _tracedFrame = TracedGiProfiling.LastUpdateFrame;
                _tracedUpdates++;
            }
            // Its volume puts it on again when its light textures change.
            if (_traced != null && _case == "gi-off") Shader.SetKeyword(GlobalKeyword.Create(Keyword), false);
            if (_case == "no-fill") Shader.SetGlobalInteger(s_fillOn, 0);
        }

        static float Percentile(List<float> values, float share) {
            if (values.Count == 0) return float.NaN;
            var sorted = new List<float>(values);
            sorted.Sort();
            return sorted[Mathf.Clamp(Mathf.CeilToInt(sorted.Count * share) - 1, 0, sorted.Count - 1)];
        }

        // A PC's GPU that has little to do lowers its clock, from one case to the next, and every time with it: copies after the frame's
        // own work, outside the markers, keep it busy.
        void KeepBusy(ScriptableRenderContext context, List<Camera> cameras) {
            if (_busyFrame == Time.frameCount) return;
            _busyFrame = Time.frameCount;
            if (_busy == null) _busy = new[] { new RenderTexture(4096, 4096, 0), new RenderTexture(4096, 4096, 0) };
            for (int i = 0; i < 30; i++) Graphics.Blit(_busy[i % 2], _busy[1 - i % 2]);
        }

        void OnDestroy() {
            Application.onBeforeRender -= HoldView;
            RenderPipelineManager.endContextRendering -= KeepBusy;
            foreach (RenderTexture texture in _busy ?? Array.Empty<RenderTexture>()) texture.Release();
        }

        [UnityEngine.Scripting.Preserve]
        [BeforeRenderOrder(10000)]
        void HoldView() {
            if (_eye == null) return;
            Transform parent = _eye.parent;
            // The sample's own camera, where the scene runs without the demo's player.
            if (parent == null) {
                _eye.SetPositionAndRotation(_position, _rotation);
                return;
            }
            parent.rotation = _rotation * Quaternion.Inverse(_eye.localRotation);
            parent.position += _position - _eye.position;
        }
    }
}
