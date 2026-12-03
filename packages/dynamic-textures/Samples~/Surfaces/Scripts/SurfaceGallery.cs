using UnityEngine;

namespace Acurati.DynamicTextures.Samples {
    /// <summary>
    /// The gallery's own setup: its signs below this object draw their text with the font's texture, and the baked
    /// textures are generated over some frames instead of stalling the first one, a plain colour showing until each is
    /// ready.
    /// </summary>
    // Before the Dynamic Surfaces ask for their textures.
    [ExecuteAlways, DefaultExecutionOrder(-100)]
    public sealed class SurfaceGallery : MonoBehaviour {
        [SerializeField, Tooltip("Texels of the baked textures drawn a frame while playing.")]
        int _texelsPerFrame = 131072;

        int _previous;

        void OnEnable() {
            if (Application.isPlaying) {
                _previous = DynamicTextureCache.TexelsPerFrame;
                DynamicTextureCache.TexelsPerFrame = _texelsPerFrame;
            }
            Font.textureRebuilt += OnFontRebuilt;
            ShowText();
        }

        void OnDisable() {
            Font.textureRebuilt -= OnFontRebuilt;
            if (Application.isPlaying) DynamicTextureCache.TexelsPerFrame = _previous;
        }

        void Start() => ShowText();

        void OnFontRebuilt(Font font) => ShowText();

        // In a property block, so that the shared material, an asset, is never changed.
        void ShowText() {
            var block = new MaterialPropertyBlock();
            foreach (TextMesh text in GetComponentsInChildren<TextMesh>(true)) {
                text.font.RequestCharactersInTexture(text.text, text.fontSize, text.fontStyle);
                var renderer = text.GetComponent<MeshRenderer>();
                renderer.GetPropertyBlock(block);
                block.SetTexture("_MainTex", text.font.material.mainTexture);
                renderer.SetPropertyBlock(block);
            }
        }
    }
}
