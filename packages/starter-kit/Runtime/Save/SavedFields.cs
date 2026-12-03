using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Serialization;

namespace Acurati.StarterKit {
    /// <summary>The <see cref="SavedAttribute"/> fields of a type and the names they are saved under, found once per type.</summary>
    [AutoStaticsCleanup]
    sealed partial class SavedFields {
        static readonly Dictionary<Type, SavedFields> s_byType = new();

        readonly List<FieldInfo> _fields = new();
        readonly List<string> _names = new();
        readonly Dictionary<string, FieldInfo> _byName = new();
        readonly List<List<string>> _allNames = new();

        public int Count => _fields.Count;
        public FieldInfo this[int index] => _fields[index];

        /// <summary>The name field <paramref name="index"/> is saved under.</summary>
        public string NameOf(int index) => _names[index];

        /// <summary>The name field <paramref name="index"/> is saved under, then those it had before a rename.</summary>
        public IReadOnlyList<string> NamesOf(int index) => _allNames[index];

        /// <summary>The field saved under <paramref name="name"/>, or under it before a rename; null when none.</summary>
        public FieldInfo Find(string name) => name != null && _byName.TryGetValue(name, out FieldInfo field) ? field : null;

        public static SavedFields Of(Type type) {
            if (!s_byType.TryGetValue(type, out SavedFields fields)) {
                fields = new SavedFields(type);
                s_byType[type] = fields;
            }
            return fields;
        }

        SavedFields(Type type) {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            // Base classes too, for their private fields; Unity's own classes have none to save.
            for (Type declaring = type; declaring != null && declaring != typeof(MonoBehaviour) && declaring != typeof(object); declaring = declaring.BaseType) {
                foreach (FieldInfo field in declaring.GetFields(flags)) {
                    if (!field.IsDefined(typeof(SavedAttribute), false)) continue;
                    // A base class's private field may share its name with one of a derived class.
                    string name = _byName.ContainsKey(field.Name) ? declaring.Name + "." + field.Name : field.Name;
                    _fields.Add(field);
                    _names.Add(name);
                    _allNames.Add(new List<string> { name });
                    _byName[name] = field;
                }
            }
            // Saves made before a field was renamed.
            for (int i = 0; i < _fields.Count; i++) {
                foreach (FormerlySerializedAsAttribute former in _fields[i].GetCustomAttributes<FormerlySerializedAsAttribute>(false)) {
                    if (_byName.ContainsKey(former.oldName)) continue;
                    _byName[former.oldName] = _fields[i];
                    _allNames[i].Add(former.oldName);
                }
            }
        }
    }

    /// <summary>
    /// Saved values as text. Numbers in the invariant culture, enums by name, references as the scene
    /// and id of the target's Saveable, and other structs and [Serializable] classes as JsonUtility
    /// JSON; an array or list as one text per element.
    /// </summary>
    [AutoStaticsCleanup]
    static partial class SavedValues {
        static readonly HashSet<string> s_reported = new();

        /// <summary>Writes <paramref name="value"/>, declared as <paramref name="type"/>, into <paramref name="field"/>. False when the type cannot be saved.</summary>
        public static bool TryWrite(object value, Type type, FieldState field, UnityEngine.Object owner, string label = null) {
            label ??= field.name;
            if (TryGetElementType(type, out Type element)) {
                if (!CanSave(element)) return Report(type, label, owner);
                field.items.Clear();
                if (value is IList list) {
                    foreach (object item in list) field.items.Add(WriteOne(item, element, label, owner));
                }
                return true;
            }
            if (!CanSave(type)) return Report(type, label, owner);
            field.value = WriteOne(value, type, label, owner);
            return true;
        }

        /// <summary>
        /// Reads a <paramref name="type"/> from <paramref name="field"/>. False when there is no usable
        /// value, in which case the field keeps the one it has. <paramref name="resolve"/> finds a
        /// Saveable by scene and id, for references.
        /// </summary>
        public static bool TryRead(FieldState field, Type type, Func<string, string, Saveable> resolve, out object value) {
            if (TryGetElementType(type, out Type element)) {
                value = null;
                if (!CanSave(element)) return false;
                List<string> items = field.items ?? new List<string>();
                if (type.IsArray) {
                    Array array = Array.CreateInstance(element, items.Count);
                    for (int i = 0; i < items.Count; i++) {
                        if (TryReadOne(items[i], element, resolve, out object item)) array.SetValue(item, i);
                    }
                    value = array;
                } else {
                    var list = (IList)Activator.CreateInstance(type);
                    foreach (string text in items) list.Add(TryReadOne(text, element, resolve, out object item) ? item : DefaultOf(element));
                    value = list;
                }
                return true;
            }
            if (!CanSave(type)) {
                value = null;
                return false;
            }
            return TryReadOne(field.value, type, resolve, out value);
        }

        static string WriteOne(object value, Type type, string fieldName, UnityEngine.Object owner) {
            if (IsReference(type)) return WriteReference(value as UnityEngine.Object, fieldName, owner);
            if (value == null) return "";
            if (type == typeof(string)) return (string)value;
            // Enough digits to read back the same bits on every runtime; "R" is not on all of them.
            if (type == typeof(float)) return ((float)value).ToString("G9", CultureInfo.InvariantCulture);
            if (type == typeof(double)) return ((double)value).ToString("G17", CultureInfo.InvariantCulture);
            if (type.IsPrimitive || type == typeof(decimal)) return Convert.ToString(value, CultureInfo.InvariantCulture);
            if (type.IsEnum) return value.ToString();
            return JsonUtility.ToJson(value);
        }

        static bool TryReadOne(string text, Type type, Func<string, string, Saveable> resolve, out object value) {
            value = null;
            try {
                if (type == typeof(string)) {
                    value = text ?? "";
                    return true;
                }
                if (IsReference(type)) {
                    value = ReadReference(text, type, resolve);
                    return true;
                }
                if (string.IsNullOrEmpty(text)) {
                    // A class saved as null; a number or struct with nothing saved keeps its value.
                    return !type.IsValueType;
                }
                if (type.IsEnum) value = Enum.Parse(type, text);
                else if (type.IsPrimitive || type == typeof(decimal)) value = Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
                else value = JsonUtility.FromJson(text, type);
                return value != null;
            } catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or InvalidCastException) {
                // A renamed enum member, a changed type: keep the field as it is.
                return false;
            }
        }

        static string WriteReference(UnityEngine.Object target, string fieldName, UnityEngine.Object owner) {
            if (target == null) return "";
            GameObject go = target is Component component ? component.gameObject : target as GameObject;
            Saveable saveable = go != null ? go.GetComponent<Saveable>() : null;
            if (saveable == null) {
                Debug.LogWarning($"[Save] {Describe(owner, fieldName)} refers to {target.name}, which has no Saveable, so it is saved as empty.", owner);
                return "";
            }
            return JsonUtility.ToJson(new SavedReference { scene = saveable.SceneName, id = saveable.Id });
        }

        static object ReadReference(string text, Type type, Func<string, string, Saveable> resolve) {
            if (string.IsNullOrEmpty(text) || resolve == null) return null;
            SavedReference reference = JsonUtility.FromJson<SavedReference>(text);
            Saveable saveable = resolve(reference.scene, reference.id);
            if (saveable == null) return null;
            if (type == typeof(GameObject)) return saveable.gameObject;
            // Unity's "missing" placeholder is not a real reference: store null instead.
            Component found = saveable.GetComponent(type);
            return found != null ? found : null;
        }

        static bool CanSave(Type type) {
            if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)) return true;
            if (IsReference(type)) return true;
            // Assets have no Saveable to find them by; collections inside collections, dictionaries,
            // interfaces and plain objects are not something JsonUtility writes.
            if (typeof(UnityEngine.Object).IsAssignableFrom(type) || typeof(IEnumerable).IsAssignableFrom(type)) return false;
            if (type.IsValueType) return Nullable.GetUnderlyingType(type) == null;
            return type.IsClass && type != typeof(object) && !type.IsAbstract && type.IsSerializable;
        }

        static bool IsReference(Type type) => type == typeof(GameObject) || typeof(Component).IsAssignableFrom(type);

        static bool TryGetElementType(Type type, out Type element) {
            if (type.IsArray && type.GetArrayRank() == 1) {
                element = type.GetElementType();
                return true;
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)) {
                element = type.GetGenericArguments()[0];
                return true;
            }
            element = null;
            return false;
        }

        static object DefaultOf(Type type) => type.IsValueType ? Activator.CreateInstance(type) : null;

        static bool Report(Type type, string fieldName, UnityEngine.Object owner) {
            // Once per field of a class, not per object.
            if (s_reported.Add((owner != null ? owner.GetType().FullName : "") + "." + fieldName)) {
                Debug.LogWarning($"[Save] {Describe(owner, fieldName)} is a {type.Name}, which cannot be saved, so it is skipped. Save the values it is made of instead.", owner);
            }
            return false;
        }

        static string Describe(UnityEngine.Object owner, string fieldName) =>
            owner != null ? $"{owner.GetType().Name}.{fieldName} on {owner.name}" : fieldName;
    }
}
