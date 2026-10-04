#if STARTERKIT_COMPOSITION_LAYERS
using Unity.XR.CompositionLayers;
using Unity.XR.CompositionLayers.Extensions;
using Unity.XR.CompositionLayers.Layers;
using Unity.XR.CompositionLayers.Services;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// The VR HUD as an XR composition layer: a quad overlay that the headset's compositor draws on
    /// top of the scene at the display's own refresh rate and resolution, so it stays sharp and
    /// smooth even when the game renders slower. Compiled only with the XR Composition Layers
    /// package (<c>com.unity.xr.compositionlayers</c>); <see cref="PlayerHud"/> falls back to its
    /// in-scene quad when the package is missing or no compositor provider is running (the OpenXR
    /// feature "Composition Layers Support" off, or no headset).
    /// </summary>
    static class HudCompositionLayer {
        /// <summary>Whether a compositor provider (OpenXR with Composition Layers Support) is drawing layers now.</summary>
        public static bool IsAvailable => CompositionLayerManager.Instance != null && CompositionLayerManager.Instance.LayerProvider != null;

        /// <summary>
        /// A quad overlay of <paramref name="width"/> by <paramref name="height"/> metres under
        /// <paramref name="parent"/>, showing <paramref name="texture"/>. Starts inactive.
        /// </summary>
        public static GameObject Create(Transform parent, Texture texture, float width, float height) {
            var go = new GameObject("HUD Layer (VR)");
            go.SetActive(false);
            go.transform.SetParent(parent, false);

            var layer = go.AddComponent<CompositionLayer>();
            layer.ChangeLayerDataType(typeof(QuadLayerData));
            var quad = (QuadLayerData)layer.LayerData;
            quad.Size = new Vector2(width, height);
            // UI Toolkit writes premultiplied alpha into the texture.
            quad.BlendType = BlendType.Premultiply;
            // Positive orders are overlays, drawn over the scene.
            layer.Order = CompositionLayerManager.GetFirstUnusedLayer(true);

            var textures = go.AddComponent<TexturesExtension>();
            textures.TargetEye = TexturesExtension.TargetEyeEnum.Both;
            textures.LeftTexture = texture;
            return go;
        }
    }
}
#endif
