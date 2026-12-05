using UnityEngine;

namespace Acurati.DynamicTextures.Samples {
    /// <summary>
    /// The gallery's own setup: its signs below this object draw their text with the font's texture, and a
    /// <b>Cache textures</b> checkbox on screen switches the walls from per pixel to baked textures. Those are generated
    /// over some frames instead of stalling one, each wall staying per pixel until its own are ready.
    /// </summary>
    // Before the Dynamic Surfaces ask for their textures.
    [ExecuteAlways, DefaultExecutionOrder(-100)]
    public sealed class SurfaceGallery : MonoBehaviour {
        [SerializeField, Tooltip("Texels of the baked textures drawn a frame while playing.")]
        int _texelsPerFrame = 131072;

        int _previous;
        bool _previousCache;

        void OnEnable() {
            if (Application.isPlaying) {
                _previous = DynamicTextureCache.TexelsPerFrame;
                DynamicTextureCache.TexelsPerFrame = _texelsPerFrame;
                _previousCache = DynamicTextureCache.CacheTextures;
                DynamicTextureCache.CacheTextures = false;
            }
            Font.textureRebuilt += OnFontRebuilt;
            ShowText();
        }

        void OnDisable() {
            Font.textureRebuilt -= OnFontRebuilt;
            if (Application.isPlaying) {
                DynamicTextureCache.TexelsPerFrame = _previous;
                DynamicTextureCache.CacheTextures = _previousCache;
            }
        }

        void OnGUI() {
            if (!Application.isPlaying) return;
            // The same size on screen at any resolution.
            float scale = Mathf.Max(1f, Screen.height / 540f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            var box = new Rect(10f, 10f, 160f, 30f);
            GUI.Box(box, GUIContent.none);
            DynamicTextureCache.CacheTextures = GUI.Toggle(new Rect(box.x + 8f, box.y + 5f, box.width - 16f, 20f),
                DynamicTextureCache.CacheTextures, " Cache textures");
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
