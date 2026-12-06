using Acurati.DynamicSky;
using Acurati.DynamicTextures;
using Acurati.StarterKit;
using UnityEngine;
using Sky = Acurati.DynamicSky.DynamicSky;

namespace Acurati.Demo {
    /// <summary>Exposes Playground's rendering options through the starter kit's pause menu.</summary>
    [DefaultExecutionOrder(-100)]
    [RequireComponent(typeof(Sky))]
    [DisallowMultipleComponent]
    public sealed class PlaygroundPerformance : MonoBehaviour {
        internal enum SkyMode { Full, Cached, SuperCheap }

        Sky _sky;
        bool _previousTextureCache;
        SkyQuality _previousSkyQuality;
        bool _previousSkyCache;
        bool _previousReflections;
        BoolSetting _textureCache;
        BoolSetting _mobileTextureCache;
        ChoiceSetting _skyMode;
        BoolSetting _reflections;

        static bool IsMobileQuality() => QualitySettings.names[QualitySettings.GetQualityLevel()] == "Mobile";

        void OnEnable() {
            _sky = GetComponent<Sky>();
            _previousTextureCache = DynamicTextureCache.CacheTextures;
            _previousSkyQuality = _sky.Quality;
            _previousSkyCache = _sky.UseSkyCache;
            _previousReflections = _sky.DriveReflections;
            SkyMode defaultMode = SkyMode.Full;
            if (_previousSkyQuality == SkyQuality.SuperCheap) defaultMode = SkyMode.SuperCheap;
            else if (_previousSkyCache) defaultMode = SkyMode.Cached;

            _textureCache = RegisterTextureCache("playground.cacheTextures", false, () => !IsMobileQuality());
            _mobileTextureCache = RegisterTextureCache("playground.mobileCacheTextures", true, IsMobileQuality);
            _skyMode = SettingsRegistry.Register(new ChoiceSetting(
                "playground.skyMode", "Sky mode", StarterKitSettings.GraphicsCategory, (int)defaultMode, "Full", "Cached", "Super Cheap") {
                Tooltip = "Cached reuses a sky texture. Super Cheap draws a simpler sky with one cloud layer and no stars.",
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

            if (DynamicTextureCache.CacheTextures != _previousTextureCache) {
                DynamicTextureCache.CacheTextures = _previousTextureCache;
            }
            if (_sky == null) return;
            _sky.Quality = _previousSkyQuality;
            _sky.UseSkyCache = _previousSkyCache;
            _sky.DriveReflections = _previousReflections;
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
            if (DynamicTextureCache.CacheTextures != cache) {
                DynamicTextureCache.CacheTextures = cache;
            }
        }

        void ApplySkyMode(Setting _) => SetSkyMode(_sky, (SkyMode)_skyMode.Index);

        internal static void SetSkyMode(Sky sky, SkyMode mode) {
            sky.Quality = mode == SkyMode.SuperCheap ? SkyQuality.SuperCheap : SkyQuality.Full;
            sky.UseSkyCache = mode == SkyMode.Cached;
        }

        void ApplyReflections(Setting _) => _sky.DriveReflections = _reflections.Value;
    }
}
