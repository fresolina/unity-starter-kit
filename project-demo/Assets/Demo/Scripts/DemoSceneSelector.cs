using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using Acurati.ProceduralMaterials;
using Acurati.StarterKit;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Acurati.Demo {
    /// <summary>
    /// Loads one of the demo's scenes next to the bootstrap scene, and switches between them from a Scenes tab in the
    /// settings menu. A scene without a player gets the starter kit's, where its camera stands, so every package can be
    /// walked through on the desktop, in VR and by point and click; the packages' own samples stay free of the starter kit.
    /// <para>The first scene can be given on the command line (<c>-demoScene "Rooms"</c>) or in the page address
    /// (<c>?scene=Rooms</c>), and <c>-demoTour 10</c> visits every scene for that many seconds and logs its frame time, for
    /// the headset's smoke test.</para>
    /// </summary>
    public class DemoSceneSelector : MonoBehaviour {
        [SerializeField] DemoCatalog _catalog;
        [SerializeField, Tooltip("The starter kit's player, for scenes that have none.")]
        GameObject _playerPrefab;

        // The loading screen goes once so many frames in a row took no longer than this, or after the most seconds.
        const int SmoothFrames = 5;
        const float SmoothSeconds = 0.1f;
        const float MostSeconds = 60f;
        // Surface texels drawn a frame meanwhile: a 1024 x 1024 set's.
        const int TexelsPerFrame = 1 << 20;

        ChoiceSetting _setting;
        Scene _loaded;
        GameObject _added;
        bool _busy;

        DemoScene[] _scenes;

        // A build profile may hold only some of the catalogue's scenes: the menu offers those it holds.
        DemoScene[] Scenes => _scenes ??= _catalog.Scenes.Where(s => SceneUtility.GetBuildIndexByScenePath(s.Scene) >= 0).ToArray();

        // Not stored: every start shows the catalogue's first scene, unless one is asked for.
        class SceneSetting : ChoiceSetting {
            public SceneSetting(Func<string[]> options) : base("demo.scene", "Scene", "Scenes", 0, options) { }

            protected override int Read(ISettingsStore store, string key, int fallback) => fallback;
            protected override void Write(ISettingsStore store, string key, int value) { }
        }

        void Awake() {
            // This scene shows nothing: the page waits for the one it loads.
            WebLoadingScreen.Hold();
            _setting = SettingsRegistry.Register(new SceneSetting(() => Scenes.Select(s => s.Label).ToArray()) {
                OptionAvailable = i => Scenes[i].Unavailable() == null,
                Tooltip = SettingTooltip(),
            });
            _setting.Changed += OnPicked;
        }

        void OnDestroy() {
            if (_setting == null) return;
            _setting.Changed -= OnPicked;
            SettingsRegistry.Unregister(_setting);
        }

        // The menu leaves out what the device cannot run, so this is where the reason is told.
        string SettingTooltip() {
            string[] missing = Scenes.Where(s => s.Unavailable() != null).Select(s => $"{s.Label} {s.Unavailable()}").ToArray();
            return "The scene to show." + (missing.Length > 0 ? " Not on this device: " + string.Join("; ", missing) + "." : "");
        }

        IEnumerator Start() {
            StarterKitSettings.Initialize();
            UseMobileQualityInPhoneBrowsers();
            // In the Editor a scene may already be open next to this one: play that.
            for (int i = 0; i < SceneManager.sceneCount; i++) {
                Scene open = SceneManager.GetSceneAt(i);
                if (open == gameObject.scene || !open.isLoaded) continue;
                _loaded = open;
                SceneManager.SetActiveScene(open);
                int index = Array.FindIndex(Scenes, s => s.Scene == open.path);
                if (index >= 0) {
                    SetWithoutLoading(index);
                    Prepare(Scenes[index]);
                }
                yield break;
            }

            float tour = TourSeconds();
            if (tour > 0f) {
                yield return Tour(tour);
                yield break;
            }

            int requested = IndexOf(Requested());
            if (requested >= 0) SetWithoutLoading(requested);
            string reason = Scenes[_setting.Index].Unavailable();
            if (reason != null) {
                Debug.LogWarning($"[Demo] {Scenes[_setting.Index].Label} {reason}: showing another scene.");
                SetWithoutLoading(Array.FindIndex(Scenes, s => s.Unavailable() == null));
            }
            int texelsPerFrame = ProceduralTextureCache.TexelsPerFrame;
            if (WebLoadingScreen.IsShown) ProceduralTextureCache.TexelsPerFrame = TexelsPerFrame;
            yield return Show(_setting.Index);
            if (WebLoadingScreen.IsShown) yield return Settle();
            ProceduralTextureCache.TexelsPerFrame = texelsPerFrame;
            WebLoadingScreen.Done();
        }

        // Behind the loading screen: the surfaces' textures, then the first frames. On a first visit the browser compiles the
        // shaders of each, which takes most of the time, and draws no page meanwhile. Spread over frames, it does between them.
        static IEnumerator Settle() {
            int most = ProceduralTextureCache.Unfinished;
            float start = Time.realtimeSinceStartup;
            for (int smooth = 0; smooth < SmoothFrames && Time.realtimeSinceStartup - start < MostSeconds; ) {
                int left = ProceduralTextureCache.Unfinished, undrawn = ProceduralTextureCache.Undrawn;
                most = Mathf.Max(most, left);
                if (left > 0) {
                    float done = (2 * most - undrawn - left) / (2f * most);
                    WebLoadingScreen.Progress(undrawn > 0 ? $"Drawing surfaces: {most - undrawn} of {most}" : $"Compressing surfaces: {most - left} of {most}",
                        Mathf.Lerp(0.65f, 0.97f, done));
                } else {
                    WebLoadingScreen.Progress("Almost ready", 0.97f);
                }
                float before = Time.realtimeSinceStartup;
                yield return null;
                smooth = left > 0 || Time.realtimeSinceStartup - before > SmoothSeconds ? 0 : smooth + 1;
            }
        }

        // Unity has one default quality level for the whole web platform, the desktop one. A level the player picked is kept.
        static void UseMobileQualityInPhoneBrowsers() {
            if (Application.platform != RuntimePlatform.WebGLPlayer || !Application.isMobilePlatform) return;
            if (SettingsRegistry.Store.GetInt(StarterKitSettings.Quality.Key, -1) >= 0) return;
            int level = Array.IndexOf(QualitySettings.names, "Mobile");
            if (level < 0) Debug.LogError("[Demo] There is no 'Mobile' quality level in this build.");
            else StarterKitSettings.Quality.Index = level;
        }

        void SetWithoutLoading(int index) {
            _setting.Changed -= OnPicked;
            _setting.Index = index;
            _setting.Changed += OnPicked;
        }

        // A pick arrives from inside the menu's callback, and the menu goes with the old scene: act on the next frame.
        void OnPicked(Setting _) {
            if (!_busy) StartCoroutine(Switch());
        }

        IEnumerator Switch() {
            _busy = true;
            yield return null;
            int shown;
            do {
                shown = _setting.Index;
                if (ScreenFader.Instance != null) yield return ScreenFader.Instance.FadeOut(0.3f);
                yield return Show(shown);
            } while (shown != _setting.Index); // picked again meanwhile
            _busy = false;
        }

        IEnumerator Show(int index) {
            DemoScene demo = Scenes[index];
            if (_added != null) Destroy(_added);
            _added = null;
            // Before loading the next: scenes hold singletons, and two GI volumes would fight over the same shader globals.
            if (_loaded.IsValid() && _loaded.isLoaded) yield return SceneManager.UnloadSceneAsync(_loaded);
            _loaded = default;

            AsyncOperation load = SceneManager.LoadSceneAsync(demo.Scene, LoadSceneMode.Additive);
            if (load == null) {
                Debug.LogError($"Could not load '{demo.Scene}'. Is it in the build profile's scene list?", this);
                yield break;
            }
            if (WebLoadingScreen.IsShown) {
                // All its objects wake in one frame, so the page is told before it.
                load.allowSceneActivation = false;
                while (load.progress < 0.9f) {
                    WebLoadingScreen.Progress("Loading the scene", Mathf.Lerp(WebLoadingScreen.Started, 0.6f, load.progress / 0.9f));
                    yield return null;
                }
                yield return WebLoadingScreen.Step("Setting up the light", 0.6f);
                load.allowSceneActivation = true;
            }
            yield return load;
            _loaded = SceneManager.GetSceneByPath(demo.Scene);
            SceneManager.SetActiveScene(_loaded);
            Prepare(demo);
            Debug.Log($"[Demo] Showing {demo.Label}");
        }

        void Prepare(DemoScene demo) {
            switch (demo.Player) {
                case DemoPlayer.StarterKit:
                    AddPlayer(demo);
                    break;
                case DemoPlayer.MenuOnly:
                    _added = new GameObject("Settings Menu", typeof(SettingsMenu));
                    break;
            }
        }

        void AddPlayer(DemoScene demo) {
            Camera view = _loaded.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Camera>())
                .FirstOrDefault(c => c.targetTexture == null);
            Vector3 eyes = view != null ? view.transform.position : new Vector3(0f, 1.7f, 0f);
            float yaw = view != null ? PlayerRig.YawOf(view.transform.rotation) : 0f;
            Vector3 feet = demo.Start;
            if (!demo.HasStart) {
                // The camera may hang in the air: the player starts on what is below.
                Physics.SyncTransforms();
                if (Physics.Raycast(eyes, Vector3.down, out RaycastHit hit, 100f, ~0, QueryTriggerInteraction.Ignore)) {
                    feet = hit.point;
                } else {
                    Debug.LogError($"There is no floor below the camera of {demo.Label}: give it a start in the catalogue.", _catalog);
                }
            }

            _added = Instantiate(_playerPrefab, feet, Quaternion.Euler(0f, yaw, 0f));
            _added.name = _playerPrefab.name;
            if (view == null) return;

            UniversalAdditionalCameraData viewData = view.GetUniversalAdditionalCameraData();
            foreach (Camera camera in _added.GetComponentsInChildren<Camera>(true)) {
                camera.clearFlags = view.clearFlags;
                camera.backgroundColor = view.backgroundColor;
                camera.farClipPlane = view.farClipPlane;
                camera.allowHDR = view.allowHDR;
                camera.allowMSAA = view.allowMSAA;
                UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
                // On whatever the scene's camera says: the mobile renderer is tile-only and puts the frame on screen in its
                // on-tile post-processing pass. A camera without post-processing makes URP add a blit it does not allow.
                data.renderPostProcessing = true;
                data.volumeLayerMask = viewData.volumeLayerMask;
            }
            // Only the camera: what else sits on it, such as an auto exposure, belongs to the scene.
            view.enabled = false;
            if (view.TryGetComponent(out AudioListener listener)) listener.enabled = false;
        }

        IEnumerator Tour(float seconds) {
            for (int i = 0; i < Scenes.Length; i++) {
                string label = Scenes[i].Label;
                string reason = Scenes[i].Unavailable();
                if (reason != null) {
                    Debug.Log($"[DemoTour] {label}: skipped, it {reason}");
                    continue;
                }
                SetWithoutLoading(i);
                yield return Show(i);
                // The first half is for the light to settle and the shaders to compile.
                yield return new WaitForSecondsRealtime(seconds * 0.5f);
                int firstFrame = Time.frameCount;
                float start = Time.realtimeSinceStartup;
                yield return new WaitForSecondsRealtime(seconds * 0.5f);
                float ms = (Time.realtimeSinceStartup - start) * 1000f / Mathf.Max(1, Time.frameCount - firstFrame);
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "[DemoTour] {0}: {1:F2} ms a frame, {2}, {3}", label, ms,
                    SystemInfo.graphicsDeviceType, QualitySettings.names[QualitySettings.GetQualityLevel()]));
                yield return new WaitForSecondsRealtime(3f); // for the screenshot
            }
            Debug.Log("[DemoTour] Done");
        }

        int IndexOf(string label) => string.IsNullOrEmpty(label) ? -1
            : Array.FindIndex(Scenes, s => string.Equals(s.Label, label, StringComparison.OrdinalIgnoreCase));

        static string Argument(string name) {
            string[] arguments = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(arguments, name);
            return i >= 0 && i + 1 < arguments.Length ? arguments[i + 1] : null;
        }

        static float TourSeconds() =>
            float.TryParse(Argument("-demoTour"), NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds) ? seconds : 0f;

        static string Requested() {
            // Underscores stand for spaces: a headset's argument string is split at them.
            string argument = Argument("-demoScene")?.Replace('_', ' ');
            if (argument != null) return argument;
            string url = Application.absoluteURL;
            int query = string.IsNullOrEmpty(url) ? -1 : url.IndexOf('?');
            if (query < 0) return null;
            string pair = url.Substring(query + 1).Split('#')[0].Split('&')
                .FirstOrDefault(p => p.StartsWith("scene=", StringComparison.Ordinal));
            return pair == null ? null : Uri.UnescapeDataString(pair.Substring("scene=".Length).Replace('+', ' '));
        }
    }
}
