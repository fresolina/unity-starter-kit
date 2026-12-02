#if STARTERKIT_COMPOSITION_LAYERS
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
    /// </summary>
    static class PanelCompositionLayer {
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

        /// <summary>
        /// A quad overlay of <paramref name="width"/> by <paramref name="height"/> metres under
        /// <paramref name="parent"/>, showing <paramref name="texture"/>, drawn over overlays with a
        /// lower <paramref name="order"/> (the first free order from it is used). Starts inactive.
        /// </summary>
        public static GameObject Create(Transform parent, Texture texture, float width, float height, int order) {
            var go = new GameObject("Composition Layer");
            go.SetActive(false);
            go.transform.SetParent(parent, false);

            var layer = go.AddComponent<CompositionLayer>();
            layer.ChangeLayerDataType(typeof(QuadLayerData));
            var quad = (QuadLayerData)layer.LayerData;
            quad.Size = new Vector2(width, height);
            // UI Toolkit writes premultiplied alpha into the texture.
            quad.BlendType = BlendType.Premultiply;
            // Positive orders are overlays, drawn over the scene, higher ones over lower ones.
            layer.Order = CompositionLayerManager.GetNextUnusedLayer(order, true);

            var textures = go.AddComponent<TexturesExtension>();
            textures.TargetEye = TexturesExtension.TargetEyeEnum.Both;
            textures.LeftTexture = texture;
            return go;
        }
    }
}
#endif
