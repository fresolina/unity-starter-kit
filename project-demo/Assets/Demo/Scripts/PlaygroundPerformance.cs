using Acurati.BakedGi;
using Acurati.DynamicSky;
using Acurati.ProceduralMaterials;
using Acurati.StarterKit;
using Acurati.StarterKit.Samples;
using Acurati.TracedGi;
using UnityEngine;
using Sky = Acurati.DynamicSky.DynamicSky;

namespace Acurati.Demo {
    /// <summary>Exposes Playground's rendering options through the starter kit's pause menu.</summary>
    [DefaultExecutionOrder(-100)]
    [RequireComponent(typeof(Sky))]
    [DisallowMultipleComponent]
    public sealed class PlaygroundPerformance : MonoBehaviour {
        internal enum SkyMode { Full, SuperCheap }

        const string SkyModeKey = "playground.skyQuality";
        const string LegacySkyModeKey = "playground.skyMode";

        Sky _sky;
        bool _previousTextureCache;
        SkyQuality _previousSkyQuality;
        bool _previousReflections;
        BoolSetting _textureCache;
        BoolSetting _mobileTextureCache;
        ChoiceSetting _skyMode;
        BoolSetting _reflections;
        [SerializeField] Door _cellarDoor;
        [SerializeField] MeshRenderer _cellarPanel;
        [SerializeField] TracedGiVolume _tracedGi;
        [SerializeField, Tooltip("Baked GI's switch in the cellar doorway, for a scene lit by Baked GI.")]
        BakedGiSwitch _bakedSwitch;
        TracedGiAutoExposure _exposure;

        // How long the cellar door takes to swing, which the baked light blends over.
        const float BakedSwingSeconds = 0.6f;

        void LateUpdate() {
            // The doorway lets daylight into a black cellar as the door swings: exposure has to keep up.
            if (_exposure != null && _cellarDoor != null && _cellarDoor.IsMoving) _exposure.Follow(0.3f);
            if (_bakedSwitch != null && _cellarDoor != null) {
                _bakedSwitch.Open = Mathf.MoveTowards(_bakedSwitch.Open, _cellarDoor.IsOpen ? 1f : 0f, Time.deltaTime / BakedSwingSeconds);
            }
            if (_tracedGi == null || _cellarDoor == null || _cellarPanel == null || _cellarDoor.IsMoving) return;
            // Keep the last settled state while the panel swings.
            Bounds? slab = !_cellarDoor.IsOpen && _cellarPanel.gameObject.activeInHierarchy ? _cellarPanel.bounds : null;
            _tracedGi.SetDoorwayOccluder(slab, _cellarPanel);
        }

        static bool IsMobileQuality() => QualitySettings.names[QualitySettings.GetQualityLevel()] == "Mobile";

        void OnEnable() {
            _sky = GetComponent<Sky>();
            _exposure = FindAnyObjectByType<TracedGiAutoExposure>();
            _previousTextureCache = ProceduralTextureCache.CacheTextures;
            _previousSkyQuality = _sky.Quality;
            _previousReflections = _sky.DriveReflections;
            SkyMode defaultMode = _previousSkyQuality == SkyQuality.SuperCheap ? SkyMode.SuperCheap : SkyMode.Full;
            MigrateSkyMode();

            _textureCache = RegisterTextureCache("playground.cacheTextures", false, () => !IsMobileQuality());
            _mobileTextureCache = RegisterTextureCache("playground.mobileCacheTextures", true, IsMobileQuality);
            _skyMode = SettingsRegistry.Register(new ChoiceSetting(
                SkyModeKey, "Sky mode", StarterKitSettings.GraphicsCategory, (int)defaultMode, "Full", "Super Cheap") {
                Tooltip = "Super Cheap draws a simpler sky with one cloud layer and no stars.",
            });
            _reflections = SettingsRegistry.Register(new BoolSetting(
                "playground.skyReflections", "Dynamic sky reflections", StarterKitSettings.GraphicsCategory, _previousReflections) {
                Tooltip = "Update the scene's reflection cubemap as the sky changes.",
            });

            _textureCache.Changed += ApplyTextureCache;
            _mobileTextureCache.Changed += ApplyTextureCache;
            SettingsRegistry.SettingChanged += OnSettingChanged;
            _skyMode.Changed += ApplySkyMode;
            _reflections.Changed += ApplyReflections;
            ApplyTextureCache(_textureCache);
            ApplySkyMode(_skyMode);
            ApplyReflections(_reflections);
        }

        void OnDisable() {
            _textureCache.Changed -= ApplyTextureCache;
            _mobileTextureCache.Changed -= ApplyTextureCache;
            SettingsRegistry.SettingChanged -= OnSettingChanged;
            _skyMode.Changed -= ApplySkyMode;
            _reflections.Changed -= ApplyReflections;
            SettingsRegistry.Unregister(_textureCache);
            SettingsRegistry.Unregister(_mobileTextureCache);
            SettingsRegistry.Unregister(_skyMode);
            SettingsRegistry.Unregister(_reflections);

            if (ProceduralTextureCache.CacheTextures != _previousTextureCache) {
                ProceduralTextureCache.CacheTextures = _previousTextureCache;
            }
            if (_sky == null) return;
            _sky.Quality = _previousSkyQuality;
            _sky.DriveReflections = _previousReflections;
        }

        static void MigrateSkyMode() {
            ISettingsStore store = SettingsRegistry.Store;
            if (!store.HasKey(LegacySkyModeKey)) return;
            if (!store.HasKey(SkyModeKey)) {
                // The old third option was Super Cheap. Both other choices now use Full.
                SkyMode mode = store.GetInt(LegacySkyModeKey, 0) == 2 ? SkyMode.SuperCheap : SkyMode.Full;
                store.SetInt(SkyModeKey, (int)mode);
            }
            store.Delete(LegacySkyModeKey);
            store.Flush();
        }

        static BoolSetting RegisterTextureCache(string key, bool defaultValue, System.Func<bool> visible) =>
            SettingsRegistry.Register(new BoolSetting(key, "Cache surface textures", StarterKitSettings.GraphicsCategory, defaultValue) {
                IsVisible = visible,
                Tooltip = "Generate and store textures for procedural surfaces. Uses texture memory and changes how those surfaces receive lighting.",
            });

        void OnSettingChanged(Setting setting) {
            if (setting == StarterKitSettings.Quality) ApplyTextureCache(setting);
        }

        void ApplyTextureCache(Setting _) {
            bool cache = (IsMobileQuality() ? _mobileTextureCache : _textureCache).Value;
            if (ProceduralTextureCache.CacheTextures != cache) {
                ProceduralTextureCache.CacheTextures = cache;
            }
        }

        void ApplySkyMode(Setting _) => SetSkyMode(_sky, (SkyMode)_skyMode.Index);

        internal static void SetSkyMode(Sky sky, SkyMode mode) {
            sky.Quality = mode == SkyMode.SuperCheap ? SkyQuality.SuperCheap : SkyQuality.Full;
        }

        void ApplyReflections(Setting _) => _sky.DriveReflections = _reflections.Value;
    }
}
