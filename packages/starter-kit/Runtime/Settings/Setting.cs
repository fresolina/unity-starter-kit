using System;
using Unity.Scripting.LifecycleManagement;

namespace Acurati.StarterKit {
    /// <summary>
    /// A user-facing setting, stored in <see cref="SettingsRegistry.Store"/> under <see cref="Key"/>.
    /// Register it with <see cref="SettingsRegistry.Register{T}"/> to have it listed in the
    /// generated <see cref="SettingsMenu"/>.
    /// </summary>
    public abstract class Setting {
        protected Setting(string key, string label, string category) {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("A setting needs a key.", nameof(key));
            Key = key;
            Label = string.IsNullOrEmpty(label) ? key : label;
            Category = string.IsNullOrEmpty(category) ? "General" : category;
        }

        /// <summary>Storage key. Prefix it with the game's name so two games never share one.</summary>
        public string Key { get; }
        public string Label { get; }
        /// <summary>The menu tab the setting is listed under.</summary>
        public string Category { get; }
        public string Tooltip { get; set; }
        /// <summary>
        /// Whether the menu lists the setting right now, for example only in VR or only on desktop.
        /// A hidden setting keeps its value and still applies.
        /// </summary>
        public Func<bool> IsVisible { get; set; } = () => true;

        /// <summary>Raised after the value changed, including a reset or a reload from the store.</summary>
        public event Action<Setting> Changed;

        /// <summary>The value as the menu shows it.</summary>
        public abstract string ValueText { get; }
        public abstract void ResetToDefault();
        /// <summary>Re-reads the value from the store, raising <see cref="Changed"/> if it differs.</summary>
        public abstract void Reload();

        protected void RaiseChanged() {
            Changed?.Invoke(this);
            SettingsRegistry.RaiseSettingChanged(this);
        }
    }

    /// <summary>A setting holding a value of type <typeparamref name="T"/>.</summary>
    public abstract class Setting<T> : Setting {
        T _value;
        bool _loaded;

        protected Setting(string key, string label, string category, T defaultValue)
            : base(key, label, category) {
            Default = defaultValue;
        }

        public T Default { get; }

        public T Value {
            get {
                EnsureLoaded();
                return _value;
            }
            set {
                EnsureLoaded();
                T sanitized = Sanitize(value);
                if (Equals(sanitized, _value)) return;
                _value = sanitized;
                Write(SettingsRegistry.Store, Key, _value);
                SettingsRegistry.MarkDirty();
                RaiseChanged();
            }
        }

        public override string ValueText => Format(Value);

        public override void ResetToDefault() {
            EnsureLoaded();
            SettingsRegistry.Store.Delete(Key);
            SettingsRegistry.MarkDirty();
            T sanitized = Sanitize(Default);
            if (Equals(sanitized, _value)) return;
            _value = sanitized;
            RaiseChanged();
        }

        public override void Reload() {
            T previous = _value;
            bool wasLoaded = _loaded;
            _loaded = false;
            EnsureLoaded();
            if (wasLoaded && !Equals(previous, _value)) RaiseChanged();
        }

        /// <summary>Clamps or snaps a value before it is stored.</summary>
        protected virtual T Sanitize(T value) => value;
        protected virtual string Format(T value) => value?.ToString() ?? string.Empty;
        protected abstract T Read(ISettingsStore store, string key, T fallback);
        protected abstract void Write(ISettingsStore store, string key, T value);

        void EnsureLoaded() {
            if (_loaded) return;
            _loaded = true;
            ISettingsStore store = SettingsRegistry.Store;
            _value = Sanitize(store.HasKey(Key) ? Read(store, Key, Default) : Default);
        }

        public static implicit operator T(Setting<T> setting) => setting.Value;
    }

    public class BoolSetting : Setting<bool> {
        public BoolSetting(string key, string label, string category, bool defaultValue)
            : base(key, label, category, defaultValue) { }

        protected override string Format(bool value) => Localization.Tr(value ? "On" : "Off");
        protected override bool Read(ISettingsStore store, string key, bool fallback) => store.GetInt(key, fallback ? 1 : 0) != 0;
        protected override void Write(ISettingsStore store, string key, bool value) => store.SetInt(key, value ? 1 : 0);
    }

    /// <summary>A number in a range, optionally snapped to a step.</summary>
    public class FloatSetting : Setting<float> {
        /// <param name="step">Snaps the value to steps of this size up from <paramref name="min"/>; 0 for none.</param>
        /// <param name="format">A .NET number format for the menu's value label, such as "0%".</param>
        public FloatSetting(string key, string label, string category, float defaultValue,
            float min, float max, float step = 0f, string format = "0.##")
            : base(key, label, category, defaultValue) {
            if (max < min) throw new ArgumentException($"{key}: max {max} is below min {min}.");
            Min = min;
            Max = max;
            Step = step;
            FormatString = format;
        }

        public float Min { get; }
        public float Max { get; }
        /// <summary>0 for a continuous value.</summary>
        public float Step { get; }
        /// <summary>A .NET numeric format, for example "0%" or "0.0".</summary>
        public string FormatString { get; }

        protected override float Sanitize(float value) {
            if (float.IsNaN(value)) value = Default;
            if (Step > 0f) value = Min + (float)Math.Round((value - Min) / Step) * Step;
            return Math.Clamp(value, Min, Max);
        }

        protected override string Format(float value) => value.ToString(FormatString);
        protected override float Read(ISettingsStore store, string key, float fallback) => store.GetFloat(key, fallback);
        protected override void Write(ISettingsStore store, string key, float value) => store.SetFloat(key, value);
    }

    /// <summary>A setting the menu shows as a dropdown of options.</summary>
    public interface IChoiceSetting {
        string[] Options { get; }
        int Index { get; set; }

        /// <summary>
        /// Whether option <paramref name="index"/> can be picked now. The menu leaves the others out
        /// of the dropdown, except the current value, so a player cannot pick, say, VR without a
        /// headset.
        /// </summary>
        bool IsOptionAvailable(int index);
    }

    /// <summary>
    /// One of a list of options, stored by index. The options can change at run time (quality
    /// levels, resolutions), so they are read through a delegate.
    /// </summary>
    public class ChoiceSetting : Setting<int>, IChoiceSetting {
        readonly Func<string[]> _options;

        public ChoiceSetting(string key, string label, string category, int defaultIndex, Func<string[]> options)
            : base(key, label, category, defaultIndex) {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public ChoiceSetting(string key, string label, string category, int defaultIndex, params string[] options)
            : this(key, label, category, defaultIndex, () => options) { }

        public string[] Options => _options() ?? Array.Empty<string>();

        /// <summary>Which options can be picked now, by index. Null: all of them.</summary>
        public Func<int, bool> OptionAvailable { get; set; }

        public bool IsOptionAvailable(int index) => OptionAvailable == null || OptionAvailable(index);

        public int Index {
            get => Value;
            set => Value = value;
        }

        protected override int Sanitize(int value) {
            int count = Options.Length;
            return count == 0 ? 0 : Math.Clamp(value, 0, count - 1);
        }

        protected override string Format(int value) {
            string[] options = Options;
            return value >= 0 && value < options.Length ? options[value] : string.Empty;
        }

        protected override int Read(ISettingsStore store, string key, int fallback) => store.GetInt(key, fallback);
        protected override void Write(ISettingsStore store, string key, int value) => store.SetInt(key, value);
    }

    /// <summary>
    /// An enum value, stored by name so that reordering or inserting enum members does not change
    /// what a player picked.
    /// </summary>
    public class EnumSetting<TEnum> : Setting<TEnum>, IChoiceSetting where TEnum : struct, Enum {
        // Kept: an enum's values only change with the code.
        [NoAutoStaticsCleanup]
        static readonly TEnum[] s_values = (TEnum[])Enum.GetValues(typeof(TEnum));
        readonly string[] _labels;

        public EnumSetting(string key, string label, string category, TEnum defaultValue, params string[] labels)
            : base(key, label, category, defaultValue) {
            _labels = labels != null && labels.Length == s_values.Length
                ? labels
                : Array.ConvertAll(s_values, v => SettingsText.Nicify(v.ToString()));
        }

        public string[] Options => _labels;

        /// <summary>Which values can be picked now. Null: all of them.</summary>
        public Func<TEnum, bool> OptionAvailable { get; set; }

        public bool IsOptionAvailable(int index) =>
            OptionAvailable == null || index < 0 || index >= s_values.Length || OptionAvailable(s_values[index]);

        public int Index {
            get => Math.Max(0, Array.IndexOf(s_values, Value));
            set => Value = s_values[Math.Clamp(value, 0, s_values.Length - 1)];
        }

        protected override string Format(TEnum value) {
            int index = Array.IndexOf(s_values, value);
            return index >= 0 ? _labels[index] : value.ToString();
        }

        protected override TEnum Read(ISettingsStore store, string key, TEnum fallback) =>
            Enum.TryParse(store.GetString(key, fallback.ToString()), out TEnum parsed) ? parsed : fallback;

        protected override void Write(ISettingsStore store, string key, TEnum value) => store.SetString(key, value.ToString());
    }

    static class SettingsText {
        /// <summary>"PointAndClick" to "Point and click".</summary>
        public static string Nicify(string name) {
            if (string.IsNullOrEmpty(name)) return name;
            var builder = new System.Text.StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++) {
                char c = name[i];
                bool wordStart = i > 0 && char.IsUpper(c) && !char.IsUpper(name[i - 1]);
                if (wordStart) builder.Append(' ');
                builder.Append(i > 0 && wordStart ? char.ToLowerInvariant(c) : c);
            }
            return builder.ToString();
        }
    }
}
