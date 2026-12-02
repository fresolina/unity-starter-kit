using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// One thing a <see cref="Saveable"/> saves about its object: where it is, which children are
    /// switched on, its components' saved fields. A Saveable lists its parts in the Inspector, so each
    /// object, and each game, saves what it needs and no more. Write one as a small
    /// <c>[Serializable]</c> class with <see cref="TypePickerMenuAttribute"/>; its serialized fields are its
    /// settings.
    /// <code>
    /// [Serializable, TypePickerMenu("Animator/Speed")]
    /// public class SaveAnimatorSpeed : ISavePart {
    ///     public void Save(Saveable owner, SaveRecord record) =&gt; record.Write("speed", owner.GetComponent&lt;Animator&gt;().speed);
    ///     public void Load(Saveable owner, SaveRecord record) {
    ///         if (record.TryRead("speed", out float speed)) owner.GetComponent&lt;Animator&gt;().speed = speed;
    ///     }
    /// }
    /// </code>
    /// </summary>
    public interface ISavePart {
        /// <summary>Writes what this part saves about <paramref name="owner"/>'s object.</summary>
        void Save(Saveable owner, SaveRecord record);

        /// <summary>
        /// Puts it back, after the object itself was switched on or off and before any Start. A key
        /// missing from <paramref name="record"/> (an older save) leaves things as the scene has them.
        /// </summary>
        void Load(Saveable owner, SaveRecord record);
    }

    /// <summary>
    /// What one <see cref="ISavePart"/> saved, as values by key. Takes what a <see cref="SavedAttribute"/>
    /// field can hold: numbers, strings, enums, Unity's structs, [Serializable] types, arrays and lists,
    /// and references to objects with a Saveable.
    /// </summary>
    public sealed class SaveRecord {
        readonly List<FieldState> _fields;
        readonly Func<string, string, Saveable> _resolve;
        readonly UnityEngine.Object _owner;
        Dictionary<string, FieldState> _byKey;

        internal SaveRecord(List<FieldState> fields, Func<string, string, Saveable> resolve, UnityEngine.Object owner) {
            _fields = fields;
            _resolve = resolve;
            _owner = owner;
        }

        public bool Has(string key) => Find(key) != null;

        public void Write<T>(string key, T value) => Write(key, value, typeof(T), _owner, key);

        /// <summary>False, leaving <paramref name="value"/> at its default, when the key was not saved or does not read as a <typeparamref name="T"/>.</summary>
        public bool TryRead<T>(string key, out T value) {
            if (TryRead(key, typeof(T), out object read)) {
                value = (T)read;
                return true;
            }
            value = default;
            return false;
        }

        internal void Write(string key, object value, Type type, UnityEngine.Object context, string label) {
            var field = new FieldState { name = key };
            if (!SavedValues.TryWrite(value, type, field, context, label)) return;
            _fields.Add(field);
            _byKey = null;
        }

        internal bool TryRead(string key, Type type, out object value) {
            FieldState field = Find(key);
            if (field != null) return SavedValues.TryRead(field, type, _resolve, out value);
            value = null;
            return false;
        }

        FieldState Find(string key) {
            if (_byKey == null) {
                _byKey = new Dictionary<string, FieldState>(_fields.Count);
                foreach (FieldState field in _fields) {
                    if (field?.name != null) _byKey[field.name] = field;
                }
            }
            return key != null && _byKey.TryGetValue(key, out FieldState found) ? found : null;
        }
    }

    /// <summary>
    /// Which child objects are switched on: a lamp's light, a stove's fire, a candle's flame, a door's
    /// rubble. Anything a <c>Set active</c> entry switches is saved this way.
    /// </summary>
    [Serializable, TypePickerMenu("GameObject/Children active")]
    public class SaveChildrenActive : ISavePart {
        [SerializeField, Tooltip("Only these children. Empty: every child, down to the next Saveable.")]
        List<GameObject> _only = new();

        public List<GameObject> Only => _only;

        public void Save(Saveable owner, SaveRecord record) {
            foreach ((Transform child, string path) in Children(owner)) record.Write(path, child.gameObject.activeSelf);
        }

        public void Load(Saveable owner, SaveRecord record) {
            foreach ((Transform child, string path) in Children(owner)) {
                if (record.TryRead(path, out bool active) && child.gameObject.activeSelf != active) child.gameObject.SetActive(active);
            }
        }

        List<(Transform Transform, string Path)> Children(Saveable owner) {
            var children = new List<(Transform Transform, string Path)>();
            if (_only.Count == 0) {
                owner.GetScope(children);
                children.RemoveAt(0);
                return children;
            }
            foreach (GameObject go in _only) {
                if (go == null) continue;
                string path = owner.PathTo(go.transform);
                if (string.IsNullOrEmpty(path)) {
                    Debug.LogWarning($"[Save] {go.name} is not a child of {owner.name}, so Children active does not save it.", owner);
                    continue;
                }
                children.Add((go.transform, path));
            }
            return children;
        }
    }

    /// <summary>Where the object is and which way it faces; optionally how fast its Rigidbody moves.</summary>
    [Serializable, TypePickerMenu("Transform/Position")]
    public class SavePosition : ISavePart {
        [SerializeField, Tooltip("Relative to its parent, for an object that moves with what it is in.")]
        bool _local;
        [SerializeField, Tooltip("Also how fast its Rigidbody moves, so something thrown keeps flying.")]
        bool _velocity;

        public bool Local { get => _local; set => _local = value; }
        public bool Velocity { get => _velocity; set => _velocity = value; }

        public void Save(Saveable owner, SaveRecord record) {
            Transform t = owner.transform;
            record.Write("position", _local ? t.localPosition : t.position);
            record.Write("rotation", _local ? t.localRotation : t.rotation);
            if (_velocity && owner.TryGetComponent(out Rigidbody body) && !body.isKinematic) {
                record.Write("velocity", body.linearVelocity);
                record.Write("angularVelocity", body.angularVelocity);
            }
        }

        public void Load(Saveable owner, SaveRecord record) {
            if (!record.TryRead("position", out Vector3 position) || !record.TryRead("rotation", out Quaternion rotation)) return;
            Transform t = owner.transform;
            // A CharacterController keeps its own position until it is enabled again.
            bool controller = owner.TryGetComponent(out CharacterController character) && character.enabled;
            if (controller) character.enabled = false;
            if (_local) t.SetLocalPositionAndRotation(position, rotation);
            else t.SetPositionAndRotation(position, rotation);
            if (controller) character.enabled = true;

            if (!owner.gameObject.activeInHierarchy || !owner.TryGetComponent(out Rigidbody body)) return;
            body.position = t.position;
            body.rotation = t.rotation;
            if (body.isKinematic) return;
            body.linearVelocity = _velocity && record.TryRead("velocity", out Vector3 velocity) ? velocity : Vector3.zero;
            body.angularVelocity = _velocity && record.TryRead("angularVelocity", out Vector3 spin) ? spin : Vector3.zero;
        }
    }

    /// <summary>
    /// The <see cref="SavedAttribute"/> fields of the components on the object and its children, down
    /// to the next Saveable: the state a game's own scripts keep for saving.
    /// </summary>
    [Serializable, TypePickerMenu("Components/Saved fields")]
    public class SaveFields : ISavePart {
        public void Save(Saveable owner, SaveRecord record) {
            foreach ((Component component, string prefix, SavedFields fields) in Components(owner)) {
                for (int f = 0; f < fields.Count; f++) {
                    record.Write(prefix + fields.NameOf(f), fields[f].GetValue(component), fields[f].FieldType, component, fields.NameOf(f));
                }
            }
        }

        public void Load(Saveable owner, SaveRecord record) {
            foreach ((Component component, string prefix, SavedFields fields) in Components(owner)) {
                for (int f = 0; f < fields.Count; f++) {
                    FieldInfo info = fields[f];
                    // Its name, or one it had before a rename.
                    foreach (string name in fields.NamesOf(f)) {
                        if (!record.TryRead(prefix + name, info.FieldType, out object value)) continue;
                        info.SetValue(component, value);
                        break;
                    }
                }
            }
        }

        /// <summary>Each component with saved fields, and the key prefix that tells it apart: its object's path, type and place among components of that type.</summary>
        static List<(Component Component, string Prefix, SavedFields Fields)> Components(Saveable owner) {
            var found = new List<(Component, string, SavedFields)>();
            var scope = new List<(Transform Transform, string Path)>();
            owner.GetScope(scope);
            var components = new List<Component>();
            foreach ((Transform target, string path) in scope) {
                target.GetComponents(components);
                for (int i = 0; i < components.Count; i++) {
                    Component component = components[i];
                    // Null for a missing script.
                    if (component == null) continue;
                    SavedFields fields = SavedFields.Of(component.GetType());
                    if (fields.Count == 0) continue;
                    Type type = component.GetType();
                    int index = 0;
                    for (int j = 0; j < i; j++) {
                        if (components[j] != null && components[j].GetType() == type) index++;
                    }
                    found.Add((component, $"{path}|{type.FullName}|{index}|", fields));
                }
            }
            return found;
        }
    }

    /// <summary>
    /// A save part for the <typeparamref name="T"/> on the Saveable's object, which the part's type
    /// names. Derived classes only say what to save:
    /// <code>
    /// [Serializable, TypePickerMenu("Light/Intensity")]
    /// public class SaveLightIntensity : ComponentSavePart&lt;Light&gt; {
    ///     protected override void SaveComponent(Light light, SaveRecord record) =&gt; record.Write("intensity", light.intensity);
    ///     protected override void LoadComponent(Light light, SaveRecord record) {
    ///         if (record.TryRead("intensity", out float intensity)) light.intensity = intensity;
    ///     }
    /// }
    /// </code>
    /// </summary>
    [Serializable]
    public abstract class ComponentSavePart<T> : ISavePart where T : Component {
        public void Save(Saveable owner, SaveRecord record) {
            if (TryGet(owner, out T component)) SaveComponent(component, record);
        }

        public void Load(Saveable owner, SaveRecord record) {
            if (TryGet(owner, out T component)) LoadComponent(component, record);
        }

        protected abstract void SaveComponent(T component, SaveRecord record);
        protected abstract void LoadComponent(T component, SaveRecord record);

        bool TryGet(Saveable owner, out T component) {
            if (owner.TryGetComponent(out component)) return true;
            Debug.LogWarning($"[Save] {GetType().Name} on {owner.name}: it has no {typeof(T).Name} to save.", owner);
            return false;
        }
    }

    /// <summary>
    /// The description of an <see cref="Interactable"/>, which actions can change (the fireplace reads
    /// "Warm." once lit). Saved as its text with its id, so it loads in whatever language the player
    /// has then.
    /// </summary>
    [Serializable, TypePickerMenu("Interactable/Description")]
    public class SaveDescription : ComponentSavePart<Interactable> {
        protected override void SaveComponent(Interactable interactable, SaveRecord record) =>
            record.Write("descriptionText", interactable.DescriptionText);

        protected override void LoadComponent(Interactable interactable, SaveRecord record) {
            if (record.TryRead("descriptionText", out LocalizedText text)) interactable.DescriptionText = text;
            // Saved before the kit was translated.
            else if (record.TryRead("description", out string description)) interactable.Description = description;
        }
    }

    /// <summary>
    /// The name an <see cref="Interactable"/> shows on the HUD, for one that actions rename (a "Box"
    /// that turns out to be a "Music box"). Saved as its text with its id, like the description.
    /// </summary>
    [Serializable, TypePickerMenu("Interactable/Display name")]
    public class SaveDisplayName : ComponentSavePart<Interactable> {
        protected override void SaveComponent(Interactable interactable, SaveRecord record) =>
            record.Write("displayNameText", interactable.DisplayNameText);

        protected override void LoadComponent(Interactable interactable, SaveRecord record) {
            if (record.TryRead("displayNameText", out LocalizedText text)) interactable.DisplayNameText = text;
            else if (record.TryRead("displayName", out string displayName)) interactable.DisplayName = displayName;
        }
    }
}
