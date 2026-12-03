#if STARTERKIT_COMPOSITION_LAYERS
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using Unity.XR.CompositionLayers;
using Unity.XR.CompositionLayers.Extensions;
using Unity.XR.CompositionLayers.Layers;
using Unity.XR.CompositionLayers.Services;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// A VR panel's texture as an XR composition layer: a quad overlay that the headset's
    /// compositor draws over the scene at the display's own refresh rate and resolution, so it is
    /// sharp and smooth even when the game renders slower. Compiled only with the XR Composition
    /// Layers package (<c>com.unity.xr.compositionlayers</c>); <see cref="VrPanelSurface"/> falls
    /// back to its in-scene quad when the package is missing or no compositor provider is running
    /// (OpenXR's "Composition Layers Support" off, or no headset).
    /// <para>
    /// Layers live outside the scenes and are reused: a panel that goes with its scene gives its layer back, and the next
    /// scene's panel takes it over. Destroying them had two costs. The package's manager stops itself when no layer is
    /// left, and OpenXR only connects to it when its session begins, so the next scene's panels were drawn as quads for the
    /// rest of the session. And Unity (6000.7.0b11, Direct3D 12) keeps a destroyed headset texture's entry, and logs an error when
    /// a later resource gets its address: "External Gfx Allocation has already been registered".
    /// </para>
    /// </summary>
    [AutoStaticsCleanup]
    [AddComponentMenu("")]
    partial class PanelCompositionLayer : MonoBehaviour {
        /// <summary>Whether a compositor provider (OpenXR with Composition Layers Support) is drawing layers now.</summary>
        public static bool IsAvailable => CompositionLayerManager.Instance != null && CompositionLayerManager.Instance.LayerProvider != null;

        /// <summary>
        /// Whether layers are placed relative to <paramref name="camera"/>. The package converts layer
        /// poses relative to the first camera it found as <c>Camera.main</c> and never looks again
        /// while that camera exists, so after a switch from the flat rig to VR it still measures from
        /// the flat camera and puts layers in the wrong place. The rig switcher waits for a starting
        /// headset so this does not happen at start-up; a headset put on mid-game still causes it.
        /// </summary>
        public static bool PlacesRelativeTo(Camera camera) => camera != null && CompositionLayerManager.mainCameraCache == camera;

        /// <summary>The camera the package places layers relative to, or null before it has found one.</summary>
        public static Camera PlacementCamera => CompositionLayerManager.mainCameraCache;

#if UNITY_EDITOR
        /// <summary>
        /// Works around the package not restarting between play sessions when domain reload is off.
        /// When play ends its last layer is destroyed and the manager stops itself, setting a static
        /// flag that only its internal start clears; until then <c>Instance</c> returns null. OpenXR
        /// creates its layer provider when its session begins, only if <c>Instance</c> is non-null
        /// then, and never retries, so every play after the first drew no layers. Starting the
        /// manager here, before XR initialises, gives it the state a fresh domain has.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void RestartStoppedManager() {
            const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var type = typeof(CompositionLayerManager);
            var stopped = type.GetField("s_ManagerStopped", Flags);
            var start = type.GetMethod("StartCompositionLayerManager", Flags);
            if (stopped == null || start == null) {
                Debug.LogWarning("[StarterKit] XR Composition Layers changed: cannot restart its manager stopped in the last play session, so with domain reload off layers may only draw on the first play after a recompile.");
                return;
            }
            if ((bool)stopped.GetValue(null)) start.Invoke(null, null);
            RemoveEmulation();
        }

        /// <summary>
        /// In the Editor the package adds passes that imitate the compositor to every camera as soon as its manager starts,
        /// with a headset or without. The kit never needs them: its panels are drawn by the real compositor or on their quad.
        /// And they throw away the whole frame of a camera with both MSAA and post-processing ("Mismatch in number of MSAA
        /// samples ... _CameraColorAfterPostProcessing"), as they pair the finished colour with the multisampled depth.
        /// Builds do not have them. Call it whenever the manager may just have started.
        /// </summary>
        public static void RemoveEmulation() {
            const string PassType = "Unity.XR.CompositionLayers.Emulation.EmulationLayerUniversalScriptableRendererPass";
            var pass = typeof(CompositionLayerManager).Assembly.GetType(PassType);
            // Without URP the package has no such pass.
            if (pass == null) return;
            var unregister = pass.GetMethod("UnregisterScriptableRendererPass", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            if (unregister == null) {
                Debug.LogWarning("[StarterKit] XR Composition Layers changed: cannot take out its emulation in the Editor, which breaks cameras with both MSAA and post-processing.");
                return;
            }
            unregister.Invoke(null, null);
        }
#endif

        // Layers without a panel, waiting for the next one like it.
        static readonly List<PanelCompositionLayer> s_free = new();

        Transform _panel;
        RenderTexture _texture;
        int _order;
        // Whether the package, and the headset's compositor with it, has seen this layer.
        bool _known;

        /// <summary>The texture the layer shows.</summary>
        public RenderTexture Texture => _texture;

        /// <summary>
        /// A quad overlay of <paramref name="width"/> by <paramref name="height"/> metres that follows
        /// <paramref name="panel"/>, drawn over overlays with a lower <paramref name="order"/> (the first free order from it
        /// is used). It is hidden until <see cref="Show"/>. Give it back with <see cref="Return"/>.
        /// </summary>
        public static PanelCompositionLayer Take(Transform panel, Vector2Int resolution, float width, float height, int order) {
            s_free.RemoveAll(free => free == null);
            PanelCompositionLayer layer = s_free.Find(free => free._order == order && free._texture.width == resolution.x && free._texture.height == resolution.y);
            if (layer != null) s_free.Remove(layer);
            else layer = Create(resolution, order);
            layer.name = panel.name + " Composition Layer";
            layer._panel = panel;
            ((QuadLayerData)layer.GetComponent<CompositionLayer>().LayerData).Size = new Vector2(width, height);
            return layer;
        }

        static PanelCompositionLayer Create(Vector2Int resolution, int order) {
            var go = new GameObject();
            go.SetActive(false);
            DontDestroyOnLoad(go);
            var panelLayer = go.AddComponent<PanelCompositionLayer>();
            panelLayer._order = order;
            panelLayer._texture = VrPanelSurface.CreateTexture("VR Panel", resolution);

            var layer = go.AddComponent<CompositionLayer>();
            layer.ChangeLayerDataType(typeof(QuadLayerData));
            // UI Toolkit writes premultiplied alpha into the texture.
            ((QuadLayerData)layer.LayerData).BlendType = BlendType.Premultiply;
            // Positive orders are overlays, drawn over the scene, higher ones over lower ones.
            layer.Order = CompositionLayerManager.GetNextUnusedLayer(order, true);

            var textures = go.AddComponent<TexturesExtension>();
            textures.TargetEye = TexturesExtension.TargetEyeEnum.Both;
            textures.LeftTexture = panelLayer._texture;
            return panelLayer;
        }

        /// <summary>Shows or hides the layer.</summary>
        public void Show(bool show) {
            if (gameObject.activeSelf == show) return;
            if (show) Follow();
            gameObject.SetActive(show);
#if UNITY_EDITOR
            // The first layer to be switched on starts the package's manager, and its emulation with it.
            if (show) RemoveEmulation();
#endif
        }

        /// <summary>Hides the layer and keeps it, with its texture, for the next panel of its size and order.</summary>
        public void Return() {
            Show(false);
            _panel = null;
            if (_known) {
                s_free.Add(this);
            } else {
                // Never shown, so there is nothing in the headset to keep, and Unity will not call OnDestroy.
                ReleaseTexture();
                Destroy(gameObject);
            }
        }

        void Awake() => _known = true;

        void OnEnable() => Application.onBeforeRender += Follow;

        void OnDisable() => Application.onBeforeRender -= Follow;

        void OnDestroy() => ReleaseTexture();

        void ReleaseTexture() {
            if (_texture == null) return;
            _texture.Release();
            Destroy(_texture);
        }

        // Before OpenXR reads the layer's place, which it does at order 0.
        [BeforeRenderOrder(-1)]
        void Follow() {
            if (_panel == null) return;
            transform.SetPositionAndRotation(_panel.position, _panel.rotation);
            transform.localScale = _panel.lossyScale;
        }
    }
}
#endif
