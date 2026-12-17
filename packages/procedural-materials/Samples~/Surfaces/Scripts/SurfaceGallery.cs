using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Acurati.ProceduralMaterials.Samples {
    /// <summary>
    /// Sets up the gallery's world-space signs and its <b>Cache textures</b> toggle. Textures are generated
    /// over several frames, with each wall staying per pixel until its textures are ready.
    /// </summary>
    [ExecuteAlways, DefaultExecutionOrder(-100)]
    public sealed class SurfaceGallery : MonoBehaviour {
        // Use four UI pixels per centimetre for legible text on the signs.
        const float PixelsPerMetre = 400f;

        [Serializable]
        struct Sign {
            public Transform Anchor;
            [TextArea] public string Text;
            public Vector2 Size;
            public float FontSize;
            public Color Color;
        }

        [SerializeField, Tooltip("Texels of the baked textures drawn a frame while playing.")]
        int _texelsPerFrame = 131072;
        [SerializeField] ThemeStyleSheet _theme;
        [SerializeField] Sign[] _signs = Array.Empty<Sign>();

        PanelSettings _worldPanel;
        PanelSettings _screenPanel;
        UIDocument[] _signDocuments;
        UIDocument _controls;
        int _previous;
        bool _previousCache;
        bool _playing;

        void OnEnable() {
            _worldPanel = CreatePanel(PanelRenderMode.WorldSpace);
            _signDocuments = new UIDocument[_signs.Length];
            for (int i = 0; i < _signs.Length; i++)
                if (_signs[i].Anchor != null)
                    _signDocuments[i] = CreateSign(_signs[i]);

            _playing = Application.IsPlaying(gameObject);
            if (!_playing) return;
            _previous = ProceduralTextureCache.TexelsPerFrame;
            ProceduralTextureCache.TexelsPerFrame = _texelsPerFrame;
            _previousCache = ProceduralTextureCache.CacheTextures;
            ProceduralTextureCache.CacheTextures = false;
            CreateControls();
        }

        void OnDisable() {
            foreach (var document in _signDocuments ?? Array.Empty<UIDocument>())
                Release(document);
            Release(_controls);
            Release(_worldPanel);
            Release(_screenPanel);
            _signDocuments = null;
            _controls = null;
            _worldPanel = null;
            _screenPanel = null;

            if (!_playing) return;
            ProceduralTextureCache.TexelsPerFrame = _previous;
            ProceduralTextureCache.CacheTextures = _previousCache;
        }

        PanelSettings CreatePanel(PanelRenderMode mode) {
            var panel = ScriptableObject.CreateInstance<PanelSettings>();
            panel.hideFlags = HideFlags.HideAndDontSave;
            panel.themeStyleSheet = Resources.Load<ThemeStyleSheet>("ProceduralMaterialsGalleryTheme");
            panel.renderMode = mode;
            return panel;
        }

        static UIDocument CreateDocument(string name, Transform parent, PanelSettings panel) {
            var host = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave, layer = parent.gameObject.layer };
            host.SetActive(false);
            host.transform.SetParent(parent, false);
            var document = host.AddComponent<UIDocument>();
            document.panelSettings = panel;
            return document;
        }

        UIDocument CreateSign(Sign sign) {
            var document = CreateDocument("Sign panel", sign.Anchor, _worldPanel);
            document.transform.localScale = Vector3.one * (100f / PixelsPerMetre);
            document.worldSpaceSizeMode = WorldSpaceSizeMode.Fixed;
            document.worldSpaceSize = sign.Size * PixelsPerMetre;
            document.pivot = Pivot.Center;
            document.gameObject.SetActive(true);

            var root = document.rootVisualElement;
            root.pickingMode = PickingMode.Ignore;
            root.style.flexShrink = 0;
            root.style.backgroundColor = new Color(0.045f, 0.05f, 0.06f);
            var label = new Label(sign.Text) { pickingMode = PickingMode.Ignore };
            label.style.flexGrow = 1;
            label.style.paddingLeft = 8;
            label.style.paddingRight = 8;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.fontSize = sign.FontSize;
            label.style.color = sign.Color;
            root.Add(label);
            return document;
        }

        void CreateControls() {
            _screenPanel = CreatePanel(PanelRenderMode.ScreenSpaceOverlay);
            _screenPanel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            _screenPanel.referenceResolution = new Vector2Int(960, 540);
            _screenPanel.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            _screenPanel.match = 1f;

            _controls = CreateDocument("Gallery controls", transform, _screenPanel);
            _controls.gameObject.SetActive(true);
            var root = _controls.rootVisualElement;
            root.pickingMode = PickingMode.Ignore;

            var toggle = new Toggle("Cache textures");
            toggle.SetValueWithoutNotify(ProceduralTextureCache.CacheTextures);
            toggle.RegisterValueChangedCallback(change => ProceduralTextureCache.CacheTextures = change.newValue);
            toggle.style.position = Position.Absolute;
            toggle.style.left = 10;
            toggle.style.top = 10;
            toggle.style.paddingLeft = 8;
            toggle.style.paddingRight = 8;
            toggle.style.paddingTop = 5;
            toggle.style.paddingBottom = 5;
            toggle.style.backgroundColor = new Color(0.045f, 0.05f, 0.06f, 0.9f);
            toggle.style.color = Color.white;
            root.Add(toggle);
        }

        static void Release(UIDocument document) {
            if (document == null) return;
            document.enabled = false;
            Release(document.gameObject);
        }

        static void Release(UnityEngine.Object asset) {
            if (asset == null) return;
            if (Application.isPlaying) Destroy(asset);
            else DestroyImmediate(asset);
        }
    }
}
