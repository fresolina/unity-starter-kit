using System;
using System.Collections;
using System.Collections.Generic;
using Acurati.BakedGi;
using Acurati.DynamicTextures;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;
using Sky = Acurati.DynamicSky.DynamicSky;
using SkyMode = Acurati.Demo.PlaygroundPerformance.SkyMode;

namespace Acurati.Demo {
    /// <summary>
    /// Measures the actual Playground under a fixed stereo view. Start with
    /// <c>-demoScene Playground -playgroundBench</c>. Logs frame times and XR app GPU times when available.
    /// Use <c>-playgroundShadowBench</c> for one versus four sun-shadow cascades under identical shadow settings, and
    /// <c>-playgroundCandleBench</c> for what a candle's light, shadows and bounce cost, from a view beside it. The candle is
    /// the scene's light with Baked GI Bounce Light (Playground 2).
    /// </summary>
    sealed class PlaygroundBench : MonoBehaviour {
        const int Rounds = 2;
        const float WindowSeconds = 6f;

        [NoAutoStaticsCleanup] // Fixed benchmark cases shared across play sessions.
        static readonly (string Name, bool Textures, SkyMode Mode, bool Reflections, float Scale)[] s_renderingCases = {
            ("procedural-full", false, SkyMode.Full, true, 1f),
            ("baked-full", true, SkyMode.Full, true, 1f),
            ("baked-cheap", true, SkyMode.SuperCheap, true, 1f),
            ("baked-full-no-reflections", true, SkyMode.Full, false, 1f),
            ("baked-cheap-no-reflections", true, SkyMode.SuperCheap, false, 1f),
        };

        [NoAutoStaticsCleanup] // Fixed benchmark cases shared across play sessions.
        static readonly (string Name, bool Textures, SkyMode Mode, bool Reflections, float Scale)[] s_scaleCases = {
            ("scale-100", true, SkyMode.Full, true, 1f),
            ("scale-95", true, SkyMode.Full, true, 0.95f),
            ("scale-90", true, SkyMode.Full, true, 0.90f),
            ("scale-85", true, SkyMode.Full, true, 0.85f),
        };

        [NoAutoStaticsCleanup] // Fixed benchmark cases shared across play sessions.
        static readonly (string Name, bool Textures, SkyMode Mode, bool Reflections, float Scale)[] s_shadowCases = {
            ("cascades-1", true, SkyMode.Full, true, 1f),
            ("cascades-4", true, SkyMode.Full, true, 1f),
        };

        [NoAutoStaticsCleanup] // Fixed benchmark cases shared across play sessions.
        static readonly (string Name, bool Lit, LightShadows Shadows, bool Bounce)[] s_candleCases = {
            // The fullest first: the script takes its picture of it.
            ("candle-hard-bounce", true, LightShadows.Hard, true),
            ("candle-soft-bounce", true, LightShadows.Soft, true),
            ("candle-hard", true, LightShadows.Hard, false),
            ("candle-bounce", true, LightShadows.None, true),
            ("candle-plain", true, LightShadows.None, false),
            ("candle-off", false, LightShadows.None, false),
        };

        Transform _eye;
        Vector3 _position;
        Quaternion _rotation;
        bool _measureScale;
        bool _measureShadows;
        bool _measureCandle;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Begin() {
            if (!Debug.isDebugBuild) return;
            string[] arguments = Environment.GetCommandLineArgs();
            bool measureScale = Array.IndexOf(arguments, "-playgroundScaleBench") >= 0;
            bool measureShadows = Array.IndexOf(arguments, "-playgroundShadowBench") >= 0;
            bool measureCandle = Array.IndexOf(arguments, "-playgroundCandleBench") >= 0;
            if (!measureScale && !measureShadows && !measureCandle && Array.IndexOf(arguments, "-playgroundBench") < 0) return;
            var bench = new GameObject("Playground Benchmark").AddComponent<PlaygroundBench>();
            bench._measureScale = measureScale;
            bench._measureShadows = measureShadows;
            bench._measureCandle = measureCandle;
            DontDestroyOnLoad(bench.gameObject);
        }

        IEnumerator Start() {
            var frames = new List<float>(1024);
            var gpuTimes = new List<float>(1024);
            float deadline = Time.realtimeSinceStartup + 45f;
            PlaygroundPerformance performance = null;
            Camera camera = null;
            while (performance == null || camera == null || !camera.stereoEnabled) {
                if (Time.realtimeSinceStartup > deadline) {
                    Debug.LogError("[PlaygroundBench] Timed out waiting for Playground and its XR camera.");
                    Destroy(gameObject);
                    yield break;
                }
                yield return null;
                performance = FindAnyObjectByType<PlaygroundPerformance>();
                camera = Camera.main;
            }

            Sky sky = performance.GetComponent<Sky>();
            var pipeline = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            float originalScale = pipeline.renderScale;
            int originalCascades = pipeline.shadowCascadeCount;
            var cases = _measureShadows ? s_shadowCases : _measureScale ? s_scaleCases : s_renderingCases;
            BakedGiBounceLight bounce = null;
            Light candle = null;
            if (_measureCandle) {
                bounce = FindAnyObjectByType<BakedGiBounceLight>();
                if (bounce == null) {
                    Debug.LogError("[PlaygroundBench] Timed out: no light with Baked GI Bounce Light, so no candle to measure.");
                    Destroy(gameObject);
                    yield break;
                }
                candle = bounce.GetComponent<Light>();
            }
            bool originalLit = candle != null && candle.enabled;
            LightShadows originalCandleShadows = candle != null ? candle.shadows : LightShadows.None;
            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            XRDisplaySubsystem display = displays.Find(subsystem => subsystem.running);
            bool originalTextures = DynamicTextureCache.CacheTextures;
            bool originalReflections = sky.DriveReflections;
            var originalQuality = sky.Quality;
            _eye = camera.transform;
            Transform parent = _eye.parent;
            Vector3 parentPosition = parent.position;
            Quaternion parentRotation = parent.rotation;
            Application.onBeforeRender += HoldView;
            Debug.Log($"[PlaygroundBench] setup {SystemInfo.graphicsDeviceType}, {QualitySettings.names[QualitySettings.GetQualityLevel()]}, "
                + $"texture quality {DynamicTextureCache.Quality}, eye {XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight}, default cache {originalTextures}, "
                + $"point and spot shadows {pipeline.supportsAdditionalLightShadows}");

            try {
                for (int round = 0; round < Rounds; round++) {
                    for (int view = 0; view < (_measureCandle ? 1 : 2); view++) {
                        bool skyView = (round == 0 ? view : 1 - view) == 1;
                        _position = new Vector3(0f, 1.65f, -6f);
                        _rotation = Quaternion.Euler(skyView ? -45f : 5f, 0f, 0f);
                        string viewName = skyView ? "sky" : "spawn";
                        if (_measureCandle) {
                            Vector3 flame = candle.transform.position;
                            _position = flame + new Vector3(0f, 0.6f, -1.8f);
                            _rotation = Quaternion.LookRotation(flame + Vector3.down * 0.3f - _position);
                            viewName = "candle";
                        }
                        int count = _measureCandle ? s_candleCases.Length : cases.Length;
                        for (int i = 0; i < count; i++) {
                            int caseIndex = round == 0 ? i : count - 1 - i;
                            var test = _measureCandle ? s_renderingCases[1] : cases[caseIndex];
                            if (_measureCandle) {
                                var light = s_candleCases[caseIndex];
                                test.Name = light.Name;
                                candle.enabled = light.Lit;
                                candle.shadows = light.Shadows;
                                bounce.enabled = light.Bounce;
                            }
                            if (_measureShadows) pipeline.shadowCascadeCount = caseIndex == 0 ? 1 : 4;
                            pipeline.renderScale = test.Scale;
                            if (DynamicTextureCache.CacheTextures != test.Textures) {
                                DynamicTextureCache.CacheTextures = test.Textures;
                            }
                            PlaygroundPerformance.SetSkyMode(sky, test.Mode);
                            sky.DriveReflections = test.Reflections;
                            sky.TimeOfDay = 10f;
                            yield return null;
                            yield return new WaitWhile(() => DynamicTextureCache.Generating);
                            yield return new WaitForSecondsRealtime(2f);

                            frames.Clear();
                            gpuTimes.Clear();
                            Debug.Log($"[PlaygroundBench] begin {round} {viewName} {test.Name} eye={XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight} cascades={pipeline.shadowCascadeCount}");
                            float end = Time.realtimeSinceStartup + WindowSeconds;
                            while (Time.realtimeSinceStartup < end) {
                                yield return null;
                                frames.Add(Time.unscaledDeltaTime * 1000f);
                                if (display != null && display.TryGetAppGPUTimeLastFrame(out float seconds) && seconds > 0f) {
                                    gpuTimes.Add(seconds * 1000f);
                                }
                            }
                            frames.Sort();
                            gpuTimes.Sort();
                            float gpuMedian = gpuTimes.Count > 0 ? gpuTimes[gpuTimes.Count / 2] : float.NaN;
                            float gpuP95 = gpuTimes.Count > 0 ? gpuTimes[Mathf.CeilToInt(gpuTimes.Count * 0.95f) - 1] : float.NaN;
                            Debug.Log(FormattableString.Invariant(
                                $"[PlaygroundBench] end {round} {viewName} {test.Name} frames={frames.Count} p95={frames[Mathf.CeilToInt(frames.Count * 0.95f) - 1]:F2}ms gpuN={gpuTimes.Count} gpuMedian={gpuMedian:F2}ms gpuP95={gpuP95:F2}ms textures={DynamicTextureCache.Bytes / 1048576.0:F1}MiB"));
                        }
                    }
                }
                Debug.Log("[PlaygroundBench] Done");
            } finally {
                Application.onBeforeRender -= HoldView;
                if (parent != null) parent.SetPositionAndRotation(parentPosition, parentRotation);
                pipeline.renderScale = originalScale;
                if (_measureShadows) pipeline.shadowCascadeCount = originalCascades;
                if (candle != null) {
                    candle.enabled = originalLit;
                    candle.shadows = originalCandleShadows;
                    bounce.enabled = true;
                }
                DynamicTextureCache.CacheTextures = originalTextures;
                if (sky != null) {
                    sky.Quality = originalQuality;
                    sky.DriveReflections = originalReflections;
                }
                Destroy(gameObject);
            }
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
